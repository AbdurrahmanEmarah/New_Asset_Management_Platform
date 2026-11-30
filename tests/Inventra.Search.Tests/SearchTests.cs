using System.Net;
using Inventra.Contracts.Access;
using Inventra.Contracts.Assets;
using Inventra.Contracts.Inventory;
using Inventra.Contracts.Search;
using Inventra.Contracts.WorkOrders;
using Inventra.Search.Api;
using Inventra.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Inventra.Testing.ServiceApi<Program>;

namespace Inventra.Search.Tests;

public sealed class SearchTests(SearchApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TestUser Member(Guid client, string name, Guid[] sites, params string[] permissions) =>
        TestUser.Member(client, name, permissions) with { Sites = sites };

    private async Task<SearchResponse> FindAsync(TestUser user, string query) =>
        await Read<SearchResponse>(await api.Client(user).GetAsync($"/search?{query}", Ct));

    private async Task<(Guid Client, Guid SiteA, Guid SiteB)> WorldAsync()
    {
        var client = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await api.DeliverAsync(new SiteCreated(client, a, "Plant A", "PA", true, DateTimeOffset.UtcNow));
        await api.DeliverAsync(new SiteCreated(client, b, "Plant B", "PB", true, DateTimeOffset.UtcNow));
        // The first search asks for the index; afterwards everything comes by events.
        await FindAsync(Member(client, "Owner", [], "owner"), "q=warmup");
        return (client, a, b);
    }

    private static AssetChanged Asset(Guid client, Guid site, string tag, string name, string values = "", Guid? id = null, DateTimeOffset? at = null) =>
        new(client, id ?? Guid.NewGuid(), tag, name, Guid.NewGuid(), site, false, at ?? DateTimeOffset.UtcNow, "Pump", "Plant room 2", values);

    [Fact]
    public async Task Assets_are_found_by_tag_name_type_location_and_field_values_with_prefixes_and_without_accents()
    {
        var (client, siteA, _) = await WorldAsync();
        var pump = Asset(client, siteA, "PMP-000012", "Chilled water pump Café", "AB-1234 Grundfos 12.5");
        await api.DeliverAsync(pump);
        var owner = Member(client, "Owner", [], "owner");

        foreach (var q in new[] { "PMP-000012", "pmp 0000", "000012", "chill", "cafe", "grundfos", "AB-1234", "plant room", "pump" })
        {
            var hit = Assert.Single((await FindAsync(owner, $"q={Uri.EscapeDataString(q)}")).Items);
            Assert.Equal(("asset", pump.AssetId, "PMP-000012 Chilled water pump Café", $"/assets/{pump.AssetId}", "Plant A"), (hit.Type, hit.Id, hit.Title, hit.Link, hit.SiteName));
        }

        Assert.Empty((await FindAsync(owner, "q=chilled+boiler")).Items); // every word must match
        await api.DeliverAsync(pump with { Name = "Old name", OccurredAt = pump.OccurredAt.AddMinutes(-1) }); // late, older news
        Assert.Single((await FindAsync(owner, "q=chilled")).Items);
        await api.DeliverAsync(pump with { Retired = true, OccurredAt = pump.OccurredAt.AddMinutes(1) });
        Assert.Contains("Retired", Assert.Single((await FindAsync(owner, "q=chilled")).Items).Subtitle);
    }

    [Fact]
    public async Task Each_result_type_keeps_its_own_permissions_and_site_scope()
    {
        var (client, siteA, siteB) = await WorldAsync();
        await api.DeliverAsync(Asset(client, siteA, "PMP-1", "Pump alpha"));
        await api.DeliverAsync(Asset(client, siteB, "PMP-2", "Pump beta"));
        var tess = Member(client, "Tess", [siteA], "assets.read", "workorders.read", "workorders.complete");
        var rita = Member(client, "Rita", [siteA], "workorders.read", "workorders.request");
        var planner = Member(client, "Pat", [siteA], "workorders.read", "workorders.assign");
        WorkOrderStatusChanged Wo(Guid site, string number, Guid? requester, Guid? assignee) =>
            new(client, Guid.NewGuid(), number, Guid.NewGuid(), "", "requested", "x", DateTimeOffset.UtcNow, "Pump leaking", site,
                requester, assignee, assignee is null ? null : "Tess", null, false);
        await api.DeliverAsync(Wo(siteA, "WO-000001", TestCallerDirectory.UserIdOf(rita), null));
        await api.DeliverAsync(Wo(siteA, "WO-000002", null, TestCallerDirectory.UserIdOf(tess)));
        await api.DeliverAsync(Wo(siteB, "WO-000003", null, null));
        await api.DeliverAsync(new PartChanged(client, Guid.NewGuid(), "PMP-SEAL", "Pump seal kit", "Seals", "each", true, DateTimeOffset.UtcNow));

        async Task<List<string>> Titles(TestUser u) => (await FindAsync(u, "q=pump")).Items.Select(i => i.Title).Order().ToList();

        Assert.Equal(["PMP-1 Pump alpha", "WO-000002 Pump leaking"], await Titles(tess));             // assets at A; only her own job
        Assert.Equal(["WO-000001 Pump leaking"], await Titles(rita));                                 // no assets.read; her own request
        Assert.Equal(["WO-000001 Pump leaking", "WO-000002 Pump leaking"], await Titles(planner));   // every job at A, nothing at B
        Assert.Equal(["PMP-SEAL Pump seal kit"], await Titles(Member(client, "Sam", [siteB], "inventory.read")));
        Assert.Equal(6, (await Titles(Member(client, "Owner", [], "owner"))).Count);
        Assert.Equal(6, (await Read<SearchResponse>(await api.Support(client).GetAsync("/search?q=pump", Ct))).Items.Count);
        Assert.Empty(await Titles(Member(Guid.NewGuid(), "Other Co", [], "owner")));

        var parts = await FindAsync(Member(client, "Owner", [], "owner"), "q=pump&types=part");
        Assert.Equal(("part", "Seals · each", "/inventory/parts/"), (parts.Items.Single().Type, parts.Items.Single().Subtitle, parts.Items.Single().Link[..17]));
        Assert.Equal(2, (await FindAsync(Member(client, "Owner", [], "owner"), "q=pump&types=asset,part&limit=2")).Items.Count);
    }

    [Fact]
    public async Task Work_order_titles_and_statuses_follow_their_events()
    {
        var (client, siteA, _) = await WorldAsync();
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        await api.DeliverAsync(new WorkOrderStatusChanged(client, id, "WO-000007", Guid.NewGuid(), "", "requested", "x", at, "Fan noisy", siteA, null, null, null, null, false));
        await api.DeliverAsync(new WorkOrderStatusChanged(client, id, "WO-000007", Guid.NewGuid(), "assigned", "in_progress", "x", at.AddMinutes(1), "Fan very noisy", siteA,
            null, Guid.NewGuid(), "Tess Technician", null, false));
        var owner = Member(client, "Owner", [], "owner");
        var hit = Assert.Single((await FindAsync(owner, "q=WO-000007")).Items);
        Assert.Equal(("WO-000007 Fan very noisy", "In progress · Tess Technician", $"/work-orders/{id}"), (hit.Title, hit.Subtitle, hit.Link));
    }

    [Fact]
    public async Task The_first_search_asks_the_other_services_for_the_index_once()
    {
        var client = Guid.NewGuid();
        var owner = Member(client, "Owner", [], "owner");
        Assert.True((await FindAsync(owner, "q=pump")).Indexing);
        await FindAsync(owner, "q=pump");
        await api.Events.WaitForAsync<SearchIndexRequested>(e => e.ClientId == client);
        Assert.Single(api.Events.All<SearchIndexRequested>(), e => e.ClientId == client);
    }

    [Fact]
    public async Task Searches_are_checked_with_plain_messages()
    {
        var owner = Member(Guid.NewGuid(), "Owner", [], "owner");
        Assert.Equal("Type at least 2 characters to search.", (await FieldErrors(await api.Client(owner).GetAsync("/search?q=a", Ct)))["q"][0]);
        Assert.StartsWith("Use asset, work_order and/or part", (await FieldErrors(await api.Client(owner).GetAsync("/search?q=pump&types=car", Ct)))["types"][0]);
        Assert.Empty((await FindAsync(owner, "q=%27%3A%2A%21%26")).Items); // only punctuation: no query, no error
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Client(null).GetAsync("/search?q=pump", Ct)).StatusCode);
    }
}

public sealed class ContractTests(SearchApi api)
{
    [Fact]
    public async Task The_contract_matches_and_the_model_has_no_pending_changes()
    {
        await api.AssertContractAsync("search");
        await using var scope = api.Services.CreateAsyncScope();
        Assert.False(scope.ServiceProvider.GetRequiredService<Data.SearchDbContext>().Database.HasPendingModelChanges());
    }

    [Fact]
    public Task Every_table_has_a_forced_tenant_policy() => api.AssertRowSecurityAsync(Data.SearchDbContext.TenantTables);
}
