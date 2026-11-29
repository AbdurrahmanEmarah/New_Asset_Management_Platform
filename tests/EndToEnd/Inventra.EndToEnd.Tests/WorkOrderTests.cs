using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Inventra.EndToEnd.Tests;

/// <summary>Milestone 04: work orders, their permissions and site scope, PM schedules and the dashboard.</summary>
public sealed class WorkOrderTests(PlatformStack stack) : AccessTest(stack)
{
    private sealed record Shop(string Company, IPage Owner, IPage Planner, IPage Tech, IPage TechB, string AssetId, string AssetTag, string SiteA, string SiteB);

    [Fact]
    public async Task Fault_to_closed_job_updates_the_asset_and_tells_the_people_involved()
    {
        var shop = await ShopAsync("WO");
        var title = $"Pump leaking {Guid.NewGuid().ToString("N")[..4]}";

        // The owner reports a fault from the asset.
        await shop.Owner.GotoAsync($"{Stack.ClientUrl}/assets/{shop.AssetId}");
        await shop.Owner.GetByRole(AriaRole.Button, new() { Name = "Report a fault" }).ClickAsync();
        var report = shop.Owner.GetByRole(AriaRole.Dialog, new() { Name = $"Report a fault on {shop.AssetTag}" });
        await report.GetByLabel("What is wrong").FillAsync(title);
        await report.GetByRole(AriaRole.Button, new() { Name = "Report fault" }).ClickAsync();
        await Expect(report).ToBeHiddenAsync();
        var wo = await OnlyWorkOrderAsync(shop.Owner, shop.AssetId);
        var id = wo.GetProperty("id").GetString()!;
        var number = wo.GetProperty("number").GetString()!;
        Assert.Matches("^WO-\\d{6}$", number);

        // The Planner adds a step with a reading, approves, and assigns: only people who can work at site A are offered.
        var planner = shop.Planner;
        await planner.GotoAsync($"{Stack.ClientUrl}/work-orders/{id}");
        await Expect(planner.GetByRole(AriaRole.Heading, new() { Name = title, Level = 1 })).ToBeVisibleAsync();
        await planner.GetByLabel("New step").FillAsync("Check discharge pressure");
        await planner.GetByLabel("Reading unit").FillAsync("bar");
        await planner.GetByRole(AriaRole.Button, new() { Name = "Add step" }).ClickAsync();
        await Expect(planner.GetByText("Check discharge pressure")).ToBeVisibleAsync();
        var moves = planner.GetByRole(AriaRole.Group, new() { Name = "Move this work order" });
        await moves.GetByRole(AriaRole.Button, new() { Name = "Approve" }).ClickAsync();
        await Expect(moves.GetByRole(AriaRole.Button, new() { Name = "Assign" })).ToBeEnabledAsync();
        await moves.GetByRole(AriaRole.Button, new() { Name = "Assign" }).ClickAsync();
        var assign = planner.GetByRole(AriaRole.Dialog, new() { Name = $"Assign {number}" });
        var picker = assign.GetByRole(AriaRole.Combobox, new() { Name = "Technician" });
        await Expect(picker.Locator("option", new() { HasText = "Tess Tech" })).ToHaveCountAsync(1);
        await Expect(picker.Locator("option", new() { HasText = "Bob Beyond" })).ToHaveCountAsync(0);
        await picker.SelectOptionAsync(new SelectOptionValue { Label = "Tess Tech" });
        await assign.GetByRole(AriaRole.Button, new() { Name = "Assign" }).ClickAsync();
        await Expect(assign).ToBeHiddenAsync();

        // The Technician is told, starts, can't tick the step without its reading, then completes.
        var tech = shop.Tech;
        await tech.GotoAsync($"{Stack.ClientUrl}/work-orders/{id}");
        await ExpectBellAsync(tech, $"Assigned to you: {number}: {title}");
        var techMoves = tech.GetByRole(AriaRole.Group, new() { Name = "Move this work order" });
        await techMoves.GetByRole(AriaRole.Button, new() { Name = "Start" }).ClickAsync();
        var step = tech.GetByRole(AriaRole.Checkbox, new() { NameRegex = new Regex("^Check discharge pressure") });
        await Expect(step).ToBeEnabledAsync();
        await step.ClickAsync(); // without its reading: refused, so it stays unticked
        await Expect(tech.GetByRole(AriaRole.Alert).Filter(new() { HasTextRegex = new Regex("reading", RegexOptions.IgnoreCase) })).ToBeVisibleAsync();
        await Expect(step).Not.ToBeCheckedAsync();
        await tech.GetByLabel("Reading for Check discharge pressure (bar)").FillAsync("2.5");
        await step.ClickAsync(); // ticked once the server accepts it
        await Expect(step).ToBeCheckedAsync();
        await Expect(tech.GetByText(new Regex("2\\.5 bar"))).ToBeVisibleAsync();
        await techMoves.GetByRole(AriaRole.Button, new() { Name = "Mark complete" }).ClickAsync();
        var complete = tech.GetByRole(AriaRole.Dialog, new() { Name = $"Complete {number}?" });
        await complete.GetByRole(AriaRole.Button, new() { Name = "Mark complete" }).ClickAsync();
        await Expect(tech.GetByText($"{number} is complete.")).ToBeVisibleAsync();

        // The Planner closes it.
        await planner.ReloadAsync();
        await moves.GetByRole(AriaRole.Button, new() { Name = "Close" }).ClickAsync();
        await Expect(planner.GetByText(new Regex($"{number}: closed\\.", RegexOptions.IgnoreCase))).ToBeVisibleAsync();

        // The asset learns it was serviced (WorkOrderCompleted, by event), and the requester heard about each move.
        var owner = shop.Owner;
        await ReloadUntilAsync(owner, $"{Stack.ClientUrl}/assets/{shop.AssetId}",
            owner.Locator("dt", new() { HasText = "Last serviced" }).Locator("xpath=following-sibling::dd[1]").Filter(new() { HasNotText = "Not yet" }));
        await owner.GetByRole(AriaRole.Tab, new() { Name = "Service history" }).ClickAsync();
        await Expect(owner.GetByRole(AriaRole.Region, new() { Name = "Service history" }).GetByText(number).First).ToBeVisibleAsync();
        await ExpectBellAsync(owner, $"{title} is ");
    }

    [Fact]
    public async Task A_technician_at_another_site_neither_sees_the_job_nor_is_offered_for_it()
    {
        var shop = await ShopAsync("Scope");
        var wo = await RaiseAsync(shop.Owner, shop.AssetId, "Bearing noise");
        var id = wo.GetProperty("id").GetString()!;

        Assert.Equal(404, (await ApiAsync(shop.TechB, "GET", $"/api/workorders/workorders/{id}")).Status);
        Assert.Equal(0, (await ApiAsync(shop.TechB, "GET", "/api/workorders/workorders")).Body.GetProperty("total").GetInt32());

        var people = await ApiAsync(shop.Planner, "GET", $"/api/workorders/workorders/assignees?assetId={shop.AssetId}");
        Assert.Equal(200, people.Status);
        var names = people.Body.EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToList();
        Assert.Contains("Tess Tech", names);
        Assert.DoesNotContain("Bob Beyond", names);

        // Even by id, the Planner can't hand it to someone who can't work at site A.
        await ApiAsync(shop.Planner, "POST", $"/api/workorders/workorders/{id}/approve");
        var techBId = (await ApiAsync(shop.TechB, "GET", "/me")).Body.GetProperty("userId").GetString();
        var refused = await ApiAsync(shop.Planner, "POST", $"/api/workorders/workorders/{id}/assign", new { assigneeId = techBId });
        Assert.True(refused.Status is 400 or 409, $"Assigning someone from site B answered {refused.Status}: {refused.Body}");
        Assert.False(string.IsNullOrWhiteSpace(refused.Detail + refused.Body.ToString()));
    }

    [Fact]
    public async Task Each_move_is_refused_without_its_permission_and_the_button_says_why()
    {
        var shop = await ShopAsync("Perm");
        // The Technician raises a job (Technicians may request), so they can see it but not run it.
        var wo = await RaiseAsync(shop.Tech, shop.AssetId, "Guard loose");
        var id = wo.GetProperty("id").GetString()!;

        foreach (var move in new[] { "approve", "close" })
        {
            var refused = await ApiAsync(shop.Tech, "POST", $"/api/workorders/workorders/{id}/{move}");
            Assert.True(refused.Status == 403, $"{move} by a Technician answered {refused.Status}: {refused.Body}");
            Assert.False(string.IsNullOrWhiteSpace(refused.Detail), $"{move} gave no sentence: {refused.Body}");
        }
        var assign = await ApiAsync(shop.Tech, "POST", $"/api/workorders/workorders/{id}/assign", new { assigneeId = Guid.NewGuid() });
        Assert.True(assign.Status == 403, $"assign by a Technician answered {assign.Status}: {assign.Body}");

        await shop.Tech.GotoAsync($"{Stack.ClientUrl}/work-orders/{id}");
        var moves = shop.Tech.GetByRole(AriaRole.Group, new() { Name = "Move this work order" });
        var approve = moves.GetByRole(AriaRole.Button, new() { Name = "Approve" });
        await Expect(approve).ToHaveAttributeAsync("aria-disabled", "true");
        var reason = await approve.GetAttributeAsync("title");
        Assert.False(string.IsNullOrWhiteSpace(reason));
        var serverReason = (await ApiAsync(shop.Tech, "GET", $"/api/workorders/workorders/{id}")).Body.GetProperty("actions").EnumerateArray()
            .First(a => a.GetProperty("action").GetString() == "approve").GetProperty("cannotReason").GetString();
        Assert.Equal(serverReason, reason);
    }

    [Fact]
    public async Task A_due_PM_schedule_raises_exactly_one_planned_job_and_cant_be_deleted_while_it_is_open()
    {
        var shop = await ShopAsync("PM", technicians: false);
        var soon = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var schedule = await ApiAsync(shop.Owner, "POST", "/api/workorders/pm-schedules", new
        {
            title = "Monthly pump service", description = "Grease and check seals.", assetId = shop.AssetId, assetTypeId = (string?)null, siteId = (string?)null,
            every = 1, unit = "months", meterUnit = (string?)null, leadDays = 7, priority = "normal", autoApprove = false,
            checklist = new[] { new { text = "Grease bearings", unit = (string?)null } }, firstDueOn = soon, active = true,
        });
        Assert.True(schedule.Status == 201, $"Creating the schedule answered {schedule.Status}: {schedule.Body}");
        var scheduleId = schedule.Body.GetProperty("id").GetString();

        for (var run = 0; run < 2; run++)
        {
            var ran = await ApiAsync(shop.Owner, "POST", "/api/workorders/pm-schedules/run");
            Assert.True(ran.Status is 200 or 204, $"Run {run + 1} answered {ran.Status}: {ran.Body}");
        }
        var wo = await OnlyWorkOrderAsync(shop.Owner, shop.AssetId);
        Assert.Equal(scheduleId, wo.GetProperty("scheduleId").GetString());

        await shop.Owner.GotoAsync($"{Stack.ClientUrl}/work-orders");
        await Expect(shop.Owner.GetByRole(AriaRole.Region, new() { Name = "Work orders" }).GetByRole(AriaRole.Row)
            .Filter(new() { HasText = "Monthly pump service" })).ToContainTextAsync("planned");

        var delete = await ApiAsync(shop.Owner, "DELETE", $"/api/workorders/pm-schedules/{scheduleId}");
        Assert.True(delete.Status == 409, $"Deleting a schedule with an open job answered {delete.Status}: {delete.Body}");
        Assert.False(string.IsNullOrWhiteSpace(delete.Detail));
    }

    [Fact]
    public async Task The_dashboard_counts_open_overdue_and_due_this_week()
    {
        var shop = await ShopAsync("Dash", technicians: false);
        var today = DateOnly.FromDateTime(DateTime.Now);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var dueDates = new DateOnly?[] { today.AddDays(-3), today, null };
        foreach (var due in dueDates) await RaiseAsync(shop.Owner, shop.AssetId, $"Job due {due?.ToString("o") ?? "whenever"}", due);

        var expectedOpen = dueDates.Length;
        var expectedOverdue = dueDates.Count(d => d < today);
        var expectedWeek = dueDates.Count(d => d >= monday && d < monday.AddDays(7));

        await shop.Owner.GotoAsync($"{Stack.ClientUrl}/");
        await Expect(shop.Owner.GetByRole(AriaRole.Heading, new() { Name = "Dashboard", Level = 1 })).ToBeVisibleAsync();
        await Expect(shop.Owner.GetByRole(AriaRole.Link, new() { Name = $"Open work orders: {expectedOpen}" })).ToBeVisibleAsync();
        await Expect(shop.Owner.GetByRole(AriaRole.Link, new() { Name = $"Overdue: {expectedOverdue}" })).ToBeVisibleAsync();
        await Expect(shop.Owner.GetByRole(AriaRole.Link, new() { Name = $"Due this week: {expectedWeek}" })).ToBeVisibleAsync();
    }

    /// <summary>A client with sites A and B, a pump at site A, a Planner and a Technician at A, and a Technician at B.</summary>
    private async Task<Shop> ShopAsync(string prefix, bool technicians = true)
    {
        var (company, owner) = await JoinedClientAsync(prefix);
        var id = Guid.NewGuid().ToString("N")[..6];
        var siteA = await IdOfAsync(owner, "POST", "/sites", new { name = $"Site A {id}", code = "STA", isActive = true });
        var siteB = await IdOfAsync(owner, "POST", "/sites", new { name = $"Site B {id}", code = "STB", isActive = true });
        var typeId = await IdOfAsync(owner, "POST", "/api/catalog/types/from-template", new { templateKey = "pump", name = "Pump", tagPrefix = "PMP" });
        var asset = await UntilLoadedAsync(owner, "POST", "/api/assets/assets",
            new { typeId, name = "Pump P-1", statusKey = (string?)null, siteId = siteA, location = (string?)null, parentId = (string?)null, values = new { } });
        Assert.True(asset.Status == 201, $"Creating the asset answered {asset.Status}: {asset.Body}");

        IPage planner = owner, tech = owner, techB = owner;
        if (technicians)
        {
            planner = await MemberAsync(owner, company, "Pia Planner", "Maintenance Planner", $"Site A {id}");
            tech = await MemberAsync(owner, company, "Tess Tech", "Technician", $"Site A {id}");
            techB = await MemberAsync(owner, company, "Bob Beyond", "Technician", $"Site B {id}");
        }
        return new Shop(company, owner, planner, tech, techB, asset.Body.GetProperty("id").GetString()!, asset.Body.GetProperty("tag").GetString()!, siteA, siteB);
    }

    private async Task<IPage> MemberAsync(IPage owner, string company, string name, string role, string site)
    {
        var email = $"{name.Split(' ')[0].ToLowerInvariant()}-{Guid.NewGuid().ToString("N")[..6]}@example.com";
        var link = await InviteAsync(owner, name, email, role, site);
        var page = await NewPageAsync();
        var parts = name.Split(' ');
        await JoinAsync(page, link, email, parts[0], parts[1], company);
        return page;
    }

    private async Task<string> IdOfAsync(IPage page, string method, string path, object body)
    {
        var result = await ApiAsync(page, method, path, body);
        Assert.True(result.Status == 201, $"{method} {path} answered {result.Status}: {result.Body}");
        return result.Body.GetProperty("id").GetString()!;
    }

    /// <summary>
    /// Services learn new sites, types and assets by events, and answer 409 "… try again in a few seconds"
    /// until they have. Try again like a person would, for at most 20 seconds.
    /// </summary>
    private async Task<ApiResult> UntilLoadedAsync(IPage page, string method, string path, object? body = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var result = await ApiAsync(page, method, path, body);
            // BUG E (reported): until Work Orders has its copy of a new asset it answers 404 "No asset has this
            // id…" instead of 409 "try again in a few seconds"; wait for that too, for the same 20 seconds.
            var notYet = (result.Status == 409 && result.Detail.Contains("try again", StringComparison.OrdinalIgnoreCase))
                || (result.Status == 404 && path.StartsWith("/api/workorders/", StringComparison.Ordinal) && result.Detail.StartsWith("No asset has this id", StringComparison.Ordinal));
            if (!notYet || DateTime.UtcNow > deadline) return result;
            await page.WaitForTimeoutAsync(1000);
        }
    }

    private async Task<JsonElement> RaiseAsync(IPage page, string assetId, string title, DateOnly? due = null)
    {
        var raised = await UntilLoadedAsync(page, "POST", "/api/workorders/workorders", new
        {
            assetId, title, description = (string?)null, priority = "normal",
            dueOn = due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), checklist = Array.Empty<object>(),
        });
        Assert.True(raised.Status == 201, $"Raising \"{title}\" answered {raised.Status}: {raised.Body}");
        return raised.Body;
    }

    private async Task<JsonElement> OnlyWorkOrderAsync(IPage page, string assetId)
    {
        var list = await ApiAsync(page, "GET", $"/api/workorders/workorders?assetId={assetId}");
        Assert.True(list.Status == 200, $"Listing answered {list.Status}: {list.Body}");
        return Assert.Single(list.Body.GetProperty("items").EnumerateArray());
    }

    /// <summary>Opens the bell (after a reload, as it refreshes on load) and expects a notification starting with <paramref name="text"/>.</summary>
    private static async Task ExpectBellAsync(IPage page, string text)
    {
        var item = page.GetByRole(AriaRole.Group, new() { Name = "Notifications" }).GetByText(text, new() { Exact = false }).First;
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            await page.ReloadAsync();
            var bell = page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Notifications") });
            await bell.ClickAsync();
            await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Notifications" })).ToBeVisibleAsync();
            if (await item.IsVisibleAsync() || DateTime.UtcNow > deadline) break;
            await page.WaitForTimeoutAsync(1000);
        }
        await Expect(item).ToBeVisibleAsync(new() { Timeout = 1 });
    }

    private static async Task ReloadUntilAsync(IPage page, string url, ILocator target)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            await page.GotoAsync(url);
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            if (await target.CountAsync() > 0 || DateTime.UtcNow > deadline) break;
            await page.WaitForTimeoutAsync(1000);
        }
        await Expect(target).ToBeVisibleAsync(new() { Timeout = 1 });
    }
}
