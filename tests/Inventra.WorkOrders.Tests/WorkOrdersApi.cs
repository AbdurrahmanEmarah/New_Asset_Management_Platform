using System.Collections.Concurrent;
using System.Net.Http.Json;
using Inventra.Contracts.Access;
using Inventra.Contracts.Assets;
using Inventra.Contracts.WorkOrders;
using Inventra.Testing;
using Inventra.WorkOrders.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: AssemblyFixture(typeof(Inventra.WorkOrders.Tests.WorkOrdersApi))]

namespace Inventra.WorkOrders.Tests;

public sealed class WorkOrdersApi : ServiceApi<Program>
{
    protected override string Name => "workorders";
    protected override string ConnectionName => "workordersdb";
    protected override Type[] ObservedHandlers => [typeof(ObservedWorkOrderEvents)];

    public FakePeople People { get; } = new();
    public FakeAssets Assets { get; } = new();

    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("PmGenerator:IntervalMinutes", "0");
        builder.ConfigureTestServices(s =>
        {
            s.RemoveAll<IPeopleDirectory>();
            s.AddSingleton<IPeopleDirectory>(People);
            s.RemoveAll<IAssetLookup>();
            s.AddSingleton<IAssetLookup>(Assets);
        });
    }

    /// <summary>An asset, as Assets would announce it.</summary>
    public async Task<Guid> AssetAsync(Guid clientId, Guid? siteId, Guid? typeId = null, string tag = "PMP-0001", bool retired = false, Guid? id = null, DateTimeOffset? at = null)
    {
        var assetId = id ?? Guid.NewGuid();
        await DeliverAsync(new AssetChanged(clientId, assetId, tag, $"Pump {tag}", typeId ?? Guid.NewGuid(), siteId, retired, at ?? DateTimeOffset.UtcNow, "Pump"));
        return assetId;
    }

    /// <summary>A member, with permissions at these sites (none: all sites), who can be given work if they complete it.</summary>
    public TestUser Member(Guid clientId, string name, Guid[] sites, params string[] permissions)
    {
        var user = TestUser.Member(clientId, name, permissions) with { Sites = sites };
        if (permissions.Contains("workorders.complete")) People.Add(clientId, new PersonInfo(UserId(user), name, user.Email!), sites);
        return user;
    }

    public static Guid UserId(TestUser user) => TestCallerDirectory.UserIdOf(user);

    public static readonly string[] Planner =
        ["workorders.read", "workorders.request", "workorders.approve", "workorders.assign", "workorders.complete", "workorders.close", "pm.manage"];

    public static readonly string[] Technician = ["workorders.read", "workorders.request", "workorders.complete"];

    public static readonly string[] Requester = ["workorders.read", "workorders.request"];

    public static async Task<WorkOrderResponse> RaiseAsync(HttpClient client, Guid assetId, string title = "Pump leaking at the seal", object[]? checklist = null, string? dueOn = null)
    {
        var response = await client.PostAsJsonAsync("/workorders", new { assetId, title, description = "Drips under the seal.", priority = "high", dueOn, checklist = checklist ?? [] });
        return await Read<WorkOrderResponse>(response);
    }

    public static async Task<WorkOrderResponse> MoveAsync(HttpClient client, Guid id, string action, object? body = null) =>
        await Read<WorkOrderResponse>(await client.PostAsJsonAsync($"/workorders/{id}/{action}", body ?? new { }));
}

/// <summary>Stands in for Assets GET /assets/{id}: assets Assets has but whose AssetChanged hasn't arrived.</summary>
public sealed class FakeAssets : IAssetLookup
{
    private readonly ConcurrentDictionary<Guid, AssetFacts> _assets = new();
    private readonly ConcurrentDictionary<Guid, bool> _down = new();

    public void Add(AssetFacts asset) => _assets[asset.Id] = asset;

    /// <summary>Assets doesn't answer for this asset (down, or the caller can't read assets).</summary>
    public void Unavailable(Guid assetId) => _down[assetId] = true;

    public Task<(AssetLookupResult Result, AssetFacts? Asset)> FindAsync(HttpContext http, Guid assetId, CancellationToken ct) =>
        Task.FromResult<(AssetLookupResult, AssetFacts?)>(
            _down.ContainsKey(assetId) ? (AssetLookupResult.Unavailable, null)
            : _assets.TryGetValue(assetId, out var a) ? (AssetLookupResult.Found, a)
            : (AssetLookupResult.NotFound, null));
}

/// <summary>Stands in for Access /internal/people (who holds workorders.complete at which sites) and /sites (names).</summary>
public sealed class FakePeople : IPeopleDirectory
{
    private readonly ConcurrentDictionary<Guid, string> _sites = new();

    public void Site(Guid id, string name) => _sites[id] = name;

    public Task<IReadOnlyDictionary<Guid, string>> SiteNamesAsync(HttpContext http, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>(_sites));

    private readonly ConcurrentBag<(Guid Client, PersonInfo Person, Guid[] Sites)> _people = [];

    public void Add(Guid client, PersonInfo person, Guid[] sites) => _people.Add((client, person, sites));

    public Task<IReadOnlyList<PersonInfo>> WhoCanAsync(HttpContext http, string permission, Guid? siteId, CancellationToken ct)
    {
        var raw = http.Request.Headers[TestUser.Header].ToString();
        var client = TestUser.Decode(raw).TenantId ?? Guid.Parse(http.Request.Headers["X-Support-Pass"].ToString().Split(':')[1]);
        IReadOnlyList<PersonInfo> list = _people
            .Where(p => p.Client == client && (p.Sites.Length == 0 || (siteId is { } s && p.Sites.Contains(s))))
            .Select(p => p.Person).ToList();
        return Task.FromResult(list);
    }
}

/// <summary>Stands in for Assets and other subscribers: records what Work Orders publishes.</summary>
public static class ObservedWorkOrderEvents
{
    public static void Handle(WorkOrderStatusChanged m, PublishedEvents e) => e.Add(m);

    public static void Handle(WorkOrderCompleted m, PublishedEvents e) => e.Add(m);

    public static void Handle(AssetsRequested m, PublishedEvents e) => e.Add(m);

    public static void Handle(WorkOrderOverdue m, PublishedEvents e) => e.Add(m);
}
