using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Inventra.EndToEnd.Tests;

/// <summary>Milestone 06: global search, the audit explorer and its export, reports and their files.</summary>
public sealed class SearchReportsTests(PlatformStack stack) : AccessTest(stack)
{
    private sealed record Plant(string Company, IPage Owner, string Token, string SiteA, string SiteB, string TypeId,
        string AssetId, string AssetTag, string WorkOrderId, string WorkOrderNumber, string PartId, string PartNumber, string StoreId);

    private static string Today => DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Search_finds_assets_work_orders_and_parts_and_respects_scope()
    {
        var p = await PlantAsync("Find");
        var techB = await MemberAsync(p.Owner, p.Company, "Bob Beyond", "Technician", SiteName(p, "B"));
        var requester = await MemberAsync(p.Owner, p.Company, "Rae Requester", "Requester", SiteName(p, "A"));

        // "/" focuses the top-bar search; the token is in the asset's field value, the job's title and the part's name.
        var owner = p.Owner;
        await owner.GotoAsync($"{Stack.ClientUrl}/dashboard");
        await Expect(owner.GetByRole(AriaRole.Heading, new() { Name = "Dashboard", Level = 1 })).ToBeVisibleAsync();
        await owner.Keyboard.PressAsync("/");
        var box = owner.GetByRole(AriaRole.Combobox, new() { Name = "Search assets, work orders and parts" });
        await Expect(box).ToBeFocusedAsync();
        var results = owner.GetByRole(AriaRole.Listbox, new() { Name = "Search results" });
        await SearchUntilAsync(owner, box, p.Token.ToLowerInvariant(), results.GetByRole(AriaRole.Option), expected: 3);
        foreach (var group in new[] { p.AssetTag, p.WorkOrderNumber, p.PartNumber })
        {
            await Expect(results.GetByRole(AriaRole.Option).Filter(new() { HasText = group })).ToHaveCountAsync(1);
        }

        // Enter opens the selected result.
        await box.FillAsync(p.PartNumber);
        // Wait for this query's own answer (the previous results also held the part) before pressing Enter.
        await Expect(owner.GetByText("Searching…")).ToHaveCountAsync(0);
        await Expect(results.GetByRole(AriaRole.Option)).ToHaveCountAsync(1);
        await Expect(results.GetByRole(AriaRole.Option)).ToContainTextAsync(p.PartNumber);
        await box.PressAsync("Enter");
        await owner.WaitForURLAsync(new Regex($"/inventory/parts/{p.PartId}$"));

        // Scope: a Technician at site B finds nothing from site A; a Requester (no inventory.read) gets no parts.
        var fromB = await SearchApiAsync(techB, p.Token);
        Assert.DoesNotContain(fromB, r => r.GetProperty("type").GetString() is "asset" or "work_order");
        Assert.DoesNotContain(fromB, r => r.GetProperty("id").GetString() == p.AssetId || r.GetProperty("id").GetString() == p.WorkOrderId);
        var fromRequester = await SearchApiAsync(requester, p.Token);
        Assert.DoesNotContain(fromRequester, r => r.GetProperty("type").GetString() == "part");
    }

    [Fact]
    public async Task The_audit_log_filters_by_action_and_date_and_exports_the_same_rows()
    {
        var p = await PlantAsync("Audit");
        var owner = p.Owner;
        await owner.GotoAsync($"{Stack.ClientUrl}/settings/audit");
        await Expect(owner.GetByRole(AriaRole.Heading, new() { Name = "Audit log", Level = 1 })).ToBeVisibleAsync();
        var entries = owner.GetByRole(AriaRole.Region, new() { Name = "Audit entries" });

        // ClientActivityRecorded reaches Access by event: reload until the asset's creation is there.
        await ReloadUntilAsync(owner, $"{Stack.ClientUrl}/settings/audit", entries.GetByText(p.AssetTag).First);

        await owner.Locator("label.inline-field", new() { HasTextRegex = new Regex("^Action") }).Locator("select").SelectOptionAsync("asset.");
        await owner.Locator("label.inline-field", new() { HasTextRegex = new Regex("^From") }).Locator("input").FillAsync(Today);
        await owner.Locator("label.inline-field", new() { HasTextRegex = new Regex("^To") }).Locator("input").FillAsync(Today);
        var rows = entries.GetByRole(AriaRole.Row);
        await Expect(rows.Filter(new() { HasText = p.AssetTag }).First).ToBeVisibleAsync();
        await Expect(rows.Filter(new() { HasText = p.PartNumber })).ToHaveCountAsync(0);

        // The same filters as CSV: the header, then one line per entry the API lists.
        var api = await ApiAsync(owner, "GET", $"/audit?action=asset.&from={Today}&to={Today}&take=200");
        var expected = Items(api.Body).Count();
        Assert.True(expected >= 1, $"The API lists no asset entries: {api.Body}");
        var download = await owner.RunAndWaitForDownloadAsync(() => owner.GetByRole(AriaRole.Button, new() { Name = "Export CSV" }).ClickAsync());
        var csv = await ReadTextAsync(download);
        var lines = csv.TrimEnd('\r', '\n').Split('\n');
        Assert.Matches("(?i)^﻿?\"?(when|at|time)", lines[0]);
        Assert.Equal(expected, lines.Length - 1);
        Assert.Contains(p.AssetTag, csv, StringComparison.Ordinal);
        Assert.DoesNotContain(p.PartNumber, csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reports_cover_history_pm_compliance_mttr_stock_value_and_parts_usage()
    {
        var p = await PlantAsync("Rep");
        var owner = p.Owner;
        var ownerId = (await ApiAsync(owner, "GET", "/me")).Body.GetProperty("userId").GetString();

        // The job: one part planned, then done and completed by the Owner (unplanned work, so it counts for MTTR).
        await PostOkAsync(owner, "/api/inventory/movements/receive", new { storeId = p.StoreId, partId = p.PartId, quantity = 4, unitCost = (decimal?)null, note = (string?)null });
        await PostOkAsync(owner, $"/api/workorders/workorders/{p.WorkOrderId}/approve");
        await PostOkAsync(owner, $"/api/workorders/workorders/{p.WorkOrderId}/assign", new { assigneeId = ownerId });
        await PostOkAsync(owner, $"/api/inventory/work-orders/{p.WorkOrderId}/parts", new { partId = p.PartId, storeId = p.StoreId, quantity = 1 });
        await PostOkAsync(owner, $"/api/workorders/workorders/{p.WorkOrderId}/start");
        await PostOkAsync(owner, $"/api/workorders/workorders/{p.WorkOrderId}/complete", new { note = "Done." });

        // A PM schedule due today, raised and completed today: on time.
        var schedule = await ApiAsync(owner, "POST", "/api/workorders/pm-schedules", new
        {
            title = "Weekly check", description = (string?)null, assetId = p.AssetId, assetTypeId = (string?)null, siteId = (string?)null,
            every = 1, unit = "weeks", meterUnit = (string?)null, leadDays = 7, priority = "normal", autoApprove = true,
            checklist = Array.Empty<object>(), firstDueOn = Today, active = true,
        });
        Assert.True(schedule.Status == 201, $"The schedule answered {schedule.Status}: {schedule.Body}");
        await PostOkAsync(owner, "/api/workorders/pm-schedules/run");
        var planned = Items((await ApiAsync(owner, "GET", $"/api/workorders/workorders?assetId={p.AssetId}&status=approved")).Body).Single();
        var plannedId = planned.GetProperty("id").GetString();
        await PostOkAsync(owner, $"/api/workorders/workorders/{plannedId}/assign", new { assigneeId = ownerId });
        await PostOkAsync(owner, $"/api/workorders/workorders/{plannedId}/start");
        await PostOkAsync(owner, $"/api/workorders/workorders/{plannedId}/complete", new { note = "Checked." });

        // History lists the job, in the page and in both files.
        await owner.GotoAsync($"{Stack.ClientUrl}/reports");
        await Expect(owner.GetByRole(AriaRole.Heading, new() { Name = "Reports", Level = 1 })).ToBeVisibleAsync();
        await owner.GetByRole(AriaRole.Tab, new() { Name = "Work orders" }).ClickAsync();
        var history = owner.GetByRole(AriaRole.Region, new() { Name = "Work order history" });
        await Expect(history.GetByText(p.WorkOrderNumber).First).ToBeVisibleAsync();
        var csv = await ReadTextAsync(await owner.RunAndWaitForDownloadAsync(() =>
            owner.GetByRole(AriaRole.Button, new() { Name = "Download work order history as CSV" }).ClickAsync()));
        Assert.Contains(p.WorkOrderNumber, csv, StringComparison.Ordinal);
        var xlsx = await File.ReadAllBytesAsync(await (await owner.RunAndWaitForDownloadAsync(() =>
            owner.GetByRole(AriaRole.Button, new() { Name = "Download work order history as XLSX" }).ClickAsync())).PathAsync(), TestContext.Current.CancellationToken);
        Assert.Equal("PK"u8.ToArray(), xlsx[..2]);

        // PM compliance: one due this month at site A, done on time.
        var from = DateTime.UtcNow.AddMonths(-1).ToString("yyyy-MM-01", CultureInfo.InvariantCulture);
        var to = DateTime.UtcNow.AddDays(10).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var pm = Items((await GetOkAsync(owner, $"/api/workorders/reports/pm-compliance?from={from}&to={to}"))).ToList();
        var siteRow = Assert.Single(pm, r => r.GetProperty("siteId").GetString() == p.SiteA && r.GetProperty("due").GetInt32() > 0);
        Assert.Equal((1, 1), (siteRow.GetProperty("due").GetInt32(), siteRow.GetProperty("onTime").GetInt32()));
        Assert.Equal(100m, siteRow.GetProperty("compliancePercent").GetDecimal());

        // MTTR lists the pump type; stock value is on hand × cost; parts usage groups by work order.
        var mttr = Items(await GetOkAsync(owner, $"/api/workorders/reports/mttr?from={from}&to={to}"));
        Assert.Contains(mttr, r => r.GetProperty("assetTypeId").GetString() == p.TypeId && r.GetProperty("repairs").GetInt32() >= 1);

        var stockValue = await EventuallyAsync(async () =>
        {
            var row = Items(await GetOkAsync(owner, "/api/inventory/reports/stock-valuation")).SingleOrDefault(r => r.GetProperty("storeId").GetString() == p.StoreId);
            return row.ValueKind != JsonValueKind.Undefined && row.GetProperty("value").GetDecimal() == 3 * 12.5m ? row : (JsonElement?)null;
        }, "Stock valuation never showed 3 × 12.50 after the part was issued.");
        Assert.Equal(1, stockValue.GetProperty("parts").GetInt32());

        var usage = Items(await GetOkAsync(owner, $"/api/inventory/reports/parts-usage?groupBy=work_order&from={from}&to={to}")).ToList();
        var line = Assert.Single(usage, r => r.GetProperty("label").GetString()!.Contains(p.WorkOrderNumber, StringComparison.Ordinal));
        Assert.Equal(1m, line.GetProperty("quantity").GetDecimal());
    }

    [Fact]
    public async Task Reports_and_the_audit_log_refuse_people_without_their_permissions()
    {
        var p = await PlantAsync("RepPerm");
        var tech = await MemberAsync(p.Owner, p.Company, "Tess Tech", "Technician", SiteName(p, "A"));

        var report = await ApiAsync(tech, "GET", "/api/workorders/reports/work-orders");
        Assert.True(report.Status == 403, $"A Technician's report answered {report.Status}: {report.Body}");
        Assert.False(string.IsNullOrWhiteSpace(report.Detail));
        var audit = await ApiAsync(tech, "GET", "/audit");
        Assert.True(audit.Status == 403, $"A Technician's audit log answered {audit.Status}: {audit.Body}");
    }

    // BUG G (reported): the Reports link (Shell MAIN_NAV) and the Settings "Audit log" link aren't gated by
    // reports.view / audit.view, so a Technician sees both and lands on a page that only says "403".
    [Fact(Skip = "Waiting for Reports and Audit log links to follow reports.view / audit.view (Web, milestone 06)")]
    public async Task People_without_the_permissions_see_no_Reports_or_Audit_log_links()
    {
        var p = await PlantAsync("RepNav");
        var tech = await MemberAsync(p.Owner, p.Company, "Tess Tech", "Technician", SiteName(p, "A"));

        // Wait for the menus to render first, so "no such link" can't pass on an empty page.
        await tech.GotoAsync($"{Stack.ClientUrl}/dashboard");
        var main = tech.GetByRole(AriaRole.Navigation, new() { Name = "Main" });
        await Expect(main.GetByRole(AriaRole.Link, new() { Name = "Dashboard" })).ToBeVisibleAsync();
        await Expect(main.GetByRole(AriaRole.Link, new() { Name = "Reports" })).ToHaveCountAsync(0);

        await GoToSettingsAsync(tech, "users", "Users");
        await Expect(tech.GetByRole(AriaRole.Link, new() { Name = "Roles & permissions" })).ToBeVisibleAsync();
        await Expect(tech.GetByRole(AriaRole.Link, new() { Name = "Audit log" })).ToHaveCountAsync(0);
    }

    /// <summary>
    /// A client with sites A and B; at A a pump whose Manufacturer is the token, a job titled with it,
    /// and a part named with it in "Main store".
    /// </summary>
    private async Task<Plant> PlantAsync(string prefix)
    {
        var (company, owner) = await JoinedClientAsync(prefix);
        var id = Guid.NewGuid().ToString("N")[..6];
        var token = $"Zephyr{id}";
        var siteA = await IdOfAsync(owner, "POST", "/sites", new { name = $"Site A {id}", code = "STA", isActive = true });
        var siteB = await IdOfAsync(owner, "POST", "/sites", new { name = $"Site B {id}", code = "STB", isActive = true });
        var typeId = await IdOfAsync(owner, "POST", "/api/catalog/types/from-template", new { templateKey = "pump", name = "Pump", tagPrefix = "PMP" });
        var asset = await UntilLoadedAsync(owner, "POST", "/api/assets/assets", new
        {
            typeId, name = "Pump P-1", statusKey = (string?)null, siteId = siteA, location = (string?)null, parentId = (string?)null,
            values = new Dictionary<string, object> { ["manufacturer"] = token },
        });
        Assert.True(asset.Status == 201, $"Creating the asset answered {asset.Status}: {asset.Body}");
        var assetId = asset.Body.GetProperty("id").GetString()!;
        var wo = await RaiseAsync(owner, assetId, $"Impeller worn {token}");
        var store = await UntilLoadedAsync(owner, "POST", "/api/inventory/stores", new { siteId = siteA, name = "Main store", active = true });
        Assert.True(store.Status == 201, $"Creating the store answered {store.Status}: {store.Body}");
        var partNumber = $"IMP-{id}".ToUpperInvariant();
        var partId = await IdOfAsync(owner, "POST", "/api/inventory/parts",
            new { number = partNumber, name = $"Impeller {token}", description = (string?)null, unit = "each", category = "Pumps", compatibleTypeIds = Array.Empty<string>(), unitCost = 12.5m });
        return new Plant(company, owner, token, siteA, siteB, typeId, assetId, asset.Body.GetProperty("tag").GetString()!,
            wo.GetProperty("id").GetString()!, wo.GetProperty("number").GetString()!, partId, partNumber, store.Body.GetProperty("id").GetString()!);
    }

    private static string SiteName(Plant p, string letter) => $"Site {letter} {p.Token["Zephyr".Length..]}";

    /// <summary>
    /// The first search of a company starts the index build (about 30 s): type the query again every
    /// few seconds, like a person would, until the results arrive or 45 seconds pass.
    /// </summary>
    private static async Task SearchUntilAsync(IPage page, ILocator box, string query, ILocator options, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (true)
        {
            await box.FillAsync("");
            await box.FillAsync(query);
            await Expect(page.GetByText("Searching…")).ToHaveCountAsync(0);
            if (await options.CountAsync() >= expected || DateTime.UtcNow > deadline) break;
            await page.WaitForTimeoutAsync(3000);
        }
        await Expect(options).ToHaveCountAsync(expected, new() { Timeout = 1 });
    }

    private async Task<List<JsonElement>> SearchApiAsync(IPage page, string q)
    {
        // Same wait as above: until the index is built for this company.
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (true)
        {
            var result = await ApiAsync(page, "GET", $"/api/search/search?q={Uri.EscapeDataString(q)}&limit=50");
            Assert.True(result.Status == 200, $"Search answered {result.Status}: {result.Body}");
            if (!result.Body.GetProperty("indexing").GetBoolean() || DateTime.UtcNow > deadline) return Items(result.Body).ToList();
            await page.WaitForTimeoutAsync(3000);
        }
    }

    private async Task<JsonElement> PostOkAsync(IPage page, string path, object? body = null)
    {
        var result = await ApiAsync(page, "POST", path, body);
        Assert.True(result.Status is 200 or 201 or 204, $"POST {path} answered {result.Status}: {result.Body}");
        return result.Body;
    }

    private async Task<JsonElement> GetOkAsync(IPage page, string path)
    {
        var result = await ApiAsync(page, "GET", path);
        Assert.True(result.Status == 200, $"GET {path} answered {result.Status}: {result.Body}");
        return result.Body;
    }

    private static IEnumerable<JsonElement> Items(JsonElement body) =>
        body.ValueKind == JsonValueKind.Array ? body.EnumerateArray() : body.GetProperty("items").EnumerateArray();

    private static async Task<string> ReadTextAsync(IDownload download) =>
        Encoding.UTF8.GetString(await File.ReadAllBytesAsync(await download.PathAsync(), TestContext.Current.CancellationToken));

    private static async Task<JsonElement> EventuallyAsync(Func<Task<JsonElement?>> check, string failure)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            if (await check() is { } found) return found;
            Assert.True(DateTime.UtcNow < deadline, failure);
            await Task.Delay(1000);
        }
    }
}
