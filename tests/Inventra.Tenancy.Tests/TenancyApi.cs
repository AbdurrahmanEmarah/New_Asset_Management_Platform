using Inventra.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Inventra.Tenancy.Api;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wolverine;

namespace Inventra.Tenancy.Tests;

/// <summary>The Tenancy service running in memory against its own throw-away database.</summary>
public sealed class TenancyApi : IAsyncLifetime
{
    private TestDatabase? _db;
    private WebApplicationFactory<Program>? _factory;

    public async ValueTask InitializeAsync()
    {
        _db = await TestDatabase.CreateAsync("tenancy");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:tenancydb", _db.ConnectionString);
            b.UseSetting("Database:MigrateOnStartup", "true");
            b.ConfigureTestServices(s =>
            {
                s.AddTestAuthentication().AddTestMessaging();
                s.RemoveAll<IPlatformServices>();
                s.AddSingleton<IPlatformServices>(Services_);
                s.AddSingleton(Events);
                s.ConfigureWolverine(o => o.Discovery.IncludeType(typeof(ObservedTenancyEvents)));
            });
        });
        _ = _factory.Server; // start now so migrations run once
    }

    public string ConnectionString => _db!.ConnectionString;

    /// <summary>Stands in for the other services on the Health page.</summary>
    public FakePlatformServices Services_ { get; } = new();

    public HttpClient Client(TestUser? user) => _factory!.CreateClient().As(user);

    public IServiceProvider Services => _factory!.Services;

    public PublishedEvents Events { get; } = new();

    /// <summary>Delivers an event the way the bus would and waits until it is handled.</summary>
    public async Task DeliverAsync(object message)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync(message);
    }

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null) await _factory.DisposeAsync();
        if (_db is not null) await _db.DisposeAsync();
    }
}

/// <summary>Two fake services: "assets" is healthy with 2 failed messages, "search" doesn't answer.</summary>
public sealed class FakePlatformServices : IPlatformServices
{
    public static readonly Guid Stuck = Guid.Parse("0197a000-0000-7000-8000-000000000001");

    public IReadOnlyList<string> Names { get; } = ["assets", "search"];

    public List<(string Service, string Action, Guid Id, string? Authorization)> Calls { get; } = [];

    public Task<ServiceHealth> CheckAsync(string service, string? authorization, CancellationToken ct) => Task.FromResult(service == "assets"
        ? new ServiceHealth(service, "healthy", null, 2, 3)
        : new ServiceHealth(service, "unreachable", "No answer (timed out after 5 seconds). Check that the service is running and its database is reachable.", null, 5000));

    public Task<ServiceAnswer<Inventra.BuildingBlocks.Messaging.DeadLetterList>> DeadLettersAsync(string service, int limit, string? authorization, CancellationToken ct) =>
        Task.FromResult(service == "assets"
            ? new ServiceAnswer<Inventra.BuildingBlocks.Messaging.DeadLetterList>(System.Net.HttpStatusCode.OK, new(service, 1,
                [new(Stuck, "Inventra.Contracts.Catalog.AssetTypePublished", "System.InvalidOperationException", "boom", "catalog", null, DateTimeOffset.UtcNow, 0, false)]), null)
            : new(System.Net.HttpStatusCode.BadGateway, null, $"The {service} service didn't answer (timed out after 5 seconds). Check its status on the Health page and try again."));

    public Task<ServiceAnswer<Inventra.BuildingBlocks.Messaging.DeadLetterChanged>> ReplayAsync(string service, Guid id, string? authorization, CancellationToken ct) =>
        Change(service, "replay", id, authorization);

    public Task<ServiceAnswer<Inventra.BuildingBlocks.Messaging.DeadLetterChanged>> DiscardAsync(string service, Guid id, string? authorization, CancellationToken ct) =>
        Change(service, "discard", id, authorization);

    private Task<ServiceAnswer<Inventra.BuildingBlocks.Messaging.DeadLetterChanged>> Change(string service, string action, Guid id, string? authorization)
    {
        lock (Calls) Calls.Add((service, action, id, authorization));
        return Task.FromResult(id == Stuck
            ? new ServiceAnswer<Inventra.BuildingBlocks.Messaging.DeadLetterChanged>(System.Net.HttpStatusCode.OK, new(id, "Inventra.Contracts.Catalog.AssetTypePublished"), null)
            : new(System.Net.HttpStatusCode.NotFound, null, "This failed message isn't there any more: it was replayed or discarded. Reload the list."));
    }
}
