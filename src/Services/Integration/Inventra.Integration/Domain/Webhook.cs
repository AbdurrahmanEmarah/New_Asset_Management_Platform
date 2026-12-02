using System.Security.Cryptography;

namespace Inventra.Integration.Domain;

/// <summary>
/// A client's webhook: Inventra POSTs the chosen events to an HTTPS URL, signed with the subscription's
/// secret. After <see cref="DisableAfter"/> deliveries in a row fail for good, it's turned off with a reason
/// (counted in one SQL statement by the delivery handler, so parallel deliveries count correctly).
/// </summary>
public sealed class WebhookSubscription
{
    public const int DisableAfter = 5;
    public const int NameMax = 80;

    public static readonly string[] EventNames =
    [
        "asset.created", "asset.changed", "asset.retired",
        "workorder.status_changed", "workorder.completed",
        "stock.low",
        "purchase_request.drafted", "purchase_request.submitted", "purchase_request.approved", "purchase_request.rejected", "purchase_request.received",
    ];

    private WebhookSubscription() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string Name { get; private set; } = "";
    public string Url { get; private set; } = "";

    /// <summary>Event names, or a prefix with ".*" (e.g. purchase_request.*).</summary>
    public List<string> Events { get; private set; } = [];
    public string Secret { get; private set; } = "";
    public bool Active { get; private set; } = true;
    public string? DisabledReason { get; private set; }
    public int ConsecutiveFailures { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string CreatedByName { get; private set; } = "";
    public uint Version { get; private set; }

    public static WebhookSubscription Create(Guid tenantId, string name, string url, IEnumerable<string> events, string byName, DateTimeOffset now)
    {
        var s = new WebhookSubscription { Id = Guid.CreateVersion7(now), TenantId = tenantId, CreatedAt = now, CreatedByName = byName };
        s.Update(name, url, events, true);
        s.RotateSecret();
        return s;
    }

    public void Update(string name, string url, IEnumerable<string> events, bool active)
    {
        Name = name.Trim();
        Url = url.Trim();
        Events = events.Distinct().ToList();
        if (active && !Active) { ConsecutiveFailures = 0; DisabledReason = null; }
        Active = active;
    }

    public string RotateSecret() => Secret = "whsec_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    public bool Wants(string @event) => Active && Events.Any(e => e == @event || (e.EndsWith(".*", StringComparison.Ordinal) && @event.StartsWith(e[..^1], StringComparison.Ordinal)));
}

public enum DeliveryStatus
{
    Pending,
    Succeeded,
    Failed,
}

/// <summary>One event sent (or being sent) to one webhook, with its attempts.</summary>
public sealed class WebhookDelivery
{
    private WebhookDelivery() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid SubscriptionId { get; private set; }
    public string Event { get; private set; } = "";
    public string Payload { get; private set; } = "";
    public DeliveryStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public int? LastStatusCode { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? DeliveredAt { get; private set; }

    /// <summary>The delivery this one sends again, if any.</summary>
    public Guid? ResendOf { get; private set; }

    public static WebhookDelivery Create(Guid tenantId, Guid subscriptionId, string @event, string payload, DateTimeOffset now, Guid? resendOf = null, Guid? id = null) => new()
    {
        Id = id ?? Guid.CreateVersion7(now), TenantId = tenantId, SubscriptionId = subscriptionId, Event = @event, Payload = payload, Status = DeliveryStatus.Pending,
        CreatedAt = now, ResendOf = resendOf,
    };

    public void Attempted(int? statusCode, string? error, DateTimeOffset now)
    {
        Attempts++;
        LastAttemptAt = now;
        LastStatusCode = statusCode;
        LastError = error is { Length: > 500 } e ? e[..500] : error;
        if (statusCode is >= 200 and < 300) (Status, DeliveredAt, LastError) = (DeliveryStatus.Succeeded, now, null);
    }

    public void GaveUp() => Status = DeliveryStatus.Failed;

    public string Problem => LastStatusCode is { } code ? $"HTTP {code}" : LastError ?? "no answer";
}
