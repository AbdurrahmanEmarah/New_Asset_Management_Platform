using System.Net.Http.Json;
using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Contracts.Access;
using Inventra.Contracts.Assets;
using Inventra.Contracts.WorkOrders;
using Inventra.WorkOrders.Data;
using Inventra.WorkOrders.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine;

namespace Inventra.WorkOrders.Api;

/// <summary>
/// Who may be given work at a site: people whose role assignments grant workorders.complete there.
/// Asks Access (GET /internal/people) with the caller's own token, so Access applies its own rules.
/// </summary>
public interface IPeopleDirectory
{
    Task<IReadOnlyList<PersonInfo>> WhoCanAsync(HttpContext http, string permission, Guid? siteId, CancellationToken ct);

    /// <summary>The company's site names (Access GET /sites, with the caller's token), for reports. Empty if Access can't answer.</summary>
    Task<IReadOnlyDictionary<Guid, string>> SiteNamesAsync(HttpContext http, CancellationToken ct);
}

internal sealed class AccessPeopleDirectory(HttpClient http, ILogger<AccessPeopleDirectory> log) : IPeopleDirectory
{
    private sealed record SiteInfo(Guid Id, string Name);

    public async Task<IReadOnlyDictionary<Guid, string>> SiteNamesAsync(HttpContext context, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/sites");
            request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
            var pass = context.Request.Headers["X-Support-Pass"].ToString();
            if (pass.Length > 0) request.Headers.TryAddWithoutValidation("X-Support-Pass", pass);
            using var response = await http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var sites = await response.Content.ReadFromJsonAsync<List<SiteInfo>>(ct) ?? [];
            return sites.ToDictionary(s => s.Id, s => s.Name);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Couldn't get site names from Access; the report shows site ids only.");
            return new Dictionary<Guid, string>();
        }
    }

    public async Task<IReadOnlyList<PersonInfo>> WhoCanAsync(HttpContext context, string permission, Guid? siteId, CancellationToken ct)
    {
        var url = $"/internal/people?permission={Uri.EscapeDataString(permission)}" + (siteId is { } s ? $"&siteId={s}" : "");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
        var pass = context.Request.Headers["X-Support-Pass"].ToString();
        if (pass.Length > 0) request.Headers.TryAddWithoutValidation("X-Support-Pass", pass);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<PersonInfo>>(ct) ?? [];
    }
}

/// <summary>What Assets says about one asset, for the moment before its AssetChanged arrives.</summary>
public sealed record AssetFacts(Guid Id, string Tag, string Name, Guid TypeId, Guid? SiteId, DateTimeOffset? RetiredAt, DateTimeOffset UpdatedAt, string TypeName = "");

public enum AssetLookupResult { Found, NotFound, Unavailable }

/// <summary>
/// Asks Assets (GET /assets/{id}) with the caller's own token, so Assets applies its own site scope.
/// Used only when Work Orders has no copy of the asset yet.
/// </summary>
public interface IAssetLookup
{
    Task<(AssetLookupResult Result, AssetFacts? Asset)> FindAsync(HttpContext http, Guid assetId, CancellationToken ct);
}

internal sealed class AssetsServiceLookup(HttpClient http, ILogger<AssetsServiceLookup> log) : IAssetLookup
{
    public async Task<(AssetLookupResult, AssetFacts?)> FindAsync(HttpContext context, Guid assetId, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/assets/{assetId}");
            request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
            var pass = context.Request.Headers["X-Support-Pass"].ToString();
            if (pass.Length > 0) request.Headers.TryAddWithoutValidation("X-Support-Pass", pass);
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return (AssetLookupResult.NotFound, null);
            if (!response.IsSuccessStatusCode)
            {
                log.LogWarning("Assets answered {Status} for asset {AssetId}; treating it as not loaded yet.", (int)response.StatusCode, assetId);
                return (AssetLookupResult.Unavailable, null);
            }

            return (AssetLookupResult.Found, await response.Content.ReadFromJsonAsync<AssetFacts>(ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Couldn't reach Assets for asset {AssetId}; treating it as not loaded yet.", assetId);
            return (AssetLookupResult.Unavailable, null);
        }
    }
}

/// <summary>Work Orders' copy of the client's assets, with the backfill from Assets.</summary>
internal static class AssetCopies
{
    public static IResult StillLoading() =>
        Problems.Conflict("This asset is still being loaded into work orders. Try again in a few seconds.");

    /// <summary>
    /// The asset, or the problem to answer. With no copy yet (a brand-new asset whose AssetChanged hasn't
    /// arrived, or a client from before Work Orders existed), Work Orders asks Assets directly and keeps
    /// the answer; only an asset Assets doesn't show the caller is 404. A client with no copies at all also
    /// gets its full backfill (AssetsRequested), once.
    /// </summary>
    public static async Task<(AssetCopy? Asset, IResult? Problem)> FindAsync(Guid? assetId, HttpContext http, ClientCaller caller, WorkOrdersDbContext db,
        IMessageBus bus, IAssetLookup lookup, TimeProvider clock, CancellationToken ct)
    {
        if (assetId is null) return (null, new FieldErrors().Add("assetId", "Choose the asset the work is on.").ToResult());
        var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.AssetId == assetId, ct);
        if (asset is null)
        {
            var state = await db.Clients.SingleOrDefaultAsync(ct);
            if (state?.AssetsRequestedAt is null)
            {
                var now = clock.GetUtcNow();
                if (state is null) db.Clients.Add(state = ClientState.Create(caller.TenantId));
                state.AssetsRequested(now);
                await db.SaveChangesAsync(ct);
                await bus.PublishAsync(new AssetsRequested(caller.TenantId, "workorders", now));
            }

            var (result, facts) = await lookup.FindAsync(http, assetId.Value, ct);
            if (result == AssetLookupResult.NotFound) return (null, NoSuchAsset());
            if (result == AssetLookupResult.Unavailable || facts is null) return (null, StillLoading());
            await ApplyAsync(db, caller.TenantId, facts.Id, facts.Tag, facts.Name, facts.TypeId, facts.SiteId, facts.RetiredAt is not null, facts.UpdatedAt, ct, facts.TypeName);
            asset = await db.Assets.AsNoTracking().FirstAsync(a => a.AssetId == assetId, ct);
        }

        if (!caller.HasAt("workorders.read", asset.SiteId) && !caller.HasAt("workorders.request", asset.SiteId))
            return (null, NoSuchAsset());
        return (asset, null);
    }

    /// <summary>
    /// Saves news about an asset (an upsert: parallel or late deliveries are safe). When the asset moved
    /// site, its open work orders move with it, so site scope keeps following the asset.
    /// </summary>
    public static async Task ApplyAsync(WorkOrdersDbContext db, Guid tenantId, Guid assetId, string tag, string name, Guid typeId, Guid? siteId,
        bool retired, DateTimeOffset at, CancellationToken ct, string typeName = "")
    {
        var before = await db.Assets.AsNoTracking().Where(a => a.AssetId == assetId).Select(a => new { a.SiteId }).FirstOrDefaultAsync(ct);
        if (!await db.UpsertAssetAsync(tenantId, assetId, tag, name, typeId, siteId, retired, at, ct, typeName)) return;
        if (before is null || before.SiteId == siteId) return;
        var open = await db.WorkOrders.Where(w => w.AssetId == assetId && w.SiteId != siteId && WorkOrder.OpenStatuses.Contains(w.Status)).ToListAsync(ct);
        foreach (var w in open) w.MoveToSite(siteId);
        await db.SaveChangesAsync(ct);
    }

    public static IResult NoSuchAsset() => Problems.NotFound("No asset has this id, or it's at a site your role doesn't cover.");
}
