using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Inventra.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

[assembly: AssemblyFixture(typeof(Inventra.Notifications.Tests.NotificationsApi))]

namespace Inventra.Notifications.Tests;

public sealed class NotificationsApi : ServiceApi<Program>
{
    protected override string Name => "notifications";
    protected override string ConnectionName => "notificationsdb";

    /// <summary>Stands in for the Expo Push API at the HTTP level, so the real client is exercised.</summary>
    public FakeExpo Expo { get; } = new();

    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Push:Enabled", "true");
        builder.UseSetting("Push:ExpoAccessToken", "test-expo-token");
        builder.UseSetting("Push:ExpoUrl", "https://expo.test/--/api/v2/push/send");
        builder.ConfigureTestServices(s => s.AddHttpClient("IExpoPushClient")
            .ConfigurePrimaryHttpMessageHandler(() => Expo)
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan));
    }
}

/// <summary>Answers like Expo: "ok" tickets, DeviceNotRegistered for tokens in Gone, and 503 for the next FailNext calls.</summary>
public sealed class FakeExpo : HttpMessageHandler
{
    public sealed record Sent(string To, string Title, string Body, string Link, string Kind, string Id, string? Authorization);

    public ConcurrentQueue<Sent> Messages { get; } = new();
    public ConcurrentDictionary<string, bool> Gone { get; } = new();
    private int _failNext;
    public int Calls;

    public void FailNext(int calls) => Interlocked.Exchange(ref _failNext, calls);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        if (Interlocked.Decrement(ref _failNext) >= 0) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsArray();
        var tickets = new JsonArray();
        foreach (var m in body)
        {
            var to = m!["to"]!.GetValue<string>();
            Messages.Enqueue(new Sent(to, m["title"]!.GetValue<string>(), m["body"]!.GetValue<string>(), m["data"]!["link"]!.GetValue<string>(),
                m["data"]!["kind"]!.GetValue<string>(), m["data"]!["id"]!.GetValue<string>(), request.Headers.Authorization?.ToString()));
            tickets.Add(Gone.ContainsKey(to)
                ? new JsonObject { ["status"] = "error", ["message"] = $"\"{to}\" is not a registered push notification recipient", ["details"] = new JsonObject { ["error"] = "DeviceNotRegistered" } }
                : new JsonObject { ["status"] = "ok", ["id"] = Guid.NewGuid().ToString() });
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(new JsonObject { ["data"] = tickets }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
    }

    public async Task<List<Sent>> WaitForAsync(Func<Sent, bool> match, int count = 1)
    {
        for (var i = 0; i < 300; i++)
        {
            var found = Messages.Where(match).ToList();
            if (found.Count >= count) return found;
            await Task.Delay(50);
        }

        throw new TimeoutException($"Expected {count} push(es) to arrive; got {Messages.Count(match)}.");
    }
}
