using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Data;
using Inventra.BuildingBlocks.Http;
using Inventra.Notifications.Data;
using Inventra.Notifications.Domain;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Notifications.Api;

/// <summary>Kind: assigned, status_changed or overdue.</summary>
public sealed record NotificationResponse(Guid Id, DateTimeOffset At, string Kind, string Title, string Body, string Link, bool Read);

public sealed record NotificationPage(IReadOnlyList<NotificationResponse> Items, int Total, int Unread, int Page, int PageSize);

public sealed record ReadAllResponse(int Marked);

/// <summary>
/// The signed-in person's own notifications: personal ones, plus site notices for people whose roles
/// grant the audience permission there. Nobody sees anyone else's. Under a support pass the list is
/// empty (it belongs to people, not to the company).
/// </summary>
public static class NotificationEndpoints
{
    public static RouteGroupBuilder MapNotificationEndpoints(this RouteGroupBuilder app)
    {
        var n = app.MapGroup("/notifications").WithTags("Notifications");
        n.MapGet("/", List).Produces<NotificationPage>().ProducesValidationProblem()
            .WithSummary("My notifications, newest first, with the unread count. unreadOnly=true for unread ones only; page and pageSize (default 20, max 100).");
        n.MapPost("/{id:guid}/read", MarkRead).Produces<NotificationResponse>().ProducesProblem(404);
        n.MapPost("/read-all", MarkAllRead).Produces<ReadAllResponse>()
            .WithSummary("Marks all my notifications read.");
        return app;
    }

    /// <summary>Site notices go to people who can assign work there (planners).</summary>
    public const string PlannerAudience = "workorders.assign";

    /// <summary>The notifications this caller may see, or none (support passes, callers with no Access user).</summary>
    internal static IQueryable<Notification> Mine(NotificationsDbContext db, ClientCaller caller)
    {
        if (caller.IsSupport || caller.Info.UserId is not { } me) return db.Notifications.Where(_ => false);
        var planner = caller.Has(PlannerAudience);
        var sites = planner ? caller.SitesFor(PlannerAudience) : null;
        var everySite = planner && sites is null;
        var siteList = sites?.ToList() ?? [];
        return db.Notifications.Where(n => n.UserId == me
            || (planner && n.UserId == null && n.AudiencePermission == PlannerAudience
                && (everySite || (n.SiteId != null && siteList.Contains(n.SiteId.Value)))));
    }

    internal static async Task<IResult> List(bool? unreadOnly, int? page, int? pageSize, ClientCaller caller, NotificationsDbContext db, CancellationToken ct)
    {
        var me = caller.Info.UserId;
        var mine = Mine(db, caller).AsNoTracking();
        var unreadQuery = mine.Where(n => !db.Reads.Any(r => r.NotificationId == n.Id && r.UserId == me));
        var query = unreadOnly == true ? unreadQuery : mine;
        var size = Math.Clamp(pageSize ?? 20, 1, 100);
        var number = Math.Max(page ?? 1, 1);
        var total = await query.CountAsync(ct);
        var unread = unreadOnly == true ? total : await unreadQuery.CountAsync(ct);
        var rows = await query.OrderByDescending(n => n.At).ThenByDescending(n => n.Id).Skip((number - 1) * size).Take(size)
            .Select(n => new { n, Read = db.Reads.Any(r => r.NotificationId == n.Id && r.UserId == me) }).ToListAsync(ct);
        return TypedResults.Ok(new NotificationPage(rows.Select(r => Response(r.n, r.Read)).ToList(), total, unread, number, size));
    }

    internal static async Task<IResult> MarkRead(Guid id, ClientCaller caller, NotificationsDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var n = await Mine(db, caller).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (n is null) return Problems.NotFound("You have no notification with this id. It may belong to someone else; reload the list.");
        await MarkAsync(db, caller, [n.Id], clock.GetUtcNow(), ct);
        return TypedResults.Ok(Response(n, true));
    }

    internal static async Task<IResult> MarkAllRead(ClientCaller caller, NotificationsDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var me = caller.Info.UserId;
        var ids = await Mine(db, caller).Where(n => !db.Reads.Any(r => r.NotificationId == n.Id && r.UserId == me)).Select(n => n.Id).ToListAsync(ct);
        await MarkAsync(db, caller, ids, clock.GetUtcNow(), ct);
        return TypedResults.Ok(new ReadAllResponse(ids.Count));
    }

    /// <summary>Marks read, once: a second click (or two tabs at once) changes nothing.</summary>
    private static async Task MarkAsync(NotificationsDbContext db, ClientCaller caller, IReadOnlyList<Guid> ids, DateTimeOffset now, CancellationToken ct)
    {
        if (ids.Count == 0 || caller.Info.UserId is not { } me) return;
        foreach (var id in ids)
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO notification_reads (tenant_id, notification_id, user_id, at) VALUES ({caller.TenantId}, {id}, {me}, {now})
                ON CONFLICT DO NOTHING
                """, ct);
    }

    private static NotificationResponse Response(Notification n, bool read) => new(n.Id, n.At, n.Kind, n.Title, n.Body, n.Link, read);
}
