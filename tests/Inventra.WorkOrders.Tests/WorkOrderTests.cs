using System.Net;
using System.Net.Http.Json;
using Inventra.Contracts.Assets;
using Inventra.Contracts.Shared;
using Inventra.Contracts.WorkOrders;
using Inventra.WorkOrders.Api;
using Inventra.WorkOrders.Domain;
using Microsoft.Extensions.DependencyInjection;
using static Inventra.Testing.ServiceApi<Program>;
using static Inventra.WorkOrders.Tests.WorkOrdersApi;

namespace Inventra.WorkOrders.Tests;

public sealed class WorkOrderTests(WorkOrdersApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record World(Guid Client, Guid Site, Guid Asset, HttpClient Planner, HttpClient Tech, Testing.TestUser TechUser, HttpClient Requester, Testing.TestUser RequesterUser);

    private async Task<World> WorldAsync()
    {
        var client = Guid.NewGuid();
        var site = Guid.NewGuid();
        var asset = await api.AssetAsync(client, site);
        var tech = api.Member(client, "Tess Technician", [site], Technician);
        var requester = api.Member(client, "Rita Requester", [site], Requester);
        return new World(client, site, asset, api.Client(api.Member(client, "Pat Planner", [site], Planner)), api.Client(tech), tech, api.Client(requester), requester);
    }

    private static string? Reason(WorkOrderResponse w, string action) => w.Actions.Single(a => a.Action == action).CannotReason;

    [Fact]
    public async Task A_work_order_goes_through_its_whole_life_with_audit_events_and_completion()
    {
        var w = await WorldAsync();
        var raised = await RaiseAsync(w.Requester, w.Asset, checklist: [new { text = "Check the seal" }, new { text = "Read the run hours", unit = "h" }]);
        Assert.Equal((WorkOrderStatus.Requested, Priority.High, "Rita Requester", "PMP-0001"), (raised.Status, raised.Priority, raised.RequesterName, raised.Asset.Tag));
        Assert.Matches("^WO-[0-9]{6}$", raised.Number);
        Assert.Equal(w.Site, raised.SiteId);

        var approved = await MoveAsync(w.Planner, raised.Id, "approve");
        Assert.Equal(WorkOrderStatus.Approved, approved.Status);
        var assignees = await Read<List<PersonResponse>>(await w.Planner.GetAsync($"/workorders/assignees?assetId={w.Asset}", Ct));
        Assert.Contains(assignees, p => p.Name == "Tess Technician");
        Assert.DoesNotContain(assignees, p => p.Name == "Rita Requester");

        var assigned = await MoveAsync(w.Planner, raised.Id, "assign", new { assigneeId = UserId(w.TechUser) });
        Assert.Equal((WorkOrderStatus.Assigned, "Tess Technician"), (assigned.Status, assigned.Assignee!.Name));

        await MoveAsync(w.Tech, raised.Id, "start");
        var held = await MoveAsync(w.Tech, raised.Id, "hold", new { reason = "Waiting for a spare seal" });
        Assert.Equal((WorkOrderStatus.OnHold, "Waiting for a spare seal"), (held.Status, held.HoldReason));
        var resumed = await MoveAsync(w.Tech, raised.Id, "resume");
        Assert.Null(resumed.HoldReason);

        Assert.StartsWith("2 checklist item(s) aren't done yet", Reason(resumed, "complete"));
        Assert.Contains("aren't done yet", await Problem(await w.Tech.PostAsJsonAsync($"/workorders/{raised.Id}/complete", new { }, Ct), HttpStatusCode.Conflict));

        var hours = resumed.Checklist[1];
        var noReading = await FieldErrors(await w.Tech.PutAsJsonAsync($"/workorders/{raised.Id}/checklist/{hours.Id}", new { done = true }, Ct));
        Assert.Equal("\"Read the run hours\" needs a reading in h before it can be ticked.", noReading["reading"][0]);
        await Read<WorkOrderResponse>(await w.Tech.PutAsJsonAsync($"/workorders/{raised.Id}/checklist/{resumed.Checklist[0].Id}", new { done = true }, Ct));
        await Read<WorkOrderResponse>(await w.Tech.PutAsJsonAsync($"/workorders/{raised.Id}/checklist/{hours.Id}", new { done = true, reading = 1250 }, Ct));
        await Read<WorkOrderResponse>(await w.Tech.PostAsJsonAsync($"/workorders/{raised.Id}/labour", new { minutes = 45, note = "Seal swap" }, Ct));
        await Read<WorkOrderResponse>(await w.Tech.PostAsJsonAsync($"/workorders/{raised.Id}/notes", new { text = "Seal was cracked." }, Ct));

        var completed = await MoveAsync(w.Tech, raised.Id, "complete", new { note = "All good now." });
        Assert.Equal((WorkOrderStatus.Completed, "Tess Technician", 45), (completed.Status, completed.CompletedByName, completed.LabourMinutes));
        Assert.Equal(["Seal was cracked.", "All good now."], completed.Notes.Select(n => n.Text));
        var done = await api.Events.WaitForAsync<WorkOrderCompleted>(e => e.WorkOrderId == raised.Id);
        Assert.Equal((w.Asset, 45, "Read the run hours", 1250m, "h"), (done.AssetId, done.LabourMinutes, done.Readings.Single().Label, done.Readings.Single().Value, done.Readings.Single().Unit));
        var readings = await Read<List<ReadingResponse>>(await w.Planner.GetAsync($"/assets/{w.Asset}/readings", Ct));
        Assert.Equal((1250m, "h", raised.Number), (readings.Single().Value, readings.Single().Unit, readings.Single().Source));

        var reopened = await MoveAsync(w.Planner, raised.Id, "reopen", new { reason = "Still dripping" });
        Assert.Equal(WorkOrderStatus.InProgress, reopened.Status);
        Assert.Null(reopened.CompletedAt);
        await MoveAsync(w.Tech, raised.Id, "complete");
        var closed = await MoveAsync(w.Planner, raised.Id, "close");
        Assert.Equal(WorkOrderStatus.Closed, closed.Status);
        Assert.All(closed.Actions, a => Assert.NotNull(a.CannotReason));
        Assert.Contains("is closed, so it can't be changed", closed.CannotEditReason);

        var moves = api.Events.All<WorkOrderStatusChanged>().Where(e => e.WorkOrderId == raised.Id).Select(e => $"{e.From}>{e.To}").ToList();
        Assert.Equal([">requested", "requested>approved", "approved>assigned", "assigned>in_progress", "in_progress>on_hold", "on_hold>in_progress",
            "in_progress>completed", "completed>in_progress", "in_progress>completed", "completed>closed"], moves);
        var audit = api.Events.All<ClientActivityRecorded>().Where(e => e.ClientId == w.Client).Select(e => e.Action).ToList();
        foreach (var action in new[] { "workorder.requested", "workorder.approve", "workorder.assign", "workorder.start", "workorder.hold", "workorder.resume",
                     "workorder.checklist_ticked", "workorder.labour_added", "workorder.note_added", "workorder.complete", "workorder.reopen", "workorder.close" })
            Assert.Contains(action, audit);
    }

    [Fact]
    public async Task Moves_from_the_wrong_status_answer_409_with_the_reason()
    {
        var w = await WorldAsync();
        var wo = await RaiseAsync(w.Planner, w.Asset);
        async Task<string> Refused(string action, object? body = null) =>
            await Problem(await w.Planner.PostAsJsonAsync($"/workorders/{wo.Id}/{action}", body ?? new { reason = "Because" }, Ct), HttpStatusCode.Conflict);

        Assert.Equal($"{wo.Number} hasn't been approved yet. Approve it before assigning someone.", Reason(wo, "assign"));
        Assert.Equal($"{wo.Number} has no one assigned yet. Assign it first.", await Refused("start"));
        Assert.Equal($"{wo.Number} is requested. Only work in progress can be put on hold.", await Refused("hold"));
        Assert.Equal($"{wo.Number} is requested. Only work on hold can be resumed.", await Refused("resume"));
        Assert.Equal($"{wo.Number} is requested. Start the work before completing it.", await Refused("complete"));
        Assert.Equal($"{wo.Number} is requested. Only completed work can be closed.", await Refused("close"));
        Assert.Equal($"{wo.Number} is requested. Only completed work that isn't closed yet can be reopened.", await Refused("reopen"));

        await MoveAsync(w.Planner, wo.Id, "approve");
        Assert.Equal($"{wo.Number} is approved. Only a requested work order can be approved.", await Refused("approve"));
        await MoveAsync(w.Planner, wo.Id, "assign", new { assigneeId = UserId(w.TechUser) });
        await MoveAsync(w.Planner, wo.Id, "start");
        Assert.Equal($"{wo.Number} is in progress, so it can't be cancelled. Put it on hold, or complete it.", await Refused("cancel"));

        var other = await RaiseAsync(w.Planner, w.Asset);
        var cancelled = await MoveAsync(w.Planner, other.Id, "cancel", new { reason = "Raised twice" });
        Assert.Equal((WorkOrderStatus.Cancelled, "Raised twice"), (cancelled.Status, cancelled.CancelReason));
        Assert.Contains("is cancelled, so it can't be changed",
            await Problem(await w.Planner.PutAsJsonAsync($"/workorders/{other.Id}", new { title = "x" }, Ct), HttpStatusCode.Conflict));
        Assert.Equal("Say why it's cancelled (up to 500 characters).",
            (await FieldErrors(await w.Planner.PostAsJsonAsync($"/workorders/{(await RaiseAsync(w.Planner, w.Asset)).Id}/cancel", new { reason = "" }, Ct)))["reason"][0]);
    }

    [Fact]
    public async Task Who_may_do_what_follows_the_permissions_and_the_assignment()
    {
        var w = await WorldAsync();
        var wo = await RaiseAsync(w.Requester, w.Asset);
        Assert.Contains("Approve and cancel work", Reason(wo, "approve"));
        await Problem(await w.Tech.PostAsJsonAsync($"/workorders/{wo.Id}/approve", new { }, Ct), HttpStatusCode.NotFound); // not his: he can't see it
        var own = await RaiseAsync(w.Tech, w.Asset, "Found a loose guard");
        Assert.Contains("Approve and cancel work", await Problem(await w.Tech.PostAsJsonAsync($"/workorders/{own.Id}/approve", new { }, Ct), HttpStatusCode.Forbidden));

        // The requester may cancel their own request while it's still requested, and edit it.
        var mine = await RaiseAsync(w.Requester, w.Asset, "Light out in the plant room");
        Assert.Null(mine.CannotEditReason);
        await Read<WorkOrderResponse>(await w.Requester.PutAsJsonAsync($"/workorders/{mine.Id}", new { title = "Two lights out", priority = "low" }, Ct));
        Assert.Equal(WorkOrderStatus.Cancelled, (await MoveAsync(w.Requester, mine.Id, "cancel", new { reason = "Fixed itself" })).Status);

        await MoveAsync(w.Planner, wo.Id, "approve");
        Assert.Contains("only the person who requested", (await Problem(await w.Requester.PostAsJsonAsync($"/workorders/{wo.Id}/cancel", new { reason = "x" }, Ct), HttpStatusCode.Forbidden)).ToLowerInvariant());
        await MoveAsync(w.Planner, own.Id, "approve");
        Assert.Contains("Assign technicians", await Problem(await w.Tech.PostAsJsonAsync($"/workorders/{own.Id}/assign", new { assigneeId = UserId(w.TechUser) }, Ct), HttpStatusCode.Forbidden));

        // Only someone who may complete work at the site can be assigned.
        var notEligible = await FieldErrors(await w.Planner.PostAsJsonAsync($"/workorders/{wo.Id}/assign", new { assigneeId = UserId(w.RequesterUser) }, Ct));
        Assert.Contains("Complete and sign off", notEligible["assigneeId"][0]);
        var elsewhere = api.Member(w.Client, "Olly Otherplace", [Guid.NewGuid()], Technician);
        Assert.Contains("Complete and sign off", (await FieldErrors(await w.Planner.PostAsJsonAsync($"/workorders/{wo.Id}/assign", new { assigneeId = UserId(elsewhere) }, Ct)))["assigneeId"][0]);
        Assert.Equal("Choose who does the work.", (await FieldErrors(await w.Planner.PostAsJsonAsync($"/workorders/{wo.Id}/assign", new { }, Ct)))["assigneeId"][0]);

        await MoveAsync(w.Planner, wo.Id, "assign", new { assigneeId = UserId(w.TechUser) });
        var otherTech = api.Client(api.Member(w.Client, "Tom Other", [w.Site], Technician));
        await Problem(await otherTech.GetAsync($"/workorders/{wo.Id}", Ct), HttpStatusCode.NotFound); // not his job: he can't see it
        var started = await MoveAsync(w.Tech, wo.Id, "start");
        Assert.Null(Reason(started, "hold"));

        // A planner can step in and do the work.
        Assert.Equal(WorkOrderStatus.OnHold, (await MoveAsync(w.Planner, wo.Id, "hold", new { reason = "Parts" })).Status);
        var viewer = api.Client(api.Member(w.Client, "Vic Viewer", [], "workorders.read"));
        Assert.Contains("Raise work requests", await Problem(await viewer.PostAsJsonAsync("/workorders", new { assetId = w.Asset, title = "x" }, Ct), HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task Site_scope_comes_from_the_asset_and_follows_it_when_it_moves()
    {
        var w = await WorldAsync();
        var otherSite = Guid.NewGuid();
        var farAsset = await api.AssetAsync(w.Client, otherSite, tag: "PMP-0009");
        Assert.Equal("No asset has this id, or it's at a site your role doesn't cover.",
            await Problem(await w.Requester.PostAsJsonAsync("/workorders", new { assetId = farAsset, title = "Leak" }, Ct), HttpStatusCode.NotFound));

        var everywhere = api.Client(api.Member(w.Client, "Polly Everywhere", [], Planner));
        var far = await RaiseAsync(everywhere, farAsset);
        await Problem(await w.Planner.GetAsync($"/workorders/{far.Id}", Ct), HttpStatusCode.NotFound);
        var mine = await RaiseAsync(w.Planner, w.Asset);
        var page = await Read<WorkOrderPage>(await w.Planner.GetAsync("/workorders", Ct));
        Assert.Equal([mine.Id], page.Items.Select(i => i.Id));

        // The asset moves to the other site: its open work order moves with it.
        await api.AssetAsync(w.Client, otherSite, id: w.Asset, at: DateTimeOffset.UtcNow.AddSeconds(1));
        await Problem(await w.Planner.GetAsync($"/workorders/{mine.Id}", Ct), HttpStatusCode.NotFound);
        Assert.Equal(otherSite, (await Read<WorkOrderResponse>(await everywhere.GetAsync($"/workorders/{mine.Id}", Ct))).SiteId);

        var retired = await api.AssetAsync(w.Client, otherSite, tag: "PMP-0010", retired: true);
        Assert.Equal("PMP-0010 is retired, so no new work can be raised on it.",
            await Problem(await everywhere.PostAsJsonAsync("/workorders", new { assetId = retired, title = "Leak" }, Ct), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Raising_checks_the_fields_and_numbers_never_repeat()
    {
        var w = await WorldAsync();
        var errors = await FieldErrors(await w.Planner.PostAsJsonAsync("/workorders",
            new { assetId = w.Asset, title = "", priority = "asap", checklist = new[] { new { text = "", unit = (string?)null } } }, Ct));
        Assert.Equal("Title is required, e.g. Pump leaking at the seal.", errors["title"][0]);
        Assert.Equal("Choose low, normal, high or urgent.", errors["priority"][0]);
        Assert.Equal("Write the step in 1 to 300 characters.", errors["checklist[0].text"][0]);
        Assert.Equal("Choose the asset the work is on.", (await FieldErrors(await w.Planner.PostAsJsonAsync("/workorders", new { title = "x" }, Ct)))["assetId"][0]);

        var all = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => RaiseAsync(w.Planner, w.Asset)));
        Assert.Equal(8, all.Select(x => x.Number).Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 8).Select(i => $"WO-{i:D6}"), all.Select(x => x.Number).Order());
    }

    [Fact]
    public async Task Lists_filter_page_and_show_my_jobs()
    {
        var w = await WorldAsync();
        var yesterday = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd");
        var late = await RaiseAsync(w.Planner, w.Asset, "Overdue inspection", dueOn: yesterday);
        var pump = await RaiseAsync(w.Planner, w.Asset, "Pump noise");
        var other = await api.AssetAsync(w.Client, w.Site, tag: "PMP-0002");
        var onOther = await RaiseAsync(w.Requester, other, "Valve stuck");
        await MoveAsync(w.Planner, pump.Id, "approve");
        await MoveAsync(w.Planner, pump.Id, "assign", new { assigneeId = UserId(w.TechUser) });

        async Task<List<string>> Titles(HttpClient http, string query) =>
            (await Read<WorkOrderPage>(await http.GetAsync($"/workorders{query}", Ct))).Items.Select(i => i.Title).ToList();

        Assert.Equal(["Valve stuck", "Pump noise", "Overdue inspection"], await Titles(w.Planner, ""));
        Assert.Equal(["Pump noise"], await Titles(w.Planner, "?status=assigned"));
        Assert.Equal(["Overdue inspection"], await Titles(w.Planner, "?overdue=true"));
        var overdue = (await Read<WorkOrderPage>(await w.Planner.GetAsync("/workorders?overdue=true", Ct))).Items.Single();
        Assert.True(overdue.Overdue && overdue.Id == late.Id);
        Assert.Equal(["Valve stuck"], await Titles(w.Planner, $"?assetId={other}"));
        Assert.Equal(["Pump noise"], await Titles(w.Planner, $"?assigneeId={UserId(w.TechUser)}"));
        Assert.Equal(["Valve stuck"], await Titles(w.Planner, "?search=valve"));
        Assert.Equal([onOther.Number], (await Read<WorkOrderPage>(await w.Planner.GetAsync($"/workorders?search={onOther.Number}", Ct))).Items.Select(i => i.Number));
        Assert.Equal(["Pump noise"], await Titles(w.Tech, "?mine=true"));
        Assert.Equal(["Pump noise"], await Titles(w.Tech, ""));
        Assert.Equal(["Valve stuck"], await Titles(w.Requester, ""));
        Assert.Empty(await Titles(w.Planner, $"?siteId={Guid.NewGuid()}"));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Assert.Equal(["Overdue inspection"], await Titles(w.Planner, $"?dueAfter={today.AddDays(-1):yyyy-MM-dd}&dueBefore={today:yyyy-MM-dd}"));
        Assert.Empty(await Titles(w.Planner, $"?dueAfter={today:yyyy-MM-dd}&status=requested"));
        Assert.Equal(["Overdue inspection"], await Titles(w.Planner, $"?dueBefore={today.AddDays(7):yyyy-MM-dd}"));
        Assert.Contains("later than dueAfter", (await FieldErrors(await w.Planner.GetAsync($"/workorders?dueAfter={today:yyyy-MM-dd}&dueBefore={today:yyyy-MM-dd}", Ct)))["dueBefore"][0]);

        var page = await Read<WorkOrderPage>(await w.Planner.GetAsync("/workorders?page=2&pageSize=2", Ct));
        Assert.Equal((3, 2, 2, "Overdue inspection"), (page.Total, page.Page, page.PageSize, page.Items.Single().Title));
        Assert.Contains("in_progress", (await FieldErrors(await w.Planner.GetAsync("/workorders?status=done", Ct)))["status"][0]);
    }

    [Fact]
    public async Task Support_passes_read_freely_change_only_with_change_access_and_are_audited()
    {
        var w = await WorldAsync();
        var wo = await RaiseAsync(w.Planner, w.Asset);
        var read = api.Support(w.Client);
        Assert.Equal(wo.Number, (await Read<WorkOrderResponse>(await read.GetAsync($"/workorders/{wo.Id}", Ct))).Number);
        Assert.Contains("read-only", await Problem(await read.PostAsJsonAsync($"/workorders/{wo.Id}/approve", new { }, Ct), HttpStatusCode.Forbidden));

        var change = api.Support(w.Client, "change");
        Assert.Equal(WorkOrderStatus.Approved, (await MoveAsync(change, wo.Id, "approve")).Status);
        var audit = await api.Events.WaitForAsync<ClientActivityRecorded>(e => e.ClientId == w.Client && e.Action == "workorder.approve");
        Assert.Equal("support", audit.ActorKind);
        Assert.NotNull(audit.SupportPassId);
    }

    [Fact]
    public async Task A_client_from_before_work_orders_gets_its_assets_loaded_once()
    {
        var client = Guid.NewGuid();
        var planner = api.Client(api.Member(client, "Early Planner", [], Planner));
        var unknown = Guid.NewGuid();
        Assert.Equal("No asset has this id, or it's at a site your role doesn't cover.",
            await Problem(await planner.PostAsJsonAsync("/workorders", new { assetId = unknown, title = "Leak" }, Ct), HttpStatusCode.NotFound));
        await api.Events.WaitForAsync<AssetsRequested>(e => e.ClientId == client && e.Service == "workorders");
        await Problem(await planner.PostAsJsonAsync("/workorders", new { assetId = unknown, title = "Leak" }, Ct), HttpStatusCode.NotFound);
        Assert.Single(api.Events.All<AssetsRequested>(), e => e.ClientId == client);
    }

    [Fact]
    public async Task A_brand_new_asset_can_get_work_before_its_news_arrives()
    {
        var w = await WorldAsync();
        var fresh = Guid.NewGuid();
        api.Assets.Add(new AssetFacts(fresh, "PMP-0077", "Brand new pump", Guid.NewGuid(), w.Site, null, DateTimeOffset.UtcNow));
        var wo = await RaiseAsync(w.Requester, fresh);
        Assert.Equal(("PMP-0077", w.Site), (wo.Asset.Tag, wo.SiteId));

        // The news arrives late, with the same facts: nothing changes, nothing fails.
        await api.AssetAsync(w.Client, w.Site, tag: "PMP-0077", id: fresh, at: DateTimeOffset.UtcNow.AddSeconds(-5));
        Assert.Equal("PMP-0077", (await Read<WorkOrderResponse>(await w.Requester.GetAsync($"/workorders/{wo.Id}", Ct))).Asset.Tag);

        var elsewhere = Guid.NewGuid();
        api.Assets.Add(new AssetFacts(elsewhere, "PMP-0078", "Pump elsewhere", Guid.NewGuid(), Guid.NewGuid(), null, DateTimeOffset.UtcNow));
        await Problem(await w.Requester.PostAsJsonAsync("/workorders", new { assetId = elsewhere, title = "Leak" }, Ct), HttpStatusCode.NotFound);

        var unreachable = Guid.NewGuid();
        api.Assets.Unavailable(unreachable);
        Assert.Equal("This asset is still being loaded into work orders. Try again in a few seconds.",
            await Problem(await w.Requester.PostAsJsonAsync("/workorders", new { assetId = unreachable, title = "Leak" }, Ct), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Asset_news_delivered_in_parallel_or_out_of_order_keeps_the_newest()
    {
        var client = Guid.NewGuid();
        var site = Guid.NewGuid();
        var asset = Guid.NewGuid();
        var start = DateTimeOffset.UtcNow;
        var news = Enumerable.Range(0, 10)
            .Select(i => new AssetChanged(client, asset, "PMP-0100", $"Pump v{i}", Guid.NewGuid(), site, false, start.AddSeconds(i)))
            .Reverse().ToList();
        await Task.WhenAll(news.Concat(news).Select(api.DeliverAsync));
        Assert.DoesNotContain(api.Logs.Lines, l => l.Message.Contains("pk_assets"));

        var planner = api.Client(api.Member(client, "Pat Planner", [site], Planner));
        var wo = await RaiseAsync(planner, asset);
        Assert.Equal("Pump v9", (await Read<WorkOrderPage>(await planner.GetAsync("/workorders", Ct))).Items.Single(i => i.Id == wo.Id).Asset.Name);
    }

    [Fact]
    public async Task Asset_copies_ignore_older_news()
    {
        var w = await WorldAsync();
        await api.DeliverAsync(new AssetChanged(w.Client, w.Asset, "OLD-1", "Old name", Guid.NewGuid(), Guid.NewGuid(), true, DateTimeOffset.UtcNow.AddDays(-1)));
        var wo = await RaiseAsync(w.Planner, w.Asset);
        Assert.Equal(("PMP-0001", w.Site), (wo.Asset.Tag, wo.SiteId));
    }

    [Fact]
    public async Task Nobody_without_work_order_permissions_gets_in()
    {
        var w = await WorldAsync();
        var outsider = api.Client(api.Member(w.Client, "Ann Assets", [], "assets.read"));
        Assert.Contains("View work orders", await Problem(await outsider.GetAsync("/workorders", Ct), HttpStatusCode.Forbidden));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Client(null).GetAsync("/workorders", Ct)).StatusCode);
        var stranger = api.Client(api.Member(Guid.NewGuid(), "Other Co", [], Planner));
        var wo = await RaiseAsync(w.Planner, w.Asset);
        await Problem(await stranger.GetAsync($"/workorders/{wo.Id}", Ct), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Status_events_carry_the_people_and_reassignment_is_announced()
    {
        var w = await WorldAsync();
        var wo = await RaiseAsync(w.Requester, w.Asset);
        var raised = await api.Events.WaitForAsync<WorkOrderStatusChanged>(e => e.WorkOrderId == wo.Id && e.To == "requested");
        Assert.Equal((UserId(w.RequesterUser), UserId(w.RequesterUser), w.Site, wo.Title), (raised.RequesterId!.Value, raised.ActorUserId!.Value, raised.SiteId!.Value, raised.Title));

        await MoveAsync(w.Planner, wo.Id, "approve");
        await MoveAsync(w.Planner, wo.Id, "assign", new { assigneeId = UserId(w.TechUser) });
        var assigned = await api.Events.WaitForAsync<WorkOrderStatusChanged>(e => e.WorkOrderId == wo.Id && e.To == "assigned");
        Assert.True(assigned.AssigneeChanged);
        Assert.Equal((UserId(w.TechUser), "Tess Technician"), (assigned.AssigneeId!.Value, assigned.AssigneeName));

        var other = api.Member(w.Client, "Otto Other", [w.Site], Technician);
        await MoveAsync(w.Planner, wo.Id, "assign", new { assigneeId = UserId(other) });
        var reassigned = await api.Events.WaitForAsync<WorkOrderStatusChanged>(e => e.WorkOrderId == wo.Id && e.AssigneeId == UserId(other));
        Assert.Equal(("assigned", "assigned", true), (reassigned.From, reassigned.To, reassigned.AssigneeChanged));
    }

    [Fact]
    public async Task Overdue_work_is_announced_once_a_day_however_often_the_scan_runs()
    {
        var w = await WorldAsync();
        var late = await RaiseAsync(w.Planner, w.Asset, "Late", dueOn: DateTime.UtcNow.AddDays(-2).ToString("yyyy-MM-dd"));
        await RaiseAsync(w.Planner, w.Asset, "Not yet", dueOn: DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-dd"));
        var cancelled = await RaiseAsync(w.Planner, w.Asset, "Cancelled", dueOn: DateTime.UtcNow.AddDays(-2).ToString("yyyy-MM-dd"));
        await MoveAsync(w.Planner, cancelled.Id, "cancel", new { reason = "Not needed" });

        async Task<int> ScanAsync()
        {
            await using var scope = api.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<Pm.OverdueScanner>().RunAsync(w.Client, Ct);
        }

        var counts = await Task.WhenAll(ScanAsync(), ScanAsync(), ScanAsync());
        Assert.Equal(1, counts.Sum());
        Assert.Equal(0, await ScanAsync());
        var notice = await api.Events.WaitForAsync<WorkOrderOverdue>(e => e.WorkOrderId == late.Id);
        Assert.Equal((w.Site, (Guid?)null, DateOnly.FromDateTime(DateTime.UtcNow)), (notice.SiteId!.Value, notice.AssigneeId, notice.OnDate));
        Assert.Single(api.Events.All<WorkOrderOverdue>(), e => e.ClientId == w.Client);
    }
}
