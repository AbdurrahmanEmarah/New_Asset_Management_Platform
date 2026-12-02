using System.Text.Json;
using System.Text.RegularExpressions;

namespace Inventra.EndToEnd.Tests;

/// <summary>Milestone 05: parts, stores, the stock ledger, parts on work orders, purchase requests, low stock.</summary>
public sealed class InventoryTests(PlatformStack stack) : AccessTest(stack)
{
    private sealed record Depot(string Company, IPage Owner, IPage Planner, IPage Tech, IPage KeeperA, IPage KeeperB,
        string SiteA, string SiteB, string AssetId, string StoreA, string PartId, string PartNumber);

    [Fact]
    public async Task Parts_planned_on_a_job_are_reserved_then_issued_and_low_stock_reaches_the_storekeeper()
    {
        var d = await DepotAsync("Inv");
        await PostOkAsync(d.Owner, "/api/inventory/movements/receive", new { storeId = d.StoreA, partId = d.PartId, quantity = 5, unitCost = (decimal?)null, note = "First delivery" });
        await SetMinimumAsync(d.Owner, d.StoreA, d.PartId, 2);

        // The Stock page shows the 5 received.
        await d.Owner.GotoAsync($"{Stack.ClientUrl}/inventory/stock?store={d.StoreA}");
        var row = StockRow(d.Owner, d.PartNumber);
        await Expect(row).ToContainTextAsync("5");

        // A job at site A, approved and assigned to the Technician.
        var wo = await RaiseAsync(d.Owner, d.AssetId, "Replace bearing");
        var woId = wo.GetProperty("id").GetString()!;
        await PostOkAsync(d.Planner, $"/api/workorders/workorders/{woId}/approve");
        var techId = (await ApiAsync(d.Tech, "GET", "/me")).Body.GetProperty("userId").GetString();
        await PostOkAsync(d.Planner, $"/api/workorders/workorders/{woId}/assign", new { assigneeId = techId });

        // The Planner plans 3 on the job's Parts card; 2 stay free, so 3 more are refused with the sentence.
        await d.Planner.GotoAsync($"{Stack.ClientUrl}/work-orders/{woId}");
        await d.Planner.GetByRole(AriaRole.Button, new() { Name = "Plan a part" }).ClickAsync();
        var plan = d.Planner.GetByRole(AriaRole.Dialog);
        await plan.GetByRole(AriaRole.Combobox, new() { Name = "Part" }).SelectOptionAsync(new SelectOptionValue { Label = $"{d.PartNumber} · Bearing 6204" });
        await plan.GetByRole(AriaRole.Combobox, new() { Name = "From store" }).SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await plan.GetByLabel(new Regex("^Quantity")).FillAsync("3");
        await plan.GetByRole(AriaRole.Button, new() { Name = "Plan part" }).ClickAsync();
        await Expect(plan).ToBeHiddenAsync();
        var parts = d.Planner.Locator("section").Filter(new() { Has = d.Planner.GetByRole(AriaRole.Heading, new() { Name = "Parts" }) });
        await Expect(parts.GetByRole(AriaRole.Row).Filter(new() { HasText = d.PartNumber })).ToContainTextAsync("3");
        var level = await LevelAsync(d.Owner, d.StoreA, d.PartId);
        Assert.Equal((5m, 3m, 2m), (level.GetProperty("onHand").GetDecimal(), level.GetProperty("reserved").GetDecimal(), level.GetProperty("available").GetDecimal()));
        var tooMany = await ApiAsync(d.Planner, "POST", $"/api/inventory/work-orders/{woId}/parts", new { partId = d.PartId, storeId = d.StoreA, quantity = 3 });
        Assert.True(tooMany.Status == 409, $"Planning 3 more answered {tooMany.Status}: {tooMany.Body}");
        Assert.StartsWith("Only 2 ", tooMany.Detail);

        // The Technician records 2 used and completes; Inventory issues them and releases the rest.
        await PostOkAsync(d.Tech, $"/api/workorders/workorders/{woId}/start");
        await d.Tech.GotoAsync($"{Stack.ClientUrl}/work-orders/{woId}");
        await d.Tech.GetByRole(AriaRole.Button, new() { Name = $"Record use of {d.PartNumber}" }).ClickAsync();
        var use = d.Tech.GetByRole(AriaRole.Dialog);
        await use.GetByLabel(new Regex("^Used")).FillAsync("2");
        await use.GetByRole(AriaRole.Button).Filter(new() { HasTextRegex = new Regex("^(Save|Record)") }).ClickAsync();
        await Expect(use).ToBeHiddenAsync();
        await PostOkAsync(d.Tech, $"/api/workorders/workorders/{woId}/complete", new { note = "Bearing replaced." });

        var issued = await EventuallyAsync(async () =>
        {
            var lines = (await ApiAsync(d.Planner, "GET", $"/api/inventory/work-orders/{woId}/parts")).Body.GetProperty("lines");
            var line = lines.EnumerateArray().Single();
            return line.GetProperty("state").GetString() == "issued" ? line : (JsonElement?)null;
        });
        Assert.Equal(2m, issued.GetProperty("issued").GetDecimal());
        level = await LevelAsync(d.Owner, d.StoreA, d.PartId);
        Assert.Equal((3m, 0m), (level.GetProperty("onHand").GetDecimal(), level.GetProperty("reserved").GetDecimal()));

        // Count it down to 1, below the minimum of 2: low in Stock, and the Storekeeper at A is told.
        await PostOkAsync(d.Owner, "/api/inventory/movements/adjust", new { storeId = d.StoreA, partId = d.PartId, countedQuantity = 1, change = (decimal?)null, reason = "Stock count" });
        await d.Owner.GotoAsync($"{Stack.ClientUrl}/inventory/stock?store={d.StoreA}&low=1");
        await Expect(StockRow(d.Owner, d.PartNumber)).ToContainTextAsync("Low");

        await ExpectBellAsync(d.KeeperA, $"Low stock: {d.PartNumber} Bearing 6204");
        await d.KeeperA.GetByRole(AriaRole.Group, new() { Name = "Notifications" }).GetByText($"Low stock: {d.PartNumber}", new() { Exact = false }).First.ClickAsync();
        await d.KeeperA.WaitForURLAsync(new Regex($"/inventory/stock\\?store={d.StoreA}&low=1$"));
        await Expect(StockRow(d.KeeperA, d.PartNumber)).ToBeVisibleAsync();
    }

    [Fact]
    public async Task A_purchase_request_is_submitted_approved_and_received_and_rejecting_needs_a_reason()
    {
        var d = await DepotAsync("Buy", people: Who.Keepers);
        var draft = await PostOkAsync(d.KeeperA, "/api/inventory/purchase-requests", new { storeId = d.StoreA, lines = new[] { new { partId = d.PartId, quantity = 4, unitCost = (decimal?)null } }, note = "Restock" }, 201);
        var prId = draft.GetProperty("id").GetString()!;
        Assert.Matches("^PR-\\d{6}$", draft.GetProperty("number").GetString()!);
        Assert.Equal("draft", draft.GetProperty("status").GetString());

        await PostOkAsync(d.KeeperA, $"/api/inventory/purchase-requests/{prId}/submit");
        // The Storekeeper can't approve their own request (no purchasing.approve); the Owner can.
        Assert.Equal(403, (await ApiAsync(d.KeeperA, "POST", $"/api/inventory/purchase-requests/{prId}/approve")).Status);
        await PostOkAsync(d.Owner, $"/api/inventory/purchase-requests/{prId}/approve");
        var received = await PostOkAsync(d.KeeperA, $"/api/inventory/purchase-requests/{prId}/receive");
        Assert.Equal("received", received.GetProperty("status").GetString());

        var moves = (await ApiAsync(d.KeeperA, "GET", $"/api/inventory/movements?storeId={d.StoreA}&partId={d.PartId}&kind=receive")).Body;
        var receive = Assert.Single(Items(moves));
        Assert.Equal(prId, receive.GetProperty("purchaseRequestId").GetString());
        Assert.Equal(4m, (await LevelAsync(d.KeeperA, d.StoreA, d.PartId)).GetProperty("onHand").GetDecimal());

        // A second request is rejected: only with a reason.
        var second = await PostOkAsync(d.KeeperA, "/api/inventory/purchase-requests", new { storeId = d.StoreA, lines = new[] { new { partId = d.PartId, quantity = 50, unitCost = (decimal?)null } }, note = "Too many" }, 201);
        var secondId = second.GetProperty("id").GetString()!;
        await PostOkAsync(d.KeeperA, $"/api/inventory/purchase-requests/{secondId}/submit");
        var noReason = await ApiAsync(d.Owner, "POST", $"/api/inventory/purchase-requests/{secondId}/reject", new { reason = "" });
        Assert.True(noReason.Status == 400, $"Rejecting without a reason answered {noReason.Status}: {noReason.Body}");
        var rejected = await PostOkAsync(d.Owner, $"/api/inventory/purchase-requests/{secondId}/reject", new { reason = "Order 10, not 50." });
        Assert.Equal("rejected", rejected.GetProperty("status").GetString());
        Assert.Equal("Order 10, not 50.", rejected.GetProperty("rejectReason").GetString());
    }

    [Fact]
    public async Task The_ledger_needs_reasons_moves_stock_between_stores_and_never_goes_below_zero()
    {
        var d = await DepotAsync("Ledger", people: Who.None);
        var storeA2 = await UntilCreatedAsync(d.Owner, "/api/inventory/stores", new { siteId = d.SiteA, name = "Annex", active = true });
        await PostOkAsync(d.Owner, "/api/inventory/movements/receive", new { storeId = d.StoreA, partId = d.PartId, quantity = 6, unitCost = (decimal?)null, note = (string?)null });

        var noReason = await ApiAsync(d.Owner, "POST", "/api/inventory/movements/adjust", new { storeId = d.StoreA, partId = d.PartId, countedQuantity = (decimal?)null, change = -1, reason = "" });
        Assert.True(noReason.Status == 400, $"Adjusting without a reason answered {noReason.Status}: {noReason.Body}");

        await PostOkAsync(d.Owner, "/api/inventory/movements/transfer", new { fromStoreId = d.StoreA, toStoreId = storeA2, partId = d.PartId, quantity = 2, note = "Annex needs some" });
        Assert.Equal(4m, (await LevelAsync(d.Owner, d.StoreA, d.PartId)).GetProperty("onHand").GetDecimal());
        Assert.Equal(2m, (await LevelAsync(d.Owner, storeA2, d.PartId)).GetProperty("onHand").GetDecimal());
        var pair = Items((await ApiAsync(d.Owner, "GET", $"/api/inventory/movements?partId={d.PartId}")).Body)
            .Where(m => m.GetProperty("kind").GetString() is "transfer_out" or "transfer_in").ToList();
        Assert.Equal(2, pair.Count);
        Assert.Single(pair.Select(m => m.GetProperty("transferId").GetString()).Distinct());

        var tooMany = await ApiAsync(d.Owner, "POST", "/api/inventory/movements/issue", new { storeId = d.StoreA, partId = d.PartId, quantity = 5, workOrderId = (string?)null, note = (string?)null });
        Assert.True(tooMany.Status == 409, $"Issuing more than on hand answered {tooMany.Status}: {tooMany.Body}");
        Assert.StartsWith("Only 4 each", tooMany.Detail);
        Assert.Equal(4m, (await LevelAsync(d.Owner, d.StoreA, d.PartId)).GetProperty("onHand").GetDecimal());
    }

    [Fact]
    public async Task Stores_are_scoped_by_site_and_receiving_needs_inventory_manage()
    {
        var d = await DepotAsync("InvScope", people: Who.All);

        var storesB = (await ApiAsync(d.KeeperB, "GET", "/api/inventory/stores")).Body.GetRawText();
        Assert.DoesNotContain(d.StoreA, storesB, StringComparison.Ordinal);
        Assert.Equal(404, (await ApiAsync(d.KeeperB, "GET", $"/api/inventory/stores/{d.StoreA}")).Status);

        var refused = await ApiAsync(d.Tech, "POST", "/api/inventory/movements/receive", new { storeId = d.StoreA, partId = d.PartId, quantity = 1, unitCost = (decimal?)null, note = (string?)null });
        Assert.True(refused.Status == 403, $"A Technician receiving answered {refused.Status}: {refused.Body}");
        Assert.False(string.IsNullOrWhiteSpace(refused.Detail));

        await d.Tech.GotoAsync($"{Stack.ClientUrl}/inventory/movements");
        var receive = d.Tech.GetByRole(AriaRole.Group, new() { Name = "Record a movement" }).GetByRole(AriaRole.Button, new() { Name = "Receive" });
        await Expect(receive).ToHaveAttributeAsync("aria-disabled", "true");
        Assert.False(string.IsNullOrWhiteSpace(await receive.GetAttributeAsync("title")));
    }

    private enum Who { None, Keepers, All }

    /// <summary>A client with sites A and B, a pump at A, store "Main store" at A, a part (each), and the people asked for.</summary>
    private async Task<Depot> DepotAsync(string prefix, Who people = Who.All)
    {
        var (company, owner) = await JoinedClientAsync(prefix);
        var id = Guid.NewGuid().ToString("N")[..6];
        var siteA = await IdOfAsync(owner, "POST", "/sites", new { name = $"Site A {id}", code = "STA", isActive = true });
        var siteB = await IdOfAsync(owner, "POST", "/sites", new { name = $"Site B {id}", code = "STB", isActive = true });
        var typeId = await IdOfAsync(owner, "POST", "/api/catalog/types/from-template", new { templateKey = "pump", name = "Pump", tagPrefix = "PMP" });
        var asset = await UntilLoadedAsync(owner, "POST", "/api/assets/assets",
            new { typeId, name = "Pump P-1", statusKey = (string?)null, siteId = siteA, location = (string?)null, parentId = (string?)null, values = new { } });
        Assert.True(asset.Status == 201, $"Creating the asset answered {asset.Status}: {asset.Body}");
        var storeA = await UntilCreatedAsync(owner, "/api/inventory/stores", new { siteId = siteA, name = "Main store", active = true });
        var number = $"BRG-{id}".ToUpperInvariant();
        var partId = await IdOfAsync(owner, "POST", "/api/inventory/parts",
            new { number, name = "Bearing 6204", description = (string?)null, unit = "each", category = "Bearings", compatibleTypeIds = Array.Empty<string>(), unitCost = 12.5m });

        IPage planner = owner, tech = owner, keeperA = owner, keeperB = owner;
        if (people == Who.All)
        {
            planner = await MemberAsync(owner, company, "Pia Planner", "Maintenance Planner", $"Site A {id}");
            tech = await MemberAsync(owner, company, "Tess Tech", "Technician", $"Site A {id}");
        }
        if (people is Who.All or Who.Keepers)
        {
            keeperA = await MemberAsync(owner, company, "Kim Keeper", "Storekeeper", $"Site A {id}");
            if (people == Who.All) keeperB = await MemberAsync(owner, company, "Ben Beyond", "Storekeeper", $"Site B {id}");
        }
        return new Depot(company, owner, planner, tech, keeperA, keeperB, siteA, siteB, asset.Body.GetProperty("id").GetString()!, storeA, partId, number);
    }

    /// <summary>A store's site arrives in Inventory by event, so creating it may first say "try again in a few seconds".</summary>
    private async Task<string> UntilCreatedAsync(IPage page, string path, object body)
    {
        var result = await UntilLoadedAsync(page, "POST", path, body);
        Assert.True(result.Status == 201, $"POST {path} answered {result.Status}: {result.Body}");
        return result.Body.GetProperty("id").GetString()!;
    }

    private async Task<JsonElement> PostOkAsync(IPage page, string path, object? body = null, int expected = 200)
    {
        var result = await ApiAsync(page, "POST", path, body);
        Assert.True(result.Status == expected || (expected == 200 && result.Status is 201 or 204),
            $"POST {path} answered {result.Status}: {result.Body}");
        return result.Body;
    }

    private async Task SetMinimumAsync(IPage page, string storeId, string partId, decimal min)
    {
        var result = await ApiAsync(page, "PUT", $"/api/inventory/stock/{storeId}/{partId}", new { minLevel = min, reorderQuantity = 5, bin = "A-1" });
        Assert.True(result.Status == 200, $"Setting the minimum answered {result.Status}: {result.Body}");
    }

    private async Task<JsonElement> LevelAsync(IPage page, string storeId, string partId)
    {
        var result = await ApiAsync(page, "GET", $"/api/inventory/stock?storeId={storeId}&partId={partId}");
        Assert.True(result.Status == 200, $"Stock answered {result.Status}: {result.Body}");
        return Items(result.Body).Single();
    }

    private static IEnumerable<JsonElement> Items(JsonElement body) =>
        body.ValueKind == JsonValueKind.Array ? body.EnumerateArray() : body.GetProperty("items").EnumerateArray();

    private static ILocator StockRow(IPage page, string partNumber) =>
        page.GetByRole(AriaRole.Region, new() { Name = "Stock levels" }).GetByRole(AriaRole.Row).Filter(new() { HasText = partNumber });

    /// <summary>Work order completion reaches Inventory by event; poll for up to 20 seconds.</summary>
    private static async Task<JsonElement> EventuallyAsync(Func<Task<JsonElement?>> check)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            if (await check() is { } found) return found;
            Assert.True(DateTime.UtcNow < deadline, "Inventory didn't issue the parts within 20 seconds of completion.");
            await Task.Delay(1000);
        }
    }
}
