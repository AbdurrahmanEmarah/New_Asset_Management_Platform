using Inventra.BuildingBlocks.Data;
using Inventra.Contracts.Assets;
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
        var copy = await db.Assets.FirstOrDefaultAsync(a => a.AssetId == m.AssetId, ct);
        if (copy is null) db.Assets.Add(copy = AssetCopy.Create(m.ClientId, m.AssetId));
        var oldSite = copy.SiteId;
        if (!copy.TryApply(m.Tag, m.Name, m.TypeId, m.SiteId, m.Retired, m.OccurredAt)) return;
        if (oldSite != m.SiteId)
        {
            var open = await db.WorkOrders.Where(w => w.AssetId == m.AssetId && WorkOrder.OpenStatuses.Contains(w.Status)).ToListAsync(ct);
            foreach (var w in open) w.MoveToSite(m.SiteId);
        }

        await db.SaveChangesAsync(ct);
    }
}
