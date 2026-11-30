using System.Net;
using System.Net.Http.Json;
using Inventra.Assets.Api;
using Inventra.Contracts.Assets;
using Inventra.Contracts.WorkOrders;
using Inventra.Testing;
using static Inventra.Testing.ServiceApi<Program>;

namespace Inventra.Assets.Tests;

/// <summary>What Work Orders needs from Assets, and what it gives back.</summary>
public sealed class ServiceHistoryTests(AssetsApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TestUser Manager(Guid client, params Guid[] sites) =>
        TestUser.Member(client, "Max Manager", "assets.read", "assets.write", "assets.transfer", "assets.dispose") with { Sites = sites };

    private async Task<(Guid Client, Guid Site, AssetResponse Asset, HttpClient Http)> AssetAsync()
    {
        var client = await api.ClientAsync();
        var site = await api.SiteAsync(client);
        var type = await api.PumpTypeAsync(client);
        var http = api.Client(Manager(client));
        var asset = await Read<AssetResponse>(await http.PostAsJsonAsync("/assets",
            new CreateAssetRequest(type.TypeId, "Chilled water pump 1", null, site, "Plant room", null, new() { ["serial_number"] = "AB-1234" }), Ct));
        return (client, site, asset, http);
    }

    [Fact]
    public async Task Every_change_to_an_asset_is_announced_for_other_services()
    {
        var (client, site, asset, http) = await AssetAsync();
        var created = await api.Events.WaitForAsync<AssetChanged>(e => e.AssetId == asset.Id);
        Assert.Equal((client, asset.Tag, site, false), (created.ClientId, created.Tag, created.SiteId, created.Retired));

        await Read<AssetResponse>(await http.PutAsJsonAsync($"/assets/{asset.Id}",
            new UpdateAssetRequest("Pump renamed", null, "Plant room", null, new() { ["serial_number"] = "AB-1234" }), Ct));
        await api.Events.WaitForAsync<AssetChanged>(e => e.AssetId == asset.Id && e.Name == "Pump renamed");

        var other = await api.SiteAsync(client, "Annex");
        await Read<AssetResponse>(await http.PostAsJsonAsync($"/assets/{asset.Id}/move", new MoveAssetRequest(other, "Bay 2"), Ct));
        await api.Events.WaitForAsync<AssetChanged>(e => e.AssetId == asset.Id && e.SiteId == other);

        await Read<AssetResponse>(await http.PostAsJsonAsync($"/assets/{asset.Id}/retire", new RetireAssetRequest("Replaced"), Ct));
        await api.Events.WaitForAsync<AssetChanged>(e => e.AssetId == asset.Id && e.Retired);
    }

    [Fact]
    public async Task A_service_without_copies_gets_every_asset_of_the_client_again()
    {
        var (client, _, asset, _) = await AssetAsync();
        var before = api.Events.All<AssetChanged>().Count(e => e.AssetId == asset.Id);
        await api.DeliverAsync(new AssetsRequested(client, "workorders", DateTimeOffset.UtcNow));
        await api.Events.WaitForAsync<AssetChanged>(e => e.AssetId == asset.Id && api.Events.All<AssetChanged>().Count(x => x.AssetId == asset.Id) > before);
    }

    [Fact]
    public async Task Search_gets_every_asset_with_its_type_location_and_values()
    {
        var (client, _, asset, _) = await AssetAsync();
        var before = api.Events.All<AssetChanged>().Count(e => e.AssetId == asset.Id);
        await api.DeliverAsync(new Contracts.Search.SearchIndexRequested(client, DateTimeOffset.UtcNow));
        var sent = await api.Events.WaitForAsync<AssetChanged>(e => e.AssetId == asset.Id && api.Events.All<AssetChanged>().Count(x => x.AssetId == asset.Id) > before);
        Assert.Equal(("Pump", "Plant room"), (sent.TypeName, sent.Location));
        Assert.Contains("AB-1234", sent.ValuesText);
    }

    [Fact]
    public async Task Completed_work_sets_last_serviced_and_adds_one_history_entry()
    {
        var (client, _, asset, http) = await AssetAsync();
        Assert.Null(asset.LastServicedAt);
        var done = DateTimeOffset.UtcNow.AddMinutes(-5);
        var completed = new WorkOrderCompleted(client, Guid.NewGuid(), "WO-000007", asset.Id, "Replace the seal", done, "Tess Technician", 90,
            [new WorkOrderReading("Run hours", 1250, "h")]);
        await api.DeliverAsync(completed);
        await api.DeliverAsync(completed); // redelivered: nothing more
        await api.DeliverAsync(completed with { WorkOrderId = Guid.NewGuid(), Number = "WO-000003", CompletedAt = done.AddDays(-30) }); // older, arrives late

        var reloaded = await Read<AssetResponse>(await http.GetAsync($"/assets/{asset.Id}", Ct));
        Assert.Equal(done.ToUnixTimeMilliseconds(), reloaded.LastServicedAt!.Value.ToUnixTimeMilliseconds());

        var history = await Read<List<AssetHistoryResponse>>(await http.GetAsync($"/assets/{asset.Id}/history", Ct));
        Assert.Equal(["WO-000007", "WO-000003"], history.Select(h => h.Number));
        Assert.Equal(("work_order_completed", "Replace the seal", "Tess Technician"), (history[0].Kind, history[0].Title, history[0].ByName));
        Assert.Equal("90 min of labour. Readings: Run hours: 1250 h.", history[0].Details);
    }

    [Fact]
    public async Task History_follows_site_scope()
    {
        var (client, _, asset, _) = await AssetAsync();
        var elsewhere = api.Client(Manager(client, Guid.NewGuid()));
        await Problem(await elsewhere.GetAsync($"/assets/{asset.Id}/history", Ct), HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Client(null).GetAsync($"/assets/{asset.Id}/history", Ct)).StatusCode);
    }
}
