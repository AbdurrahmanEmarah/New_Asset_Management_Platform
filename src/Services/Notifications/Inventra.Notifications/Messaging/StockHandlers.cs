using Inventra.BuildingBlocks.Data;
using Inventra.Contracts.Inventory;
using Inventra.Notifications.Api;
using Inventra.Notifications.Data;
using Inventra.Notifications.Domain;
using Wolverine.EntityFrameworkCore;

namespace Inventra.Notifications.Messaging;

/// <summary>Low stock: one site notice for the people who manage inventory at the store's site, once a day per part and store.</summary>
public static class StockNotificationHandler
{
    public static async Task Handle(StockLow m, NotificationsDbContext db, IDbContextOutbox<NotificationsDbContext> outbox, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(m.ClientId, ct);
        var reorder = m.ReorderQuantity > 0 ? $" Reorder {m.ReorderQuantity:0.###} {m.Unit}." : "";
        var n = Notification.ForAudience(m.ClientId, NotificationEndpoints.StockAudience, m.SiteId, "low_stock",
            $"Low stock: {m.PartNumber} {m.PartName} in {m.StoreName}",
            $"{Math.Max(m.Available, 0):0.###} {m.Unit} free, below the minimum of {m.MinLevel:0.###}.{reorder}",
            $"/inventory/stock?storeId={m.StoreId}&partId={m.PartId}", $"low_stock:{m.StoreId}:{m.PartId}:{m.OnDate:yyyy-MM-dd}", m.OccurredAt);
        await WorkOrderNotificationHandler.SaveAsync([n], db, outbox, ct);
    }
}
