namespace Inventra.Notifications.Domain;

/// <summary>
/// An in-app notification. Personal (UserId set) or for a site audience (UserId null: everyone whose
/// roles grant AudiencePermission at SiteId, e.g. planners for overdue work nobody has). Read state is
/// per person (<see cref="NotificationRead"/>), so an audience notification is read separately by each.
/// DedupeKey makes every event produce at most one notification, however often it's delivered.
/// </summary>
public sealed class Notification
{
    public const int TitleMax = 200;
    public const int BodyMax = 1000;

    private Notification() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid? UserId { get; private set; }
    public string? AudiencePermission { get; private set; }
    public Guid? SiteId { get; private set; }
    public DateTimeOffset At { get; private set; }

    /// <summary>assigned, status_changed, overdue or low_stock.</summary>
    public string Kind { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string Body { get; private set; } = "";

    /// <summary>Where the apps go when it's clicked, e.g. /work-orders/{id}.</summary>
    public string Link { get; private set; } = "";
    public string DedupeKey { get; private set; } = "";

    public static Notification ForPerson(Guid tenantId, Guid userId, string kind, string title, string body, string link, string dedupeKey, DateTimeOffset at) =>
        Create(tenantId, userId, null, null, kind, title, body, link, dedupeKey, at);

    public static Notification ForAudience(Guid tenantId, string permission, Guid? siteId, string kind, string title, string body, string link, string dedupeKey, DateTimeOffset at) =>
        Create(tenantId, null, permission, siteId, kind, title, body, link, dedupeKey, at);

    private static Notification Create(Guid tenantId, Guid? userId, string? permission, Guid? siteId, string kind, string title, string body, string link,
        string dedupeKey, DateTimeOffset at) => new()
    {
        Id = Guid.CreateVersion7(at),
        TenantId = tenantId,
        UserId = userId,
        AudiencePermission = permission,
        SiteId = siteId,
        At = at,
        Kind = kind,
        Title = title.Length > TitleMax ? title[..TitleMax] : title,
        Body = body.Length > BodyMax ? body[..BodyMax] : body,
        Link = link,
        DedupeKey = dedupeKey,
    };
}

/// <summary>This person has read this notification.</summary>
public sealed class NotificationRead
{
    public Guid TenantId { get; set; }
    public Guid NotificationId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset At { get; set; }
}
