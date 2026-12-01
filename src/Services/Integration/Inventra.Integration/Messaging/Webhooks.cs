using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inventra.BuildingBlocks.Data;
using Inventra.Contracts.Assets;
using Inventra.Contracts.Integration;
using Inventra.Contracts.Inventory;
using Inventra.Contracts.WorkOrders;
using Inventra.Integration.Api;
using Inventra.Integration.Data;
using Inventra.Integration.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Inventra.Integration.Messaging;

/// <summary>Send (or try again) one webhook delivery. Local to Integration, through its durable queue.</summary>
public sealed record DeliverWebhook(Guid ClientId, Guid DeliveryId);

/// <summary>What answered a delivery: the HTTP status, or the reason there was no answer.</summary>
public sealed record SendResult(int? StatusCode, string? Error);

/// <summary>Posts one signed delivery. Swapped for a fake in tests.</summary>
public interface IWebhookSender
{
    Task<SendResult> SendAsync(string url, string @event, Guid deliveryId, string body, string secret, CancellationToken ct);
}

/// <summary>
/// The real sender: HTTPS POST with a 10-second timeout and no redirects. The host is resolved first and
/// refused when it points at a private, loopback or link-local address (so a webhook can't reach inside).
/// </summary>
internal sealed class HttpWebhookSender(HttpClient http, TimeProvider clock) : IWebhookSender
{
    public async Task<SendResult> SendAsync(string url, string @event, Guid deliveryId, string body, string secret, CancellationToken ct)
    {
        var uri = new Uri(url);
        try
        {
            var addresses = IPAddress.TryParse(uri.Host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(uri.Host, ct);
            if (addresses.Length == 0 || addresses.Any(WebhookEndpoints.IsPrivate))
                return new SendResult(null, "The URL points at a private or local network address, which webhooks can't reach.");
        }
        catch (SocketException)
        {
            return new SendResult(null, $"The host {uri.Host} couldn't be found.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        var timestamp = clock.GetUtcNow().ToUnixTimeSeconds();
        request.Headers.TryAddWithoutValidation("X-Inventra-Event", @event);
        request.Headers.TryAddWithoutValidation("X-Inventra-Delivery", deliveryId.ToString());
        request.Headers.TryAddWithoutValidation("X-Inventra-Signature", WebhookSignature.Header(secret, timestamp, body));
        try
        {
            using var response = await http.SendAsync(request, ct);
            return new SendResult((int)response.StatusCode, null);
        }
        catch (HttpRequestException ex)
        {
            return new SendResult(null, ex.Message);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new SendResult(null, "No answer within 10 seconds.");
        }
    }
}

/// <summary>The signature receivers check: t={unix seconds},v1={hex HMAC-SHA256 of "{t}.{body}" with the webhook's secret}.</summary>
public static class WebhookSignature
{
    public static string Header(string secret, long timestamp, string body)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp.ToString(CultureInfo.InvariantCulture)}.{body}"));
        return $"t={timestamp.ToString(CultureInfo.InvariantCulture)},v1={Convert.ToHexString(mac).ToLowerInvariant()}";
    }
}

/// <summary>
/// Turns Inventra's events into deliveries for every active webhook that wants them. A data backfill
/// (an asset re-sent with no Change, a work order re-sent with the same status) sends nothing.
/// </summary>
public static class WebhookEventsHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static WebhookDelivery Delivery(Guid clientId, Guid subscriptionId, string @event, object data, DateTimeOffset at)
    {
        var id = Guid.CreateVersion7(at);
        var body = JsonSerializer.Serialize(new { id, @event, occurredAt = at, clientId, data }, Json);
        return WebhookDelivery.Create(clientId, subscriptionId, @event, body, at, id: id); // the payload's id is the delivery's id
    }

    public static Task Handle(AssetChanged m, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox, ITenantContext tenant, CancellationToken ct) =>
        m.Change switch
        {
            "created" => FanOutAsync(m.ClientId, "asset.created", m, m.OccurredAt, db, outbox, tenant, ct),
            "updated" or "moved" => FanOutAsync(m.ClientId, "asset.changed", m, m.OccurredAt, db, outbox, tenant, ct),
            "retired" => FanOutAsync(m.ClientId, "asset.retired", m, m.OccurredAt, db, outbox, tenant, ct),
            _ => Task.CompletedTask,
        };

    public static Task Handle(WorkOrderStatusChanged m, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox, ITenantContext tenant, CancellationToken ct) =>
        m.From == m.To ? Task.CompletedTask : FanOutAsync(m.ClientId, "workorder.status_changed", m, m.OccurredAt, db, outbox, tenant, ct);

    public static Task Handle(WorkOrderCompleted m, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox, ITenantContext tenant, CancellationToken ct) =>
        FanOutAsync(m.ClientId, "workorder.completed", m, m.CompletedAt, db, outbox, tenant, ct);

    public static Task Handle(StockLow m, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox, ITenantContext tenant, CancellationToken ct) =>
        FanOutAsync(m.ClientId, "stock.low", m, m.OccurredAt, db, outbox, tenant, ct);

    public static Task Handle(PurchaseRequestChanged m, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox, ITenantContext tenant, CancellationToken ct) =>
        FanOutAsync(m.ClientId, $"purchase_request.{m.Status}", m, m.OccurredAt, db, outbox, tenant, ct);

    private static async Task FanOutAsync(Guid clientId, string @event, object data, DateTimeOffset at, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox,
        ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(clientId, ct);
        var hooks = (await db.Webhooks.AsNoTracking().Where(w => w.Active).ToListAsync(ct)).Where(w => w.Wants(@event)).ToList();
        if (hooks.Count == 0) return;
        foreach (var hook in hooks)
        {
            var delivery = Delivery(clientId, hook.Id, @event, data, at);
            db.Deliveries.Add(delivery);
            await outbox.PublishAsync(new DeliverWebhook(clientId, delivery.Id));
        }

        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }
}

/// <summary>
/// Sends a delivery. A 2xx answer is success. Anything else is tried again after a growing pause
/// (Webhooks:RetryDelaysSeconds, default 1 min, 5 min, 30 min, 2 h, 6 h); after the last attempt it has
/// failed for good, and after <see cref="WebhookSubscription.DisableAfter"/> such failures in a row the webhook is turned off.
/// </summary>
public static class DeliverWebhookHandler
{
    public static async Task Handle(DeliverWebhook command, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox, ITenantContext tenant,
        IWebhookSender sender, IConfiguration config, TimeProvider clock, ILogger<DeliverWebhook> log, CancellationToken ct)
    {
        await tenant.UseAsync(command.ClientId, ct);
        var delivery = await db.Deliveries.FirstOrDefaultAsync(d => d.Id == command.DeliveryId, ct);
        if (delivery is null || delivery.Status != DeliveryStatus.Pending) return; // deleted with its webhook, or already settled
        var hook = await db.Webhooks.AsNoTracking().FirstOrDefaultAsync(w => w.Id == delivery.SubscriptionId, ct);
        if (hook is null) return;
        if (!hook.Active)
        {
            delivery.Attempted(null, "The webhook was turned off before this could be sent.", clock.GetUtcNow());
            delivery.GaveUp();
            await db.SaveChangesAsync(ct);
            return;
        }

        var result = await sender.SendAsync(hook.Url, delivery.Event, delivery.Id, delivery.Payload, hook.Secret, ct);
        var now = clock.GetUtcNow();
        delivery.Attempted(result.StatusCode, result.Error, now);
        if (delivery.Status == DeliveryStatus.Succeeded)
        {
            await db.SaveChangesAsync(ct);
            // Counted with one statement: several deliveries of the same webhook settle at the same moment.
            await db.Webhooks.Where(w => w.Id == hook.Id).ExecuteUpdateAsync(u => u.SetProperty(w => w.ConsecutiveFailures, 0), ct);
            return;
        }

        var delays = (config["Webhooks:RetryDelaysSeconds"] ?? "60,300,1800,7200,21600")
            .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => TimeSpan.FromSeconds(int.Parse(s, CultureInfo.InvariantCulture))).ToList();
        if (delivery.Attempts <= delays.Count)
        {
            await outbox.ScheduleAsync(command, delays[delivery.Attempts - 1]);
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
            return;
        }

        delivery.GaveUp();
        var reason = $"Turned off after {WebhookSubscription.DisableAfter} deliveries in a row failed (last: {delivery.Problem}). " +
            "Check that the endpoint answers 2xx, then turn the webhook back on.";
        var failures = await db.Database.SqlQuery<int>($"""
            UPDATE webhook_subscriptions SET
                consecutive_failures = consecutive_failures + 1,
                disabled_reason = CASE WHEN active AND consecutive_failures + 1 >= {WebhookSubscription.DisableAfter} THEN {reason} ELSE disabled_reason END,
                active = active AND consecutive_failures + 1 < {WebhookSubscription.DisableAfter}
            WHERE id = {hook.Id}
            RETURNING consecutive_failures AS "Value"
            """).ToListAsync(ct);
        if (failures.SingleOrDefault() == WebhookSubscription.DisableAfter)
        {
            log.LogWarning("Webhook {Webhook} of client {Client} was turned off after repeated failures.", hook.Id, command.ClientId);
            await outbox.PublishAsync(new WebhookDisabled(command.ClientId, hook.Id, hook.Url, reason, now));
            await outbox.PublishAsync(new Contracts.Shared.ClientActivityRecorded(command.ClientId, "integration", "integration", "Integration", "system",
                "webhook.disabled", "webhook", hook.Id, $"Turned off the webhook {hook.Name}: {reason}", null, now));
        }

        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }
}
