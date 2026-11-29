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
}

internal sealed class AccessPeopleDirectory(HttpClient http) : IPeopleDirectory
{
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

/// <summary>Work Orders' copy of the client's assets, with the one-off backfill from Assets.</summary>
internal static class AssetCopies
{
    /// <summary>
    /// The asset, or the problem to answer. A client from before Work Orders existed has no copies yet:
    /// the first request asks Assets for them (AssetsRequested) and answers "try again in a few seconds".
    /// </summary>
    public static async Task<(AssetCopy? Asset, IResult? Problem)> FindAsync(Guid? assetId, ClientCaller caller, WorkOrdersDbContext db, IMessageBus bus, TimeProvider clock, CancellationToken ct)
    {
        if (assetId is null) return (null, new FieldErrors().Add("assetId", "Choose the asset the work is on.").ToResult());
        var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.AssetId == assetId, ct);
        if (asset is not null)
        {
            if (!caller.HasAt("workorders.read", asset.SiteId) && !caller.HasAt("workorders.request", asset.SiteId))
                return (null, NoSuchAsset());
            return (asset, null);
        }

        var state = await db.Clients.SingleOrDefaultAsync(ct);
        if (state?.AssetsRequestedAt is null)
        {
            var now = clock.GetUtcNow();
            if (state is null) db.Clients.Add(state = ClientState.Create(caller.TenantId));
            state.AssetsRequested(now);
            await db.SaveChangesAsync(ct);
            await bus.PublishAsync(new AssetsRequested(caller.TenantId, "workorders", now));
            return (null, Problems.Conflict("Your company's assets are still being loaded into work orders. Try again in a few seconds."));
        }

        return (null, NoSuchAsset());
    }

    public static IResult NoSuchAsset() => Problems.NotFound("No asset has this id, or it's at a site your role doesn't cover.");
}
