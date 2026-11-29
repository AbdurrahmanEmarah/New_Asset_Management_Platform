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
        await AssetCopies.ApplyAsync(db, m.ClientId, m.AssetId, m.Tag, m.Name, m.TypeId, m.SiteId, m.Retired, m.OccurredAt, ct);
    }
}
