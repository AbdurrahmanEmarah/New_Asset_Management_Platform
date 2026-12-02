using System.Net;
using System.Net.Http.Json;
using Inventra.Contracts.Inventory;
using Inventra.Contracts.Shared;
using Inventra.Contracts.WorkOrders;
using Inventra.Inventory.Api;
using Inventra.Inventory.Domain;
using Inventra.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Inventra.Inventory.Tests.InventoryApi;
using static Inventra.Testing.ServiceApi<Program>;

namespace Inventra.Inventory.Tests;

public sealed class InventoryTests(InventoryApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record World(Guid Client, Guid Site, HttpClient Keeper, StoreResponse Store, PartResponse Part);

    private static TestUser Member(Guid client, string name, Guid[] sites, params string[] permissions) =>
        TestUser.Member(client, name, permissions) with { Sites = sites };

    private async Task<World> WorldAsync(decimal stock = 10)
    {
        var client = Guid.NewGuid();
        var site = await api.SiteAsync(client);
        var keeper = api.Client(Member(client, "Sam Storekeeper", [site], Storekeeper));
        var store = await Ok<StoreResponse>(Post(keeper, "/stores", new { siteId = site, name = "Main store" }));
        var part = await Ok<PartResponse>(Post(keeper, "/parts", new { number = "BRG-6204", name = "Bearing 6204", unit = "each", category = "Bearings", unitCost = 4.5m }));
        if (stock > 0) await Ok<StockChangeResponse>(Post(keeper, "/movements/receive", new { storeId = store.Id, partId = part.Id, quantity = stock }));
        return new World(client, site, keeper, store, part);
    }

    private static async Task<StockLevelResponse> LevelAsync(HttpClient http, Guid store, Guid part) =>
        (await Read<List<StockLevelResponse>>(await http.GetAsync($"/stock?storeId={store}&partId={part}", Ct))).Single();

    // ---- catalogue ------------------------------------------------------------------------------

    [Fact]
    public async Task Parts_have_unique_numbers_plain_validation_and_can_only_be_archived_when_empty()
    {
        var w = await WorldAsync();
        var errors = await FieldErrors(await Post(w.Keeper, "/parts", new { number = "", name = "", unit = "", unitCost = -1 }));
        Assert.Equal("Enter the part number (up to 40 characters), e.g. BRG-6204-2RS.", errors["number"][0]);
        Assert.StartsWith("Enter the part's name", errors["name"][0]);
        Assert.StartsWith("Enter the unit", errors["unit"][0]);
        Assert.Equal("Enter the cost of one unit, from 0 to 10,000,000.", errors["unitCost"][0]);
        Assert.Contains("already in your catalogue", (await FieldErrors(await Post(w.Keeper, "/parts", new { number = "brg-6204", name = "Dup", unit = "each" })))["number"][0]);

        var stocked = await Read<PartResponse>(await w.Keeper.GetAsync($"/parts/{w.Part.Id}", Ct));
        Assert.Equal((10m, 0m, 10m), (stocked.OnHand, stocked.Reserved, stocked.Available));
        Assert.Contains("still has 10 each in stock", await Problem(await Post(w.Keeper, $"/parts/{w.Part.Id}/archive", new { }), HttpStatusCode.Conflict));
        Assert.Contains("its unit can't change", await Problem(await w.Keeper.PutAsJsonAsync($"/parts/{w.Part.Id}",
            new { number = "BRG-6204", name = "Bearing 6204", unit = "kg" }, Ct), HttpStatusCode.Conflict));

        var spare = await Ok<PartResponse>(Post(w.Keeper, "/parts", new { number = "FLT-01", name = "Air filter", unit = "each", compatibleTypeIds = new[] { Guid.Empty } }));
        Assert.False((await Ok<PartResponse>(Post(w.Keeper, $"/parts/{spare.Id}/archive", new { }))).Active);
        Assert.DoesNotContain((await Read<PartPage>(await w.Keeper.GetAsync("/parts", Ct))).Items, x => x.Id == spare.Id);
        Assert.Single((await Read<PartPage>(await w.Keeper.GetAsync("/parts?active=false", Ct))).Items);
        Assert.Contains("is archived", (await FieldErrors(await Post(w.Keeper, "/movements/receive", new { storeId = w.Store.Id, partId = spare.Id, quantity = 1 })))["partId"][0]);
        Assert.True((await Ok<PartResponse>(Post(w.Keeper, $"/parts/{spare.Id}/restore", new { }))).Active);

        Assert.Equal(["BRG-6204"], (await Read<PartPage>(await w.Keeper.GetAsync($"/parts?search=bearing&assetTypeId={Guid.NewGuid()}", Ct))).Items.Select(x => x.Number));
        Assert.Equal(["BRG-6204", "FLT-01"], (await Read<PartPage>(await w.Keeper.GetAsync($"/parts?assetTypeId={Guid.Empty}", Ct))).Items.Select(x => x.Number));
        var reader = api.Client(Member(w.Client, "Rita Reader", [w.Site], "inventory.read"));
        Assert.Contains("Manage parts, stores and stock", await Problem(await Post(reader, "/parts", new { number = "X", name = "X", unit = "each" }), HttpStatusCode.Forbidden));
        Assert.Contains(api.Events.All<ClientActivityRecorded>(), e => e.ClientId == w.Client && e.Action == "part.archived");
    }

    [Fact]
    public async Task Stores_sit_at_sites_and_people_see_only_their_sites()
    {
        var w = await WorldAsync();
        var other = await api.SiteAsync(w.Client, "Plant B");
        var boss = api.Client(Member(w.Client, "Bea Boss", [], Storekeeper));
        var far = await Ok<StoreResponse>(Post(boss, "/stores", new { siteId = other, name = "B store" }));
        Assert.Equal("Plant B", far.SiteName);
        Assert.Contains("already has a store called", (await FieldErrors(await Post(boss, "/stores", new { siteId = other, name = "b STORE" })))["name"][0]);
        Assert.Equal(["Main store"], (await Read<List<StoreResponse>>(await w.Keeper.GetAsync("/stores", Ct))).Select(s => s.Name));
        Assert.Equal(2, (await Read<List<StoreResponse>>(await boss.GetAsync("/stores", Ct))).Count);
        await Problem(await w.Keeper.GetAsync($"/stores/{far.Id}", Ct), HttpStatusCode.NotFound);
        Assert.Contains("Manage parts, stores and stock", await Problem(await Post(w.Keeper, "/stores", new { siteId = other, name = "Mine" }), HttpStatusCode.Forbidden));
        await Problem(await Post(w.Keeper, "/movements/receive", new { storeId = far.Id, partId = w.Part.Id, quantity = 1 }), HttpStatusCode.NotFound);

        var closedSite = await api.SiteAsync(w.Client, "Old depot", active: false);
        Assert.Contains("isn't an active site", (await FieldErrors(await Post(boss, "/stores", new { siteId = closedSite, name = "Depot" })))["siteId"][0]);
        var closed = await Ok<StoreResponse>(w.Keeper.PutAsJsonAsync($"/stores/{w.Store.Id}", new { name = "Main store", active = false }, Ct));
        Assert.False(closed.Active);
        Assert.Contains("is closed", await Problem(await Post(w.Keeper, "/movements/receive", new { storeId = w.Store.Id, partId = w.Part.Id, quantity = 1 }), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task A_client_from_before_inventory_gets_its_sites_once()
    {
        var client = Guid.NewGuid();
        var site = Guid.NewGuid();
        var keeper = api.Client(Member(client, "Early Keeper", [], Storekeeper));
        Assert.Contains("still being loaded", await Problem(await Post(keeper, "/stores", new { siteId = site, name = "Main" }), HttpStatusCode.Conflict));
        await api.Events.WaitForAsync<InventorySitesRequested>(e => e.ClientId == client);
        Assert.Contains("doesn't exist", (await FieldErrors(await Post(keeper, "/stores", new { siteId = site, name = "Main" })))["siteId"][0]);
        await api.DeliverAsync(new Contracts.Access.SiteUpdated(client, site, "Plant A", "PA", true, DateTimeOffset.UtcNow));
        await Ok<StoreResponse>(Post(keeper, "/stores", new { siteId = site, name = "Main" }));
    }

    // ---- movements ------------------------------------------------------------------------------

    [Fact]
    public async Task Every_movement_goes_to_the_ledger_and_on_hand_never_goes_negative()
    {
        var w = await WorldAsync(stock: 10);
        var issued = await Ok<StockChangeResponse>(Post(w.Keeper, "/movements/issue", new { storeId = w.Store.Id, partId = w.Part.Id, quantity = 4, note = "Bench repair" }));
        Assert.Equal((6m, -4m, MovementKind.Issue), (issued.Levels[0].OnHand, issued.Movements[0].Quantity, issued.Movements[0].Kind));
        Assert.Equal("Only 6 each of BRG-6204 Bearing 6204 are on hand in Main store, so 7 can't be taken out.",
            await Problem(await Post(w.Keeper, "/movements/issue", new { storeId = w.Store.Id, partId = w.Part.Id, quantity = 7 }), HttpStatusCode.Conflict));
        Assert.Equal("BRG-6204 is counted in each, so use a whole number.",
            (await FieldErrors(await Post(w.Keeper, "/movements/issue", new { storeId = w.Store.Id, partId = w.Part.Id, quantity = 1.5 })))["quantity"][0]);
        await Ok<StockChangeResponse>(Post(w.Keeper, "/movements/return", new { storeId = w.Store.Id, partId = w.Part.Id, quantity = 1 }));

        Assert.Equal("Say why the stock is corrected, e.g. Stock count 30 Nov (up to 500 characters).",
            (await FieldErrors(await Post(w.Keeper, "/movements/adjust", new { storeId = w.Store.Id, partId = w.Part.Id, countedQuantity = 5 })))["reason"][0]);
        Assert.Contains("either the counted quantity or the change",
            (await FieldErrors(await Post(w.Keeper, "/movements/adjust", new { storeId = w.Store.Id, partId = w.Part.Id, countedQuantity = 5, change = 1, reason = "x" })))["countedQuantity"][0]);
        var counted = await Ok<StockChangeResponse>(Post(w.Keeper, "/movements/adjust", new { storeId = w.Store.Id, partId = w.Part.Id, countedQuantity = 5, reason = "Stock count" }));
        Assert.Equal((5m, -2m), (counted.Levels[0].OnHand, counted.Movements[0].Quantity));
        Assert.Contains("can't be taken out", await Problem(await Post(w.Keeper, "/movements/adjust", new { storeId = w.Store.Id, partId = w.Part.Id, change = -6, reason = "Lost" }), HttpStatusCode.Conflict));

        var second = await Ok<StoreResponse>(Post(w.Keeper, "/stores", new { siteId = w.Site, name = "Van stock" }));
        var moved = await Ok<StockChangeResponse>(Post(w.Keeper, "/movements/transfer", new { fromStoreId = w.Store.Id, toStoreId = second.Id, partId = w.Part.Id, quantity = 2 }));
        Assert.Equal((3m, 2m), (moved.Levels[0].OnHand, moved.Levels[1].OnHand));
        Assert.Equal(moved.Movements[0].TransferId, moved.Movements[1].TransferId);
        var transfers = await Read<MovementPage>(await w.Keeper.GetAsync($"/movements?kind=transfer&partId={w.Part.Id}", Ct));
        Assert.Equal([MovementKind.TransferIn, MovementKind.TransferOut], transfers.Items.Select(m => m.Kind).OrderByDescending(k => k));
        Assert.Single((await Read<MovementPage>(await w.Keeper.GetAsync($"/movements?kind=transfer_out&partId={w.Part.Id}", Ct))).Items);
        Assert.Contains("transfer (both halves)", (await FieldErrors(await w.Keeper.GetAsync("/movements?kind=teleport", Ct)))["kind"][0]);
        Assert.Equal((MovementKind.TransferOut, MovementKind.TransferIn), (moved.Movements[0].Kind, moved.Movements[1].Kind));

        var ledger = await Read<MovementPage>(await w.Keeper.GetAsync($"/movements?partId={w.Part.Id}", Ct));
        Assert.Equal([MovementKind.Adjust, MovementKind.Return, MovementKind.Issue, MovementKind.Receive], ledger.Items.Skip(2).Select(m => m.Kind));
        Assert.Equal([MovementKind.TransferIn, MovementKind.TransferOut], ledger.Items.Take(2).Select(m => m.Kind).OrderByDescending(k => k)); // same moment
        Assert.Equal(10m - 4 + 1 - 2 - 2, ledger.Items.Where(m => m.Store.Id == w.Store.Id).Sum(m => m.Quantity)); // the ledger adds up to on hand
        foreach (var action in new[] { "stock.received", "stock.issued", "stock.returned", "stock.adjusted", "stock.transferred" })
            Assert.Contains(api.Events.All<ClientActivityRecorded>(), e => e.ClientId == w.Client && e.Action == action);

        // The ledger can't be rewritten, even by the database owner.
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.InventoryDbContext>();
        await scope.ServiceProvider.GetRequiredService<BuildingBlocks.Data.ITenantContext>().UseAsync(w.Client, Ct);
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE stock_movements SET quantity = 0", Ct));
        Assert.Contains("append-only", ex.Message);
    }

    [Fact]
    public async Task Parallel_issues_never_take_more_than_is_on_hand()
    {
        var w = await WorldAsync(stock: 5);
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ =>
            Post(api.Client(Member(w.Client, "Sam Storekeeper", [w.Site], Storekeeper)), "/movements/issue", new { storeId = w.Store.Id, partId = w.Part.Id, quantity = 1 })));
        Assert.Equal(5, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(0m, (await LevelAsync(w.Keeper, w.Store.Id, w.Part.Id)).OnHand);
    }

    [Fact]
    public async Task Low_stock_is_announced_once_a_day_when_free_stock_drops_below_the_minimum()
    {
        var w = await WorldAsync(stock: 10);
        var level = await Ok<StockLevelResponse>(w.Keeper.PutAsJsonAsync($"/stock/{w.Store.Id}/{w.Part.Id}", new { minLevel = 4, reorderQuantity = 20, bin = "A-03-2" }, Ct));
        Assert.Equal((4m, 20m, "A-03-2", false), (level.MinLevel, level.ReorderQuantity, level.Bin, level.Low));
        await Ok<StockChangeResponse>(Post(w.Keeper, "/movements/issue", new { storeId = w.Store.Id, partId = w.Part.Id, quantity = 6 }));
        Assert.DoesNotContain(api.Events.All<StockLow>(), e => e.PartId == w.Part.Id); // 4 free: not below 4
        await Ok<StockChangeResponse>(Post(w.Keeper, "/movements/issue", new { storeId = w.Store.Id, partId = w.Part.Id, quantity = 1 }));
        await Ok<StockChangeResponse>(Post(w.Keeper, "/movements/issue", new { storeId = w.Store.Id, partId = w.Part.Id, quantity = 1 }));
        var low = await api.Events.WaitForAsync<StockLow>(e => e.PartId == w.Part.Id);
        Assert.Equal((3m, 4m, 20m, w.Site, "Main store"), (low.Available, low.MinLevel, low.ReorderQuantity, low.SiteId, low.StoreName));
        Assert.Single(api.Events.All<StockLow>(), e => e.PartId == w.Part.Id);
        Assert.Equal([w.Part.Id], (await Read<List<StockLevelResponse>>(await w.Keeper.GetAsync("/stock?low=true", Ct))).Select(l => l.Part.Id));
    }

    // ---- work order parts -----------------------------------------------------------------------

    [Fact]
    public async Task Planned_parts_reserve_stock_and_completion_issues_the_used_quantity_once()
    {
        var w = await WorldAsync(stock: 10);
        var tech = Member(w.Client, "Tess Technician", [w.Site], "inventory.read", "workorders.read", "workorders.complete");
        var techId = TestCallerDirectory.UserIdOf(tech);
        var wo = await api.WorkOrderAsync(w.Client, w.Site, assignee: techId);
        var techHttp = api.Client(tech);

        var planned = await Ok<WorkOrderPartsResponse>(Post(techHttp, $"/work-orders/{wo}/parts", new { partId = w.Part.Id, storeId = w.Store.Id, quantity = 4 }));
        var line = Assert.Single(planned.Lines);
        Assert.Equal((4m, PartLineState.Planned, (string?)null), (line.Planned, line.State, planned.CannotPlanReason));
        Assert.Equal((10m, 4m, 6m), Tuple(await LevelAsync(w.Keeper, w.Store.Id, w.Part.Id)));
        Assert.Equal("Only 6 each of BRG-6204 Bearing 6204 are free in Main store (4 reserved for other work). Plan less, choose another store, or receive more first.",
            await Problem(await Post(w.Keeper, $"/work-orders/{wo}/parts", new { partId = w.Part.Id, storeId = w.Store.Id, quantity = 7 }), HttpStatusCode.Conflict));
        Assert.Contains("can't be taken out", await Problem(await Post(w.Keeper, "/movements/issue", new { storeId = w.Store.Id, partId = w.Part.Id, quantity = 11 }), HttpStatusCode.Conflict));

        var other = api.Client(Member(w.Client, "Tom Other", [w.Site], "inventory.read", "workorders.read", "workorders.complete"));
        Assert.Contains("Only the person assigned", await Problem(await Post(other, $"/work-orders/{wo}/parts", new { partId = w.Part.Id, storeId = w.Store.Id, quantity = 1 }), HttpStatusCode.Forbidden));

        Assert.Contains("Raise the planned quantity first", (await FieldErrors(await techHttp.PutAsJsonAsync($"/work-orders/{wo}/parts/{line.Id}", new { usedQuantity = 5 }, Ct)))["usedQuantity"][0]);
        var used = await Ok<WorkOrderPartsResponse>(techHttp.PutAsJsonAsync($"/work-orders/{wo}/parts/{line.Id}", new { quantity = 5, usedQuantity = 3 }, Ct));
        Assert.Equal((5m, 3m), (used.Lines[0].Planned, used.Lines[0].Used));
        Assert.Equal(5m, (await LevelAsync(w.Keeper, w.Store.Id, w.Part.Id)).Reserved);

        var completed = new WorkOrderCompleted(w.Client, wo, "WO-000010", Guid.NewGuid(), "Replace bearing", DateTimeOffset.UtcNow, "Tess Technician", 30, []);
        await api.DeliverAsync(completed);
        await api.DeliverAsync(completed); // redelivered: nothing more
        Assert.Equal((7m, 0m, 7m), Tuple(await LevelAsync(w.Keeper, w.Store.Id, w.Part.Id)));
        var after = await Read<WorkOrderPartsResponse>(await techHttp.GetAsync($"/work-orders/{wo}/parts", Ct));
        Assert.Equal((PartLineState.Issued, 3m), (after.Lines[0].State, after.Lines[0].Issued));
        var issue = Assert.Single((await Read<MovementPage>(await w.Keeper.GetAsync($"/movements?workOrderId={wo}", Ct))).Items);
        Assert.Equal((-3m, "WO-000010", "Tess Technician"), (issue.Quantity, issue.WorkOrderNumber, issue.ByName));
        Assert.Contains(api.Events.All<ClientActivityRecorded>(), e => e.ClientId == w.Client && e.Action == "workorder_part.issued" && e.ActorKind == "system");

        await api.WorkOrderAsync(w.Client, w.Site, "completed", techId, wo);
        Assert.Contains("is completed, so its parts can't be changed",
            await Problem(await Post(techHttp, $"/work-orders/{wo}/parts", new { partId = w.Part.Id, storeId = w.Store.Id, quantity = 1 }), HttpStatusCode.Conflict));
    }

    private static (decimal, decimal, decimal) Tuple(StockLevelResponse l) => (l.OnHand, l.Reserved, l.Available);

    [Fact]
    public async Task Cancelling_a_work_order_releases_its_reservations_and_removing_a_line_does_too()
    {
        var w = await WorldAsync(stock: 10);
        var planner = api.Client(Member(w.Client, "Pat Planner", [w.Site], "inventory.read", "workorders.read", "workorders.assign"));
        var wo = await api.WorkOrderAsync(w.Client, w.Site, "approved");
        var first = (await Ok<WorkOrderPartsResponse>(Post(planner, $"/work-orders/{wo}/parts", new { partId = w.Part.Id, storeId = w.Store.Id, quantity = 3 }))).Lines[0];
        await Ok<WorkOrderPartsResponse>(Post(planner, $"/work-orders/{wo}/parts", new { partId = w.Part.Id, storeId = w.Store.Id, quantity = 2 }));
        Assert.Equal(5m, (await LevelAsync(w.Keeper, w.Store.Id, w.Part.Id)).Reserved);

        var left = await Ok<WorkOrderPartsResponse>(planner.DeleteAsync($"/work-orders/{wo}/parts/{first.Id}", Ct));
        Assert.Single(left.Lines);
        Assert.Equal(2m, (await LevelAsync(w.Keeper, w.Store.Id, w.Part.Id)).Reserved);

        var cancelled = new WorkOrderStatusChanged(w.Client, wo, "WO-000010", Guid.NewGuid(), "approved", "cancelled", "Pat Planner", DateTimeOffset.UtcNow.AddSeconds(1),
            "Replace bearing", w.Site, null, null, null, null, false);
        await api.DeliverAsync(cancelled);
        await api.DeliverAsync(cancelled);
        Assert.Equal((10m, 0m, 10m), Tuple(await LevelAsync(w.Keeper, w.Store.Id, w.Part.Id)));
        var lines = await Read<WorkOrderPartsResponse>(await planner.GetAsync($"/work-orders/{wo}/parts", Ct));
        Assert.Equal(PartLineState.Released, lines.Lines.Single().State);
        Assert.Contains("is cancelled", lines.CannotPlanReason);
    }

    [Fact]
    public async Task Recording_only_the_used_quantity_keeps_the_plan_and_zero_used_releases_everything()
    {
        var w = await WorldAsync(stock: 10);
        var planner = api.Client(Member(w.Client, "Pat Planner", [w.Site], "inventory.read", "workorders.read", "workorders.assign"));
        var wo = await api.WorkOrderAsync(w.Client, w.Site, "in_progress");
        var some = (await Ok<WorkOrderPartsResponse>(Post(planner, $"/work-orders/{wo}/parts", new { partId = w.Part.Id, storeId = w.Store.Id, quantity = 4 }))).Lines[0];
        var other = await Ok<PartResponse>(Post(w.Keeper, "/parts", new { number = "SEAL-1", name = "Seal", unit = "each" }));
        await Ok<StockChangeResponse>(Post(w.Keeper, "/movements/receive", new { storeId = w.Store.Id, partId = other.Id, quantity = 3 }));
        var none = (await Ok<WorkOrderPartsResponse>(Post(planner, $"/work-orders/{wo}/parts", new { partId = other.Id, storeId = w.Store.Id, quantity = 2 }))).Lines[1];

        var updated = await Ok<WorkOrderPartsResponse>(planner.PutAsJsonAsync($"/work-orders/{wo}/parts/{some.Id}", new { usedQuantity = 1 }, Ct));
        Assert.Equal((4m, 1m), (updated.Lines[0].Planned, updated.Lines[0].Used)); // the plan (and its reservation) stays
        await Ok<WorkOrderPartsResponse>(planner.PutAsJsonAsync($"/work-orders/{wo}/parts/{none.Id}", new { usedQuantity = 0 }, Ct));

        await api.DeliverAsync(new WorkOrderCompleted(w.Client, wo, "WO-000010", Guid.NewGuid(), "Replace bearing", DateTimeOffset.UtcNow, "Pat Planner", 10, []));
        Assert.Equal((9m, 0m, 9m), Tuple(await LevelAsync(w.Keeper, w.Store.Id, w.Part.Id)));   // 1 issued, 3 released
        Assert.Equal((3m, 0m, 3m), Tuple(await LevelAsync(w.Keeper, w.Store.Id, other.Id)));     // nothing issued, 2 released
        var lines = (await Read<WorkOrderPartsResponse>(await planner.GetAsync($"/work-orders/{wo}/parts", Ct))).Lines;
        Assert.Equal([(PartLineState.Issued, 1m), (PartLineState.Issued, 0m)], lines.Select(l => (l.State, l.Issued)));
        Assert.Single((await Read<MovementPage>(await w.Keeper.GetAsync($"/movements?workOrderId={wo}", Ct))).Items);
    }

    [Fact]
    public async Task A_work_order_inventory_has_not_heard_of_is_fetched_from_work_orders()
    {
        var w = await WorldAsync();
        var known = Guid.NewGuid();
        api.WorkOrders.Add(new WorkOrderFacts(known, "WO-000099", "Fix pump", w.Site, "assigned", null, DateTimeOffset.UtcNow));
        var parts = await Ok<WorkOrderPartsResponse>(Post(w.Keeper, $"/work-orders/{known}/parts", new { partId = w.Part.Id, storeId = w.Store.Id, quantity = 1 }));
        Assert.Equal("WO-000099", parts.Number);
        await Problem(await w.Keeper.GetAsync($"/work-orders/{Guid.NewGuid()}/parts", Ct), HttpStatusCode.NotFound);
    }

    // ---- purchasing -----------------------------------------------------------------------------

    [Fact]
    public async Task Purchase_requests_go_from_draft_to_received_and_receiving_books_the_stock()
    {
        var w = await WorldAsync(stock: 0);
        var approver = api.Client(Member(w.Client, "Ann Approver", [w.Site], "inventory.read", "purchasing.approve"));
        var errors = await FieldErrors(await Post(w.Keeper, "/purchase-requests", new { storeId = w.Store.Id, lines = new object[] { new { partId = Guid.NewGuid(), quantity = 1 }, new { partId = w.Part.Id, quantity = 0 } } }));
        Assert.Equal("Choose a part from your catalogue.", errors["lines[0].partId"][0]);
        Assert.StartsWith("Enter a quantity above 0", errors["lines[1].quantity"][0]);

        var empty = await Ok<PurchaseRequestResponse>(Post(w.Keeper, "/purchase-requests", new { storeId = w.Store.Id }));
        Assert.Contains("has no lines", await Problem(await Post(w.Keeper, $"/purchase-requests/{empty.Id}/submit", new { }), HttpStatusCode.Conflict));

        var pr = await Ok<PurchaseRequestResponse>(Post(w.Keeper, "/purchase-requests", new { storeId = w.Store.Id, lines = new[] { new { partId = w.Part.Id, quantity = 20 } }, note = "Monthly top-up" }));
        Assert.Equal(("PR-000002", PurchaseStatus.Draft, 90m), (pr.Number, pr.Status, pr.Total)); // unit cost from the catalogue: 20 × 4.5
        Assert.Contains("Only a submitted request", pr.Actions.Single(a => a.Action == "approve").CannotReason);
        Assert.Contains("Only an approved request can be received", await Problem(await Post(w.Keeper, $"/purchase-requests/{pr.Id}/receive", new { }), HttpStatusCode.Conflict));

        var submitted = await Ok<PurchaseRequestResponse>(Post(w.Keeper, $"/purchase-requests/{pr.Id}/submit", new { }));
        Assert.Contains("Approve purchase requests", submitted.Actions.Single(a => a.Action == "approve").CannotReason);
        Assert.Null((await Read<PurchaseRequestResponse>(await approver.GetAsync($"/purchase-requests/{pr.Id}", Ct))).Actions.Single(a => a.Action == "approve").CannotReason);
        Assert.Contains("Only a draft can be changed", await Problem(await w.Keeper.PutAsJsonAsync($"/purchase-requests/{pr.Id}", new { lines = new[] { new { partId = w.Part.Id, quantity = 1 } } }, Ct), HttpStatusCode.Conflict));
        Assert.Contains("Approve purchase requests", await Problem(await Post(w.Keeper, $"/purchase-requests/{pr.Id}/approve", new { }), HttpStatusCode.Forbidden));
        var approved = await Ok<PurchaseRequestResponse>(Post(approver, $"/purchase-requests/{pr.Id}/approve", new { }));
        Assert.Equal((PurchaseStatus.Approved, "Ann Approver"), (approved.Status, approved.DecidedByName));
        Assert.Contains("Manage parts, stores and stock", await Problem(await Post(approver, $"/purchase-requests/{pr.Id}/receive", new { }), HttpStatusCode.Forbidden));

        var received = await Ok<PurchaseRequestResponse>(Post(w.Keeper, $"/purchase-requests/{pr.Id}/receive", new { }));
        Assert.Equal(PurchaseStatus.Received, received.Status);
        Assert.Equal(20m, (await LevelAsync(w.Keeper, w.Store.Id, w.Part.Id)).OnHand);
        var receipt = Assert.Single((await Read<MovementPage>(await w.Keeper.GetAsync($"/movements?kind=receive&partId={w.Part.Id}", Ct))).Items);
        Assert.Equal((pr.Id, 4.5m), (receipt.PurchaseRequestId!.Value, receipt.UnitCost!.Value));
        Assert.Contains("Only an approved request can be received", await Problem(await Post(w.Keeper, $"/purchase-requests/{pr.Id}/receive", new { }), HttpStatusCode.Conflict));

        var other = await Ok<PurchaseRequestResponse>(Post(w.Keeper, "/purchase-requests", new { storeId = w.Store.Id, lines = new[] { new { partId = w.Part.Id, quantity = 1, unitCost = 9.99m } } }));
        await Ok<PurchaseRequestResponse>(Post(w.Keeper, $"/purchase-requests/{other.Id}/submit", new { }));
        Assert.StartsWith("Say why it's rejected", (await FieldErrors(await Post(approver, $"/purchase-requests/{other.Id}/reject", new { })))["reason"][0]);
        var rejected = await Ok<PurchaseRequestResponse>(Post(approver, $"/purchase-requests/{other.Id}/reject", new { reason = "Over budget" }));
        Assert.Equal((PurchaseStatus.Rejected, "Over budget"), (rejected.Status, rejected.RejectReason));
        Assert.Equal(["PR-000003"], (await Read<PurchasePage>(await approver.GetAsync("/purchase-requests?status=rejected", Ct))).Items.Select(i => i.Number));
        foreach (var action in new[] { "purchase.drafted", "purchase.submit", "purchase.approve", "purchase.receive", "purchase.reject" })
            Assert.Contains(api.Events.All<ClientActivityRecorded>(), e => e.ClientId == w.Client && e.Action == action);
    }

    // ---- access ---------------------------------------------------------------------------------

    [Fact]
    public async Task Support_passes_read_freely_and_change_only_with_change_access_and_strangers_see_nothing()
    {
        var w = await WorldAsync();
        var read = api.Support(w.Client);
        Assert.Single(await Read<List<StoreResponse>>(await read.GetAsync("/stores", Ct)));
        Assert.Contains("read-only", await Problem(await Post(read, "/movements/receive", new { storeId = w.Store.Id, partId = w.Part.Id, quantity = 1 }), HttpStatusCode.Forbidden));
        await Ok<StockChangeResponse>(Post(api.Support(w.Client, "change"), "/movements/receive", new { storeId = w.Store.Id, partId = w.Part.Id, quantity = 1 }));
        var audit = await api.Events.WaitForAsync<ClientActivityRecorded>(e => e.ClientId == w.Client && e.Action == "stock.received" && e.ActorKind == "support");
        Assert.NotNull(audit.SupportPassId);

        var stranger = api.Client(Member(Guid.NewGuid(), "Other Co", [], Storekeeper));
        Assert.Empty(await Read<List<StoreResponse>>(await stranger.GetAsync("/stores", Ct)));
        await Problem(await stranger.GetAsync($"/parts/{w.Part.Id}", Ct), HttpStatusCode.NotFound);
        Assert.Contains("View parts and stock", await Problem(await api.Client(Member(w.Client, "No Stock", [], "assets.read")).GetAsync("/parts", Ct), HttpStatusCode.Forbidden));
    }
}
