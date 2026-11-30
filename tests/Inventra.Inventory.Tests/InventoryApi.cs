using System.Collections.Concurrent;
using System.Net.Http.Json;
using Inventra.Contracts.Access;
using Inventra.Contracts.Inventory;
using Inventra.Contracts.WorkOrders;
using Inventra.Inventory.Api;
using Inventra.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: AssemblyFixture(typeof(Inventra.Inventory.Tests.InventoryApi))]

namespace Inventra.Inventory.Tests;

public sealed class InventoryApi : ServiceApi<Program>
{
    protected override string Name => "inventory";
    protected override string ConnectionName => "inventorydb";
    protected override Type[] ObservedHandlers => [typeof(ObservedInventoryEvents)];

    public FakeWorkOrders WorkOrders { get; } = new();

    protected override void Configure(IWebHostBuilder builder) => builder.ConfigureTestServices(s =>
    {
        s.RemoveAll<IWorkOrderLookup>();
        s.AddSingleton<IWorkOrderLookup>(WorkOrders);
    });

    public static readonly string[] Storekeeper = ["inventory.read", "inventory.manage"];

    public async Task<Guid> SiteAsync(Guid clientId, string name = "Plant A", bool active = true)
    {
        var id = Guid.NewGuid();
        await DeliverAsync(new SiteCreated(clientId, id, name, name[..2].ToUpperInvariant(), active, DateTimeOffset.UtcNow));
        return id;
    }

    /// <summary>A work order as Work Orders would announce it.</summary>
    public async Task<Guid> WorkOrderAsync(Guid clientId, Guid siteId, string status = "assigned", Guid? assignee = null, Guid? id = null, DateTimeOffset? at = null)
    {
        var woId = id ?? Guid.NewGuid();
        await DeliverAsync(new WorkOrderStatusChanged(clientId, woId, "WO-000010", Guid.NewGuid(), "approved", status, "Pat Planner", at ?? DateTimeOffset.UtcNow,
            "Replace bearing", siteId, null, assignee, assignee is null ? null : "Tess Technician", null, assignee is not null));
        return woId;
    }

    public static async Task<T> Ok<T>(Task<HttpResponseMessage> call) => await Read<T>(await call);

    public static Task<HttpResponseMessage> Post(HttpClient http, string path, object body) => http.PostAsJsonAsync(path, body, TestContext.Current.CancellationToken);
}

/// <summary>Stands in for Work Orders GET /workorders/{id}.</summary>
public sealed class FakeWorkOrders : IWorkOrderLookup
{
    private readonly ConcurrentDictionary<Guid, WorkOrderFacts> _known = new();

    public void Add(WorkOrderFacts w) => _known[w.Id] = w;

    public Task<(LookupResult Result, WorkOrderFacts? WorkOrder)> FindAsync(HttpContext http, Guid workOrderId, CancellationToken ct) =>
        Task.FromResult<(LookupResult, WorkOrderFacts?)>(_known.TryGetValue(workOrderId, out var w) ? (LookupResult.Found, w) : (LookupResult.NotFound, null));
}

public static class ObservedInventoryEvents
{
    public static void Handle(StockLow m, PublishedEvents e) => e.Add(m);

    public static void Handle(InventorySitesRequested m, PublishedEvents e) => e.Add(m);

    public static void Handle(PartChanged m, PublishedEvents e) => e.Add(m);
}
