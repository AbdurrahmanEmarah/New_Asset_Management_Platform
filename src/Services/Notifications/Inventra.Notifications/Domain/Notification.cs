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

/// <summary>Where a site notice reaches this device: the audience permission and its sites (AllSites: every site).</summary>
public sealed record DeviceAudience(string Permission, bool AllSites, List<Guid> SiteIds)
{
    public bool Covers(Guid? siteId) => AllSites || (siteId is { } s && SiteIds.Contains(s));
}

/// <summary>
/// A phone that gets push notifications for one person, keyed by its Expo push token (one row per token per
/// client: a token registered by someone else moves to them). The person's site-notice audiences are copied
/// in at each registration, which the field app repeats on every start and sign-in.
/// </summary>
public sealed class PushDevice
{
    public const int TokenMax = 200;

    private PushDevice() { }

    public Guid TenantId { get; private set; }
    public string Token { get; private set; } = "";
    public Guid UserId { get; private set; }

    /// <summary>ios or android.</summary>
    public string Platform { get; private set; } = "";
    public List<DeviceAudience> Audiences { get; private set; } = [];
    public DateTimeOffset RegisteredAt { get; private set; }
    public DateTimeOffset RefreshedAt { get; private set; }

    public static PushDevice Register(Guid tenantId, string token, Guid userId, string platform, List<DeviceAudience> audiences, DateTimeOffset now) => new()
    {
        TenantId = tenantId,
        Token = token,
        UserId = userId,
        Platform = platform,
        Audiences = audiences,
        RegisteredAt = now,
        RefreshedAt = now,
    };

    public void Refresh(Guid userId, string platform, List<DeviceAudience> audiences, DateTimeOffset now)
    {
        if (userId != UserId) RegisteredAt = now;
        UserId = userId;
        Platform = platform;
        Audiences = audiences;
        RefreshedAt = now;
    }

    /// <summary>"ExponentPushToken[…]" or "ExpoPushToken[…]".</summary>
    public static bool IsExpoToken(string? token) =>
        token is { Length: > 0 and <= TokenMax } t && (t.StartsWith("ExponentPushToken[", StringComparison.Ordinal) || t.StartsWith("ExpoPushToken[", StringComparison.Ordinal))
        && t.EndsWith(']') && !t.Any(char.IsWhiteSpace);
}
