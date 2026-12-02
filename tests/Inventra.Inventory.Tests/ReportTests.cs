using System.Net;
using Inventra.Contracts.WorkOrders;
using Inventra.Inventory.Api;
using Inventra.Testing;
using static Inventra.Inventory.Tests.InventoryApi;
using static Inventra.Testing.ServiceApi<Program>;

namespace Inventra.Inventory.Tests;

public sealed class ReportTests(InventoryApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Stock_is_valued_parts_usage_is_counted_and_the_ledger_exports()
    {
        var client = Guid.NewGuid();
        var site = await api.SiteAsync(client, "Plant A");
        var keeper = api.Client(TestUser.Member(client, "Sam Storekeeper", [.. Storekeeper, "reports.view"]) with { Sites = [site] });
        var store = await Ok<StoreResponse>(Post(keeper, "/stores", new { siteId = site, name = "Main store" }));
        var bearing = await Ok<PartResponse>(Post(keeper, "/parts", new { number = "BRG-1", name = "Bearing", unit = "each", unitCost = 4.5m }));
        var oil = await Ok<PartResponse>(Post(keeper, "/parts", new { number = "OIL-1", name = "Oil", unit = "l", unitCost = 2m }));
        await Ok<StockChangeResponse>(Post(keeper, "/movements/receive", new { storeId = store.Id, partId = bearing.Id, quantity = 10 }));
        await Ok<StockChangeResponse>(Post(keeper, "/movements/receive", new { storeId = store.Id, partId = oil.Id, quantity = 2.5m }));

        var wo = Guid.NewGuid();
        var asset = Guid.NewGuid();
        await api.DeliverAsync(new WorkOrderStatusChanged(client, wo, "WO-000001", asset, "approved", "in_progress", "Pat", DateTimeOffset.UtcNow, "Replace bearing", site,
            null, null, null, null, false, "PMP-0001"));
        await Ok<WorkOrderPartsResponse>(Post(keeper, $"/work-orders/{wo}/parts", new { partId = bearing.Id, storeId = store.Id, quantity = 2 }));
        await api.DeliverAsync(new WorkOrderCompleted(client, wo, "WO-000001", asset, "Replace bearing", DateTimeOffset.UtcNow, "Pat", 30, []));
        await Ok<StockChangeResponse>(Post(keeper, "/movements/return", new { storeId = store.Id, partId = bearing.Id, quantity = 1, workOrderId = wo }));

        var value = Assert.Single(await Read<List<StoreValuation>>(await keeper.GetAsync("/reports/stock-valuation", Ct)));
        Assert.Equal(("Main store", "Plant A", 2, 9 * 4.5m + 2.5m * 2m), (value.StoreName, value.SiteName, value.Parts, value.Value));
        var lines = (await (await keeper.GetAsync("/reports/stock-valuation?format=csv", Ct)).Content.ReadAsStringAsync(Ct)).TrimStart('﻿')
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Store,Site,Part number,Part,Category,Unit,On hand,Reserved,Unit cost,Value", lines[0]);
        Assert.Equal("Main store,Plant A,BRG-1,Bearing,,each,9,0,4.5,40.5", lines[1]);

        var byWo = Assert.Single(await Read<List<PartsUsageRow>>(await keeper.GetAsync("/reports/parts-usage", Ct)));
        Assert.Equal((wo, "WO-000001 Replace bearing", "PMP-0001", 1m, 4.5m), (byWo.Key, byWo.Label, byWo.AssetTag, byWo.Quantity, byWo.Value));
        var byAsset = Assert.Single(await Read<List<PartsUsageRow>>(await keeper.GetAsync("/reports/parts-usage?groupBy=asset", Ct)));
        Assert.Equal((asset, "PMP-0001", 1, 2), (byAsset.Key, byAsset.Label, byAsset.WorkOrders, byAsset.Lines));
        Assert.Equal("BRG-1 Bearing", Assert.Single(await Read<List<PartsUsageRow>>(await keeper.GetAsync("/reports/parts-usage?groupBy=part", Ct))).Label);
        Assert.Equal("Group by work_order, asset or part.", (await FieldErrors(await keeper.GetAsync("/reports/parts-usage?groupBy=store", Ct)))["groupBy"][0]);

        var ledger = (await (await keeper.GetAsync($"/movements/export?partId={bearing.Id}", Ct)).Content.ReadAsStringAsync(Ct)).TrimStart('﻿')
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("At (UTC),Kind,Store,Part number,Part,Unit,Quantity,On hand after,Unit cost,Work order,Reason,By", ledger[0]);
        Assert.Equal(4, ledger.Length); // receive, issue, return
        Assert.Contains(",issue,Main store,BRG-1,Bearing,each,-2,8,,WO-000001,", string.Join("\n", ledger));
        Assert.Equal("Choose csv or xlsx.", (await FieldErrors(await keeper.GetAsync("/movements/export?format=json", Ct)))["format"][0]);
        var xlsx = await keeper.GetAsync("/movements/export?format=xlsx", Ct);
        Assert.Equal((byte)'P', (await xlsx.Content.ReadAsByteArrayAsync(Ct))[0]);

        var noReports = api.Client(TestUser.Member(client, "Reader", "inventory.read") with { Sites = [site] });
        Assert.Contains("View reports", await Problem(await noReports.GetAsync("/reports/stock-valuation", Ct), HttpStatusCode.Forbidden));
        var elsewhere = api.Client(TestUser.Member(client, "Far", "inventory.read", "reports.view") with { Sites = [Guid.NewGuid()] });
        Assert.Empty(await Read<List<StoreValuation>>(await elsewhere.GetAsync("/reports/stock-valuation", Ct)));
    }

    [Fact]
    public async Task Parts_are_announced_for_search_and_sent_again_on_request()
    {
        var client = Guid.NewGuid();
        var keeper = api.Client(TestUser.Member(client, "Sam", Storekeeper));
        var part = await Ok<PartResponse>(Post(keeper, "/parts", new { number = "FLT-9", name = "Filter", unit = "each", category = "Filters" }));
        var created = await api.Events.WaitForAsync<Contracts.Inventory.PartChanged>(e => e.PartId == part.Id);
        Assert.Equal(("FLT-9", "Filters", true), (created.Number, created.Category, created.Active));
        await Ok<PartResponse>(Post(keeper, $"/parts/{part.Id}/archive", new { }));
        await api.Events.WaitForAsync<Contracts.Inventory.PartChanged>(e => e.PartId == part.Id && !e.Active);
        var count = api.Events.All<Contracts.Inventory.PartChanged>().Count(e => e.PartId == part.Id);
        await api.DeliverAsync(new Contracts.Search.SearchIndexRequested(client, DateTimeOffset.UtcNow));
        await api.Events.WaitForAsync<Contracts.Inventory.PartChanged>(e => e.PartId == part.Id && api.Events.All<Contracts.Inventory.PartChanged>().Count(x => x.PartId == part.Id) > count);
    }
}
