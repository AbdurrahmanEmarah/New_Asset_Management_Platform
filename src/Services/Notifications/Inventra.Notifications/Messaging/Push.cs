using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Inventra.BuildingBlocks.Data;
using Inventra.Notifications.Api;
using Inventra.Notifications.Data;
using Inventra.Notifications.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wolverine.EntityFrameworkCore;

namespace Inventra.Notifications.Messaging;

public sealed class PushOptions
{
    public const string Section = "Push";

    /// <summary>Off by default (locally, in tests and CI), so nothing calls Expo unless it's switched on.</summary>
    public bool Enabled { get; set; }

    /// <summary>Optional: needed only when the Expo project has "enhanced push security" on.</summary>
    public string? ExpoAccessToken { get; set; }

    public string ExpoUrl { get; set; } = "https://exp.host/--/api/v2/push/send";
}

/// <summary>Push the new notifications to their people's phones. Local to Notifications, published with the notifications.</summary>
public sealed record PushNotifications(Guid ClientId, IReadOnlyList<Guid> NotificationIds);

/// <summary>Up to 100 messages for one call to Expo, retried on its own.</summary>
public sealed record SendExpoPush(Guid ClientId, IReadOnlyList<ExpoMessage> Messages);

/// <summary>One Expo push message. Data holds link, kind and id, so the app can open the right screen.</summary>
public sealed record ExpoMessage(
    string To, string Title, string Body, IReadOnlyDictionary<string, string> Data,
    [property: JsonPropertyName("sound")] string Sound = "default",
    [property: JsonPropertyName("channelId")] string ChannelId = "default");

/// <summary>Expo's answer for one message, in the order sent. Error is e.g. DeviceNotRegistered.</summary>
public sealed record ExpoTicket(string Status, string? Message, string? Error);

/// <summary>Raised for an answer worth trying again (no answer, 429 or 5xx); Wolverine retries with growing pauses.</summary>
public sealed class ExpoUnavailableException(string message) : Exception(message);

public interface IExpoPushClient
{
    Task<IReadOnlyList<ExpoTicket>> SendAsync(IReadOnlyList<ExpoMessage> messages, CancellationToken ct);
}

/// <summary>The Expo Push API over HTTPS (https://docs.expo.dev/push-notifications/sending-notifications/).</summary>
internal sealed class ExpoPushClient(HttpClient http, IOptions<PushOptions> options) : IExpoPushClient
{
    private sealed record Answer(List<AnswerTicket>? Data, List<AnswerError>? Errors);
    private sealed record AnswerTicket(string Status, string? Message, AnswerDetails? Details);
    private sealed record AnswerDetails(string? Error);
    private sealed record AnswerError(string? Code, string? Message);

    public async Task<IReadOnlyList<ExpoTicket>> SendAsync(IReadOnlyList<ExpoMessage> messages, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, options.Value.ExpoUrl) { Content = JsonContent.Create(messages) };
        if (!string.IsNullOrWhiteSpace(options.Value.ExpoAccessToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.ExpoAccessToken);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new ExpoUnavailableException($"Expo didn't answer: {ex.Message}");
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                throw new ExpoUnavailableException($"Expo answered {(int)response.StatusCode}; the push will be tried again.");
            var answer = await response.Content.ReadFromJsonAsync<Answer>(ct);
            if (!response.IsSuccessStatusCode || answer?.Data is null)
            {
                // A request Expo refuses as a whole (e.g. a bad access token) won't get better by retrying.
                var why = answer?.Errors?.FirstOrDefault() is { } e ? $"{e.Code}: {e.Message}" : $"HTTP {(int)response.StatusCode}";
                return messages.Select(_ => new ExpoTicket("error", $"Expo refused the request ({why}).", null)).ToList();
            }

            return answer.Data.Select(t => new ExpoTicket(t.Status, t.Message, t.Details?.Error)).ToList();
        }
    }
}

/// <summary>Finds the phones for new notifications (the person's own, or everyone in a site notice's audience) and queues the pushes in batches of 100.</summary>
public static class PushNotificationsHandler
{
    public const int BatchSize = 100;

    public static async Task Handle(PushNotifications command, NotificationsDbContext db, IDbContextOutbox<NotificationsDbContext> outbox, ITenantContext tenant,
        IOptions<PushOptions> options, CancellationToken ct)
    {
        if (!options.Value.Enabled) return;
        await tenant.UseAsync(command.ClientId, ct);
        var notifications = await db.Notifications.AsNoTracking().Where(n => command.NotificationIds.Contains(n.Id)).ToListAsync(ct);
        if (notifications.Count == 0) return;
        var users = notifications.Where(n => n.UserId != null).Select(n => n.UserId!.Value).Distinct().ToList();
        var audience = notifications.Any(n => n.UserId == null);
        var devices = await db.Devices.AsNoTracking().Where(d => users.Contains(d.UserId) || audience).ToListAsync(ct);

        var messages = new List<ExpoMessage>();
        foreach (var n in notifications)
        {
            var to = n.UserId is { } person
                ? devices.Where(d => d.UserId == person)
                : devices.Where(d => d.Audiences.Any(a => a.Permission == n.AudiencePermission && a.Covers(n.SiteId)));
            messages.AddRange(to.Select(d => d.Token).Distinct().Select(token => new ExpoMessage(token, n.Title, n.Body,
                new Dictionary<string, string> { ["link"] = n.Link, ["kind"] = n.Kind, ["id"] = n.Id.ToString() })));
        }

        if (messages.Count == 0) return;
        foreach (var batch in messages.Chunk(BatchSize)) await outbox.PublishAsync(new SendExpoPush(command.ClientId, batch));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }
}

/// <summary>
/// Sends one batch. No answer, 429 or 5xx: thrown, so Wolverine tries again (after 0.2 s, 1 s, 5 s, then 30 s, 2 min,
/// 10 min, then the dead letters). Phones Expo reports as DeviceNotRegistered (app removed) are forgotten.
/// </summary>
public static class SendExpoPushHandler
{
    public static async Task Handle(SendExpoPush command, NotificationsDbContext db, ITenantContext tenant, IExpoPushClient expo, ILogger<SendExpoPush> log,
        CancellationToken ct)
    {
        var tickets = await expo.SendAsync(command.Messages, ct);
        var gone = new List<string>();
        for (var i = 0; i < tickets.Count && i < command.Messages.Count; i++)
        {
            if (tickets[i].Status == "ok") continue;
            if (tickets[i].Error == "DeviceNotRegistered") gone.Add(command.Messages[i].To);
            else log.LogWarning("Expo didn't accept a push for client {Client}: {Error} {Message}", command.ClientId, tickets[i].Error, tickets[i].Message);
        }

        if (gone.Count == 0) return;
        await tenant.UseAsync(command.ClientId, ct);
        await db.Devices.Where(d => gone.Contains(d.Token)).ExecuteDeleteAsync(ct);
        log.LogInformation("Forgot {Count} phone(s) of client {Client} that Expo reports as no longer registered.", gone.Count, command.ClientId);
    }
}
