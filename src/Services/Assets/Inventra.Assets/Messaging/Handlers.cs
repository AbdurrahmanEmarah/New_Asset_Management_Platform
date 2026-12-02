using Inventra.Assets.Data;
using Inventra.Assets.Domain;
using Inventra.BuildingBlocks.Data;
using Inventra.Contracts.Access;
using Inventra.Contracts.Assets;
using Inventra.Contracts.WorkOrders;
using Inventra.Contracts.Catalog;
using Inventra.Contracts.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Assets.Messaging;

/// <summary>Keeps Assets' copy of each asset type in step with Catalog. Older versions are ignored.</summary>
public static class AssetTypePublishedHandler
{
    public static async Task Handle(AssetTypePublished message, AssetsDbContext db, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(message.ClientId, ct);
        var copy = await db.Types.FirstOrDefaultAsync(t => t.TypeId == message.TypeId, ct);
        if (copy is null) db.Types.Add(AssetTypeCopy.From(message));
        else if (!copy.TryApply(message)) return;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Keeps the plan's asset limit in step with Tenancy.</summary>
public static class PlanLimitHandler
{
    public static Task Handle(ClientCreated message, AssetsDbContext db, ITenantContext tenant, CancellationToken ct) =>
        SetAsync(message.ClientId, message.MaxAssets, message.OccurredAt, newClient: true, db, tenant, ct);

    public static Task Handle(ClientPlanChanged message, AssetsDbContext db, ITenantContext tenant, CancellationToken ct) =>
        SetAsync(message.ClientId, message.MaxAssets, message.OccurredAt, newClient: false, db, tenant, ct);

    public static Task Handle(ClientLimitsAnnounced message, AssetsDbContext db, ITenantContext tenant, CancellationToken ct) =>
        SetAsync(message.ClientId, message.MaxAssets, message.OccurredAt, newClient: false, db, tenant, ct);

    private static async Task SetAsync(Guid clientId, int maxAssets, DateTimeOffset at, bool newClient, AssetsDbContext db, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(clientId, ct);
        var limit = await db.Limits.SingleOrDefaultAsync(ct);
        if (limit is null) db.Limits.Add(ClientLimit.Create(clientId, maxAssets, at, newClient));
        else if (!limit.TryChange(maxAssets, at)) return;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Keeps Assets' copy of the client's sites in step with Access.</summary>
public static class SiteSyncHandler
{
    public static Task Handle(SiteCreated m, AssetsDbContext db, ITenantContext tenant, CancellationToken ct) =>
        ApplyAsync(m.ClientId, m.SiteId, m.Name, m.Code, m.IsActive, m.OccurredAt, db, tenant, ct);

    public static Task Handle(SiteUpdated m, AssetsDbContext db, ITenantContext tenant, CancellationToken ct) =>
        ApplyAsync(m.ClientId, m.SiteId, m.Name, m.Code, m.IsActive, m.OccurredAt, db, tenant, ct);

    private static async Task ApplyAsync(Guid clientId, Guid siteId, string name, string code, bool active, DateTimeOffset at,
        AssetsDbContext db, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(clientId, ct);
        var site = await db.Sites.FirstOrDefaultAsync(s => s.SiteId == siteId, ct);
        if (site is null) db.Sites.Add(site = SiteCopy.Create(clientId, siteId));
        if (!site.TryApply(name, code, active, at)) return;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Completed work: the asset's last service time and an entry in its history. Redelivery adds nothing.</summary>
public static class WorkOrderCompletedHandler
{
    public static async Task Handle(Contracts.WorkOrders.WorkOrderCompleted m, AssetsDbContext db, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(m.ClientId, ct);
        if (await db.History.AnyAsync(h => h.WorkOrderId == m.WorkOrderId, ct)) return;
        var asset = await db.Assets.FirstOrDefaultAsync(a => a.Id == m.AssetId, ct);
        if (asset is null) return; // never an asset of this client: nothing to record against
        asset.Serviced(m.CompletedAt);
        db.History.Add(AssetHistoryEntry.WorkOrderCompleted(m));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            // The same completion delivered twice at once: the other delivery recorded it.
        }
    }
}

/// <summary>Another service (Work Orders) needs a copy of every asset of the client, once, for clients from before it existed.</summary>
public static class AssetsRequestedHandler
{
    public static Task Handle(AssetsRequested m, AssetsDbContext db, ITenantContext tenant, Wolverine.EntityFrameworkCore.IDbContextOutbox<AssetsDbContext> outbox, CancellationToken ct) =>
        ResendAsync(m.ClientId, db, tenant, outbox, ct);

    /// <summary>The same for Search's first index of the client.</summary>
    public static Task Handle(Contracts.Search.SearchIndexRequested m, AssetsDbContext db, ITenantContext tenant, Wolverine.EntityFrameworkCore.IDbContextOutbox<AssetsDbContext> outbox, CancellationToken ct) =>
        ResendAsync(m.ClientId, db, tenant, outbox, ct);

    private static async Task ResendAsync(Guid clientId, AssetsDbContext db, ITenantContext tenant, Wolverine.EntityFrameworkCore.IDbContextOutbox<AssetsDbContext> outbox, CancellationToken ct)
    {
        await tenant.UseAsync(clientId, ct);
        var types = await db.Types.AsNoTracking().ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);
        foreach (var a in await db.Assets.AsNoTracking().ToListAsync(ct)) await outbox.PublishAsync(a.Changed(types.GetValueOrDefault(a.TypeId, "")));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }
}
