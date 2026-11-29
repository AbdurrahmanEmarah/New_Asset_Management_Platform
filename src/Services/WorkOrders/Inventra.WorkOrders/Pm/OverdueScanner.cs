using Inventra.BuildingBlocks.Data;
using Inventra.Contracts.WorkOrders;
using Inventra.WorkOrders.Data;
using Inventra.WorkOrders.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Inventra.WorkOrders.Pm;

/// <summary>
/// Tells Notifications about open work orders past their due date: WorkOrderOverdue at most once per
/// work order per day (UTC), however often it runs. Notices and events are saved in one transaction.
/// </summary>
public sealed class OverdueScanner(WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, ITenantContext tenant, TimeProvider clock)
{
    public async Task<int> RunAsync(Guid clientId, CancellationToken ct)
    {
        await tenant.UseAsync(clientId, ct);
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var overdue = await db.WorkOrders.AsNoTracking()
            .Where(w => w.DueOn != null && w.DueOn < today && WorkOrder.OpenStatuses.Contains(w.Status))
            .Where(w => !db.OverdueNotices.Any(n => n.WorkOrderId == w.Id && n.OnDate == today))
            .OrderBy(w => w.DueOn).Take(1000).ToListAsync(ct);
        if (overdue.Count == 0) return 0;

        foreach (var w in overdue)
        {
            db.OverdueNotices.Add(new OverdueNotice { TenantId = clientId, WorkOrderId = w.Id, OnDate = today });
            await outbox.PublishAsync(new WorkOrderOverdue(clientId, w.Id, w.Number, w.Title, w.AssetId, w.SiteId, w.DueOn!.Value, w.AssigneeId, today, now));
        }

        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return 0; // another run told everyone at the same moment; nothing of this run was saved or sent
        }

        return overdue.Count;
    }
}
