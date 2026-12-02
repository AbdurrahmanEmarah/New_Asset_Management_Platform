using System.Collections.Concurrent;
using Inventra.Integration.Messaging;
using Inventra.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: AssemblyFixture(typeof(Inventra.Integration.Tests.IntegrationApi))]

namespace Inventra.Integration.Tests;

public sealed class IntegrationApi : ServiceApi<Program>
{
    protected override string Name => "integration";
    protected override string ConnectionName => "integrationdb";

    public FakeReceiver Receiver { get; } = new();

    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Webhooks:RetryDelaysSeconds", "1,1");
        builder.ConfigureTestServices(s =>
        {
            s.RemoveAll<IWebhookSender>();
            s.AddSingleton<IWebhookSender>(Receiver);
        });
    }

    public static readonly string[] Admin = ["integrations.manage", "assets.read", "assets.write", "workorders.read", "inventory.read"];
}

/// <summary>Stands in for clients' endpoints: records what was sent and answers with the status set per URL (default 200).</summary>
public sealed class FakeReceiver : IWebhookSender
{
    public sealed record Received(string Url, string Event, Guid DeliveryId, string Body, string Secret);

    public ConcurrentQueue<Received> All { get; } = new();
    private readonly ConcurrentDictionary<string, int> _answers = new();

    public void Answer(string url, int status) => _answers[url] = status;

    public Task<SendResult> SendAsync(string url, string @event, Guid deliveryId, string body, string secret, CancellationToken ct)
    {
        All.Enqueue(new Received(url, @event, deliveryId, body, secret));
        return Task.FromResult(new SendResult(_answers.GetValueOrDefault(url, 200), null));
    }
}
