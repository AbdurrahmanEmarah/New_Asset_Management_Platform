using Inventra.BuildingBlocks.Data;
using Inventra.Contracts.Assets;
using Inventra.WorkOrders.Api;
using Inventra.WorkOrders.Data;
using Inventra.WorkOrders.Domain;
using Microsoft.EntityFrameworkCore;

namespace Inventra.WorkOrders.Messaging;

/// <summary>
/// Keeps Work Orders' copy of each asset (tag, name, type, site) in step with Assets. Older versions are
/// ignored. When an asset moves site, its open work orders move with it, so site scope keeps following the asset.
/// </summary>
public static class AssetChangedHandler
{
    public static async Task Handle(AssetChanged m, WorkOrdersDbContext db, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(m.ClientId, ct);
        await AssetCopies.ApplyAsync(db, m.ClientId, m.AssetId, m.Tag, m.Name, m.TypeId, m.SiteId, m.Retired, m.OccurredAt, ct, m.TypeName);
    }
}

/// <summary>Search's first index of the client: every work order again, as it is now (same status in From and To).</summary>
public static class SearchIndexRequestedHandler
{
    public static async Task Handle(Contracts.Search.SearchIndexRequested m, WorkOrdersDbContext db, ITenantContext tenant,
        Wolverine.EntityFrameworkCore.IDbContextOutbox<WorkOrdersDbContext> outbox, CancellationToken ct)
    {
        await tenant.UseAsync(m.ClientId, ct);
        var tags = await db.Assets.AsNoTracking().ToDictionaryAsync(a => a.AssetId, a => a.Tag, ct);
        foreach (var w in await db.WorkOrders.AsNoTracking().ToListAsync(ct))
        {
            var status = WorkOrderEndpoints.Snake(w.Status);
            await outbox.PublishAsync(WorkOrderEndpoints.StatusEvent(w, status, "Search", null, false, w.UpdatedAt, tags.GetValueOrDefault(w.AssetId, "")));
        }

        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }
}
