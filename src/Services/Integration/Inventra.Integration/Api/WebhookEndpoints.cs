using System.Net;
using System.Net.Sockets;
using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Integration.Data;
using Inventra.Integration.Domain;
using Inventra.Integration.Messaging;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Inventra.Integration.Api;

/// <summary>Events: names from GET /webhooks/events, or a prefix with ".*" (e.g. purchase_request.*).</summary>
public sealed record WebhookRequest(string? Name, string? Url, IReadOnlyList<string>? Events, bool? Active);

public sealed record WebhookResponse(
    Guid Id, string Name, string Url, IReadOnlyList<string> Events, bool Active, string? DisabledReason, int ConsecutiveFailures, DateTimeOffset CreatedAt,
    string CreatedByName);

/// <summary>A new webhook or a new secret. Secret signs every delivery; it's shown only this once.</summary>
public sealed record WebhookSecretResponse(WebhookResponse Webhook, string Secret);

/// <summary>Status: pending (being tried), succeeded or failed (gave up).</summary>
public sealed record DeliveryResponse(
    Guid Id, string Event, DeliveryStatus Status, int Attempts, int? LastStatusCode, string? LastError, DateTimeOffset CreatedAt, DateTimeOffset? LastAttemptAt,
    DateTimeOffset? DeliveredAt, Guid? ResendOf, string Payload);

public sealed record DeliveryPage(IReadOnlyList<DeliveryResponse> Items, int Total, int Page, int PageSize);

/// <summary>
/// Outgoing webhooks. Needs "Integrations and API keys". Every delivery is a POST of JSON
/// {id, event, occurredAt, clientId, data} with headers X-Inventra-Event, X-Inventra-Delivery and
/// X-Inventra-Signature: t={unix seconds},v1={hex HMAC-SHA256 of "{t}.{body}" with the secret}.
/// </summary>
public static class WebhookEndpoints
{
    public static RouteGroupBuilder MapWebhookEndpoints(this RouteGroupBuilder app)
    {
        var hooks = app.MapGroup("/webhooks").WithTags("Webhooks").RequirePermission(ApiKeyEndpoints.Manage);
        hooks.MapGet("/events", (Func<IResult>)(() => TypedResults.Ok(WebhookSubscription.EventNames))).Produces<string[]>()
            .WithSummary("The events a webhook can subscribe to.");
        hooks.MapGet("/", List).Produces<List<WebhookResponse>>();
        hooks.MapGet("/{id:guid}", Get).Produces<WebhookResponse>().ProducesProblem(404);
        hooks.MapPost("/", Create).Produces<WebhookSecretResponse>(201).ProducesValidationProblem()
            .WithSummary("Adds a webhook. The answer holds its signing secret; it's shown only this once.");
        hooks.MapPut("/{id:guid}", Update).Produces<WebhookResponse>().ProducesValidationProblem().ProducesProblem(404)
            .WithSummary("Changes the URL or events, or turns it off or back on (active).");
        hooks.MapDelete("/{id:guid}", Delete).Produces(204).ProducesProblem(404);
        hooks.MapPost("/{id:guid}/rotate-secret", RotateSecret).Produces<WebhookSecretResponse>().ProducesProblem(404);
        hooks.MapGet("/{id:guid}/deliveries", Deliveries).Produces<DeliveryPage>().ProducesProblem(404)
            .WithSummary("The delivery log, newest first: status, attempts and the last answer.");
        hooks.MapPost("/{id:guid}/deliveries/{deliveryId:guid}/resend", Resend).Produces<DeliveryResponse>(202).ProducesProblem(404).ProducesProblem(409)
            .WithSummary("Sends a delivery again, as a new delivery with the same payload.");
        hooks.MapPost("/{id:guid}/ping", Ping).Produces<DeliveryResponse>(202).ProducesProblem(404).ProducesProblem(409)
            .WithSummary("Sends a test event (ping) now, to check the endpoint and the signature.");
        return app;
    }

    private static IResult NoSuchWebhook() => Problems.NotFound("No webhook has this id. Reload the list.");

    private static WebhookResponse Response(WebhookSubscription w) =>
        new(w.Id, w.Name, w.Url, w.Events, w.Active, w.DisabledReason, w.ConsecutiveFailures, w.CreatedAt, w.CreatedByName);

    internal static DeliveryResponse Response(WebhookDelivery d) =>
        new(d.Id, d.Event, d.Status, d.Attempts, d.LastStatusCode, d.LastError, d.CreatedAt, d.LastAttemptAt, d.DeliveredAt, d.ResendOf, d.Payload);

    /// <summary>HTTPS only, and never a private, loopback or link-local address (checked again when sending).</summary>
    internal static string? UrlProblem(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 500 || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return "Enter the full URL of your endpoint, e.g. https://example.com/hooks/inventra.";
        if (uri.Scheme != Uri.UriSchemeHttps) return "Use an https:// URL, so the events are encrypted on the way.";
        if (!string.IsNullOrEmpty(uri.UserInfo)) return "Leave the user name and password out of the URL; check the signature header instead.";
        if (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(uri.Host, out var ip) && IsPrivate(ip)))
            return "Use a public address: webhooks can't be sent to private or local networks.";
        return null;
    }

    internal static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.Equals(IPAddress.IPv6Any);
        var b = ip.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
    }

    private static (string Name, string Url, List<string> Events)? Check(WebhookRequest r, FieldErrors errors)
    {
        if (r.Name?.Trim().Length > WebhookSubscription.NameMax) errors.Add("name", $"Use {WebhookSubscription.NameMax} characters or fewer.");
        if (UrlProblem(r.Url) is { } bad) errors.Add("url", bad);
        var events = (r.Events ?? []).Select(e => e.Trim()).Where(e => e.Length > 0).ToList();
        if (events.Count == 0) errors.Add("events", "Choose at least one event, e.g. workorder.completed.");
        foreach (var e in events.Where(e => !WebhookSubscription.EventNames.Contains(e)
                     && !(e.EndsWith(".*", StringComparison.Ordinal) && WebhookSubscription.EventNames.Any(x => x.StartsWith(e[..^1], StringComparison.Ordinal)))))
            errors.Add("events", $"\"{e}\" isn't an event. Choose from {string.Join(", ", WebhookSubscription.EventNames)}, or a group like purchase_request.*.");
        return errors.Any ? null : ((r.Name ?? "").Trim() is { Length: > 0 } n ? n : new Uri(r.Url!.Trim()).Host, r.Url!.Trim(), events);
    }

    internal static async Task<IResult> List(IntegrationDbContext db, CancellationToken ct) =>
        TypedResults.Ok((await db.Webhooks.AsNoTracking().OrderBy(w => w.Name).ToListAsync(ct)).Select(Response).ToList());

    internal static async Task<IResult> Get(Guid id, IntegrationDbContext db, CancellationToken ct) =>
        await db.Webhooks.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id, ct) is { } hook ? TypedResults.Ok(Response(hook)) : NoSuchWebhook();

    internal static async Task<IResult> Create(WebhookRequest request, ClientCaller caller, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (Check(request, errors) is not { } v) return errors.ToResult();
        var now = clock.GetUtcNow();
        var hook = WebhookSubscription.Create(caller.TenantId, v.Name, v.Url, v.Events, caller.ActorName, now);
        db.Webhooks.Add(hook);
        await outbox.PublishAsync(caller.Activity("integration", "webhook.created", "webhook", hook.Id, $"Added the webhook {hook.Name} ({hook.Url}) for {string.Join(", ", hook.Events)}.", now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Created($"/webhooks/{hook.Id}", new WebhookSecretResponse(Response(hook), hook.Secret));
    }

    internal static async Task<IResult> Update(Guid id, WebhookRequest request, ClientCaller caller, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var hook = await db.Webhooks.FirstOrDefaultAsync(w => w.Id == id, ct);
        if (hook is null) return NoSuchWebhook();
        var errors = new FieldErrors();
        if (Check(request, errors) is not { } v) return errors.ToResult();
        var now = clock.GetUtcNow();
        hook.Update(v.Name, v.Url, v.Events, request.Active ?? hook.Active);
        await outbox.PublishAsync(caller.Activity("integration", "webhook.updated", "webhook", hook.Id,
            $"Changed the webhook {hook.Name} ({hook.Url}){(hook.Active ? "" : ", turned off")}.", now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Ok(Response(hook));
    }

    internal static async Task<IResult> Delete(Guid id, ClientCaller caller, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox, TimeProvider clock,
        CancellationToken ct)
    {
        var hook = await db.Webhooks.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id, ct);
        if (hook is null) return NoSuchWebhook();
        // Plain deletes (no version check): a delivery may be settling the failure count at this very moment.
        await db.Deliveries.Where(d => d.SubscriptionId == id).ExecuteDeleteAsync(ct);
        await db.Webhooks.Where(w => w.Id == id).ExecuteDeleteAsync(ct);
        await outbox.PublishAsync(caller.Activity("integration", "webhook.deleted", "webhook", hook.Id, $"Deleted the webhook {hook.Name} ({hook.Url}).", clock.GetUtcNow()));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.NoContent();
    }

    internal static async Task<IResult> RotateSecret(Guid id, ClientCaller caller, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var hook = await db.Webhooks.FirstOrDefaultAsync(w => w.Id == id, ct);
        if (hook is null) return NoSuchWebhook();
        var secret = hook.RotateSecret();
        await outbox.PublishAsync(caller.Activity("integration", "webhook.secret_rotated", "webhook", hook.Id, $"Gave the webhook {hook.Name} a new signing secret.", clock.GetUtcNow()));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Ok(new WebhookSecretResponse(Response(hook), secret));
    }

    internal static async Task<IResult> Deliveries(Guid id, int? page, int? pageSize, IntegrationDbContext db, CancellationToken ct)
    {
        if (!await db.Webhooks.AnyAsync(w => w.Id == id, ct)) return NoSuchWebhook();
        var query = db.Deliveries.AsNoTracking().Where(d => d.SubscriptionId == id);
        var size = Math.Clamp(pageSize ?? 50, 1, 200);
        var number = Math.Max(page ?? 1, 1);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(d => d.CreatedAt).ThenByDescending(d => d.Id).Skip((number - 1) * size).Take(size).ToListAsync(ct);
        return TypedResults.Ok(new DeliveryPage(rows.Select(Response).ToList(), total, number, size));
    }

    internal static async Task<IResult> Resend(Guid id, Guid deliveryId, ClientCaller caller, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var hook = await db.Webhooks.FirstOrDefaultAsync(w => w.Id == id, ct);
        if (hook is null) return NoSuchWebhook();
        if (!hook.Active) return Problems.Conflict($"The webhook {hook.Name} is off. Turn it back on to send deliveries again.");
        var original = await db.Deliveries.AsNoTracking().FirstOrDefaultAsync(d => d.Id == deliveryId && d.SubscriptionId == id, ct);
        if (original is null) return Problems.NotFound("This webhook has no delivery with this id. Reload the log.");
        var now = clock.GetUtcNow();
        var again = WebhookDelivery.Create(caller.TenantId, id, original.Event, original.Payload, now, original.Id);
        db.Deliveries.Add(again);
        await outbox.PublishAsync(new DeliverWebhook(caller.TenantId, again.Id));
        await outbox.PublishAsync(caller.Activity("integration", "webhook.resent", "webhook", hook.Id, $"Sent {original.Event} to {hook.Name} again.", now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Accepted($"/webhooks/{id}/deliveries", Response(again));
    }

    internal static async Task<IResult> Ping(Guid id, ClientCaller caller, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox, TimeProvider clock,
        CancellationToken ct)
    {
        var hook = await db.Webhooks.FirstOrDefaultAsync(w => w.Id == id, ct);
        if (hook is null) return NoSuchWebhook();
        if (!hook.Active) return Problems.Conflict($"The webhook {hook.Name} is off. Turn it back on to send a test.");
        var now = clock.GetUtcNow();
        var delivery = WebhookEventsHandler.Delivery(caller.TenantId, hook.Id, "ping", new { message = "Hello from Inventra." }, now);
        db.Deliveries.Add(delivery);
        await outbox.PublishAsync(new DeliverWebhook(caller.TenantId, delivery.Id));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Accepted($"/webhooks/{id}/deliveries", Response(delivery));
    }
}
