namespace Inventra.Tenancy.Domain;

public enum AnnouncementLevel
{
    Info,
    Warn,
}

/// <summary>
/// A banner the platform owner shows in the client apps between StartsAt and EndsAt (open-ended when null),
/// to every client or only to the chosen ones (ClientIds empty means every client).
/// </summary>
public sealed class Announcement
{
    public const int TitleMax = 120;
    public const int MessageMax = 1000;

    private Announcement() { }

    public Guid Id { get; private set; }
    public string Title { get; private set; } = "";
    public string Message { get; private set; } = "";
    public AnnouncementLevel Level { get; private set; }
    public List<Guid> ClientIds { get; private set; } = [];
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset? EndsAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string CreatedByName { get; private set; } = "";
    public DateTimeOffset? UpdatedAt { get; private set; }
    public string? UpdatedByName { get; private set; }

    public static Announcement Create(string title, string message, AnnouncementLevel level, IEnumerable<Guid> clientIds, DateTimeOffset startsAt,
        DateTimeOffset? endsAt, string byName, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(now),
            Title = title.Trim(),
            Message = message.Trim(),
            Level = level,
            ClientIds = clientIds.Distinct().ToList(),
            StartsAt = startsAt,
            EndsAt = endsAt,
            CreatedAt = now,
            CreatedByName = byName,
        };

    public void Update(string title, string message, AnnouncementLevel level, IEnumerable<Guid> clientIds, DateTimeOffset startsAt, DateTimeOffset? endsAt,
        string byName, DateTimeOffset now)
    {
        Title = title.Trim();
        Message = message.Trim();
        Level = level;
        ClientIds = clientIds.Distinct().ToList();
        StartsAt = startsAt;
        EndsAt = endsAt;
        UpdatedAt = now;
        UpdatedByName = byName;
    }

    /// <summary>scheduled, live or ended.</summary>
    public string State(DateTimeOffset now) => now < StartsAt ? "scheduled" : EndsAt is { } end && end <= now ? "ended" : "live";

    /// <summary>Ended banners stay as a record; they can't be changed, only deleted.</summary>
    public string? CannotEditReason(DateTimeOffset now) =>
        State(now) == "ended" ? "This announcement has ended, so it can't be changed. Create a new one instead." : null;

    public bool IsFor(Guid clientId) => ClientIds.Count == 0 || ClientIds.Contains(clientId);
}
