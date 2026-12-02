using Inventra.BuildingBlocks.Data;
using Inventra.Contracts.Notifications;
using Inventra.Contracts.WorkOrders;
using Inventra.Notifications.Api;
using Inventra.Notifications.Data;
using Inventra.Notifications.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Inventra.Notifications.Messaging;

/// <summary>
/// Turns work order events into notifications for one person (or the planners at a site). Nobody is
/// told about their own action. A redelivered event finds its dedupe key taken and adds nothing.
/// </summary>
public static class WorkOrderNotificationHandler
{
    public static async Task Handle(WorkOrderStatusChanged m, NotificationsDbContext db, IDbContextOutbox<NotificationsDbContext> outbox, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(m.ClientId, ct);
        var link = $"/work-orders/{m.WorkOrderId}";
        var title = string.IsNullOrEmpty(m.Title) ? m.Number : $"{m.Number}: {m.Title}";
        var list = new List<Notification>();

        if (m.AssigneeChanged && m.AssigneeId is { } assignee && assignee != m.ActorUserId)
            list.Add(Notification.ForPerson(m.ClientId, assignee, "assigned", $"Assigned to you: {title}",
                $"{m.ActorName} gave you {m.Number}.", link, $"assigned:{m.WorkOrderId}:{assignee}:{m.OccurredAt.UtcTicks}", m.OccurredAt));

        if (m.RequesterId is { } requester && requester != m.ActorUserId && m.From.Length > 0 && m.From != m.To)
            list.Add(Notification.ForPerson(m.ClientId, requester, "status_changed", $"{title} is {Text(m.To)}",
                $"{m.ActorName} moved your request from {Text(m.From)} to {Text(m.To)}.", link, $"status:{m.WorkOrderId}:{m.From}>{m.To}:{m.OccurredAt.UtcTicks}", m.OccurredAt));

        await SaveAsync(list, db, outbox, ct);
    }

    public static async Task Handle(WorkOrderOverdue m, NotificationsDbContext db, IDbContextOutbox<NotificationsDbContext> outbox, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(m.ClientId, ct);
        var title = $"Overdue: {m.Number}: {m.Title}";
        var days = m.OnDate.DayNumber - m.DueOn.DayNumber;
        var body = $"It was due on {m.DueOn:d MMM yyyy} ({days} day{(days == 1 ? "" : "s")} ago).";
        var key = $"overdue:{m.WorkOrderId}:{m.OnDate:yyyy-MM-dd}";
        var link = $"/work-orders/{m.WorkOrderId}";
        var n = m.AssigneeId is { } assignee
            ? Notification.ForPerson(m.ClientId, assignee, "overdue", title, body, link, key, m.OccurredAt)
            : Notification.ForAudience(m.ClientId, NotificationEndpoints.PlannerAudience, m.SiteId, "overdue", title, body + " Nobody is assigned yet.", link, key, m.OccurredAt);
        await SaveAsync([n], db, outbox, ct);
    }

    private static string Text(string status) => status.Replace('_', ' ');

    internal static async Task SaveAsync(List<Notification> list, NotificationsDbContext db, IDbContextOutbox<NotificationsDbContext> outbox, CancellationToken ct)
    {
        if (list.Count == 0) return;
        var keys = list.Select(n => n.DedupeKey).ToList();
        var taken = await db.Notifications.Where(n => keys.Contains(n.DedupeKey)).Select(n => n.DedupeKey).ToListAsync(ct);
        list = list.Where(n => !taken.Contains(n.DedupeKey)).ToList();
        if (list.Count == 0) return;
        foreach (var n in list)
        {
            db.Notifications.Add(n);
            await outbox.PublishAsync(new NotificationCreated(n.TenantId, n.Id, n.UserId, n.Kind, n.Title, n.At));
        }

        await outbox.PublishAsync(new PushNotifications(list[0].TenantId, list.Select(n => n.Id).ToList()));

        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(NotificationsDbContext.DedupeIndex))
        {
            // Delivered twice at the same moment: the other delivery saved it.
        }
    }
}
