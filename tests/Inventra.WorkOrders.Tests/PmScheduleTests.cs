using System.Net;
using System.Net.Http.Json;
using Inventra.Contracts.Shared;
using Inventra.WorkOrders.Api;
using Inventra.WorkOrders.Domain;
using Inventra.WorkOrders.Pm;
using Microsoft.Extensions.DependencyInjection;
using static Inventra.Testing.ServiceApi<Program>;
using static Inventra.WorkOrders.Tests.WorkOrdersApi;

namespace Inventra.WorkOrders.Tests;

public sealed class PmScheduleTests(WorkOrdersApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Day(int offset) => DateTime.UtcNow.AddDays(offset).ToString("yyyy-MM-dd");

    private async Task<(Guid Client, Guid Site, Guid Asset, HttpClient Planner)> WorldAsync()
    {
        var client = Guid.NewGuid();
        var site = Guid.NewGuid();
        var asset = await api.AssetAsync(client, site);
        return (client, site, asset, api.Client(api.Member(client, "Pat Planner", [site], Planner)));
    }

    private static async Task<ScheduleResponse> CreateAsync(HttpClient http, object body) =>
        await Read<ScheduleResponse>(await http.PostAsJsonAsync("/pm-schedules", body, Ct));

    private static async Task<PmRunResponse> RunAsync(HttpClient http) =>
        await Read<PmRunResponse>(await http.PostAsJsonAsync("/pm-schedules/run", new { }, Ct));

    [Fact]
    public async Task A_calendar_schedule_raises_one_work_order_when_due_and_never_a_second_while_it_is_open()
    {
        var (client, _, asset, planner) = await WorldAsync();
        var s = await CreateAsync(planner, new
        {
            title = "Quarterly pump service", assetId = asset, every = 3, unit = "months", leadDays = 7, priority = "high", autoApprove = true,
            firstDueOn = Day(5), checklist = new[] { new { text = "Grease the bearings", unit = (string?)null }, new { text = "Run hours", unit = (string?)"h" } },
        });
        Assert.Equal((IntervalUnit.Months, 3, 0), (s.Unit, s.Every, s.OpenWorkOrders));

        var first = await RunAsync(planner);
        Assert.Equal(1, first.Raised);
        var wo = (await Read<WorkOrderPage>(await planner.GetAsync($"/workorders?assetId={asset}", Ct))).Items.Single();
        Assert.Equal((WorkOrderStatus.Approved, Priority.High, s.Id, DateOnly.Parse(Day(5))), (wo.Status, wo.Priority, wo.ScheduleId, wo.DueOn));
        var full = await Read<WorkOrderResponse>(await planner.GetAsync($"/workorders/{wo.Id}", Ct));
        Assert.Equal(["Grease the bearings", "Run hours"], full.Checklist.Select(c => c.Text));
        Assert.Equal(PmGenerator.ActorName, full.RequesterName);
        var audit = await api.Events.WaitForAsync<ClientActivityRecorded>(e => e.ClientId == client && e.Action == "workorder.pm_raised");
        Assert.Equal("system", audit.ActorKind);

        var again = await Read<ScheduleResponse>(await planner.GetAsync($"/pm-schedules/{s.Id}", Ct));
        Assert.Equal((DateOnly.Parse(Day(5)).AddMonths(3), 1), (again.NextDueOn, again.OpenWorkOrders));
        Assert.Equal(0, (await RunAsync(planner)).Raised);

        // Due again while the first is still open: skipped, not doubled.
        await Read<ScheduleResponse>(await planner.PutAsJsonAsync($"/pm-schedules/{s.Id}", new { title = "Quarterly pump service", every = 3, firstDueOn = Day(1) }, Ct));
        var skipped = await RunAsync(planner);
        Assert.Equal((0, 1), (skipped.Raised, skipped.SkippedOpen));
        Assert.Single((await Read<WorkOrderPage>(await planner.GetAsync($"/workorders?assetId={asset}", Ct))).Items);

        Assert.Contains("still has 1 open work order", await Problem(await planner.DeleteAsync($"/pm-schedules/{s.Id}", Ct), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task A_type_at_a_site_covers_its_live_assets_there_only_even_with_runs_at_the_same_moment()
    {
        var (client, site, _, planner) = await WorldAsync();
        var type = Guid.NewGuid();
        var a = await api.AssetAsync(client, site, type, "CHL-0001");
        var b = await api.AssetAsync(client, site, type, "CHL-0002");
        await api.AssetAsync(client, site, type, "CHL-0003", retired: true);
        await api.AssetAsync(client, Guid.NewGuid(), type, "CHL-0004");
        await api.AssetAsync(client, site, Guid.NewGuid(), "AHU-0001");

        var s = await CreateAsync(planner, new { title = "Chiller inspection", assetTypeId = type, siteId = site, every = 2, unit = "weeks", firstDueOn = Day(0), leadDays = 0 });
        var results = await Task.WhenAll(RunAsync(planner), RunAsync(planner), RunAsync(planner));
        Assert.Equal(2, results.Sum(r => r.Raised));
        var raised = (await Read<WorkOrderPage>(await planner.GetAsync("/workorders", Ct))).Items.Where(i => i.ScheduleId == s.Id).ToList();
        Assert.Equal(new[] { a, b }.Order(), raised.Select(r => r.Asset.Id).Order());
        Assert.All(raised, r => Assert.Equal(WorkOrderStatus.Requested, r.Status));
        Assert.Equal(DateOnly.Parse(Day(14)), (await Read<ScheduleResponse>(await planner.GetAsync($"/pm-schedules/{s.Id}", Ct))).NextDueOn);
    }

    [Fact]
    public async Task A_meter_schedule_raises_when_readings_pass_the_interval()
    {
        var (_, _, asset, planner) = await WorldAsync();
        var s = await CreateAsync(planner, new { title = "250 h service", assetId = asset, every = 250, unit = "meter", meterUnit = "h" });
        Assert.Null(s.NextDueOn);
        async Task Reading(decimal value) =>
            await Read<ReadingResponse>(await planner.PostAsJsonAsync($"/assets/{asset}/readings", new { unit = "h", value }, Ct));

        Assert.Equal(0, (await RunAsync(planner)).Raised); // no readings yet
        await Reading(200);
        Assert.Equal(0, (await RunAsync(planner)).Raised);
        await Reading(260);
        Assert.Equal(1, (await RunAsync(planner)).Raised);
        Assert.Equal(0, (await RunAsync(planner)).Raised);

        // Finish that one; the next is due 250 h after the reading that raised it.
        var wo = (await Read<WorkOrderPage>(await planner.GetAsync($"/workorders?assetId={asset}", Ct))).Items.Single();
        await MoveAsync(planner, wo.Id, "approve");
        await MoveAsync(planner, wo.Id, "cancel", new { reason = "Done with the annual service" });
        await Reading(400);
        Assert.Equal(0, (await RunAsync(planner)).Raised);
        await Reading(515);
        Assert.Equal(1, (await RunAsync(planner)).Raised);

        var readings = await Read<List<ReadingResponse>>(await planner.GetAsync($"/assets/{asset}/readings?unit=h", Ct));
        Assert.Equal([515m, 400m, 260m, 200m], readings.Select(r => r.Value));
        Assert.Equal("Enter the reading as a number from 0 to 1,000,000,000.",
            (await FieldErrors(await planner.PostAsJsonAsync($"/assets/{asset}/readings", new { unit = "h", value = -1 }, Ct)))["value"][0]);
    }

    [Fact]
    public async Task The_background_run_visits_every_client_with_schedules()
    {
        var (_, _, asset, planner) = await WorldAsync();
        var s = await CreateAsync(planner, new { title = "Daily walk-round", assetId = asset, every = 1, unit = "days", firstDueOn = Day(0), leadDays = 0 });
        await api.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<PmGeneratorService>().Single().RunAllAsync(Ct);
        var wo = (await Read<WorkOrderPage>(await planner.GetAsync($"/workorders?assetId={asset}", Ct))).Items.Single();
        Assert.Equal(s.Id, wo.ScheduleId);
    }

    [Fact]
    public async Task Schedules_are_validated_and_need_pm_manage_at_the_site()
    {
        var (client, site, asset, planner) = await WorldAsync();
        var errors = await FieldErrors(await planner.PostAsJsonAsync("/pm-schedules", new { title = "", every = 0, unit = "fortnights", leadDays = 400, priority = "asap" }, Ct));
        Assert.Equal("Title is required, e.g. Quarterly pump service.", errors["title"][0]);
        Assert.Contains("from 1 to 1000", errors["every"][0]);
        Assert.Equal("Choose days, weeks, months or meter.", errors["unit"][0]);
        Assert.Equal("Raise the work order 0 to 365 days before it's due.", errors["leadDays"][0]);
        Assert.Equal("Choose low, normal, high or urgent.", errors["priority"][0]);
        Assert.Equal("Choose the asset, or an asset type and a site.", errors["assetId"][0]);
        Assert.Equal("Choose the site whose assets of this type the schedule covers.", errors["siteId"][0]);

        errors = await FieldErrors(await planner.PostAsJsonAsync("/pm-schedules", new { title = "x", assetId = asset, every = 1, unit = "months" }, Ct));
        Assert.Equal("Choose when it's first due (YYYY-MM-DD).", errors["firstDueOn"][0]);
        errors = await FieldErrors(await planner.PostAsJsonAsync("/pm-schedules", new { title = "x", assetId = asset, every = 100, unit = "meter" }, Ct));
        Assert.Contains("meter's unit", errors["meterUnit"][0]);

        var tech = api.Client(api.Member(client, "Tess Technician", [site], Technician));
        Assert.Contains("Manage preventive schedules",
            await Problem(await tech.PostAsJsonAsync("/pm-schedules", new { title = "x", assetId = asset, every = 1, unit = "days", firstDueOn = Day(1) }, Ct), HttpStatusCode.Forbidden));
        var elsewhere = api.Client(api.Member(client, "Far Planner", [Guid.NewGuid()], Planner));
        Assert.Contains("Manage preventive schedules", await Problem(await elsewhere.PostAsJsonAsync("/pm-schedules",
            new { title = "x", assetTypeId = Guid.NewGuid(), siteId = site, every = 1, unit = "days", firstDueOn = Day(1) }, Ct), HttpStatusCode.Forbidden));

        var s = await CreateAsync(planner, new { title = "Monthly check", assetId = asset, every = 1, unit = "months", firstDueOn = Day(60) });
        Assert.Single(await Read<List<ScheduleResponse>>(await tech.GetAsync($"/pm-schedules?assetId={asset}", Ct)));
        Assert.Empty(await Read<List<ScheduleResponse>>(await elsewhere.GetAsync("/pm-schedules", Ct)));
        var paused = await Read<ScheduleResponse>(await planner.PutAsJsonAsync($"/pm-schedules/{s.Id}",
            new { title = "Monthly check", every = 1, firstDueOn = Day(0), active = false }, Ct));
        Assert.False(paused.Active);
        Assert.Equal(0, (await RunAsync(planner)).Raised);
        Assert.Equal(HttpStatusCode.NoContent, (await planner.DeleteAsync($"/pm-schedules/{s.Id}", Ct)).StatusCode);
        await Problem(await planner.GetAsync($"/pm-schedules/{s.Id}", Ct), HttpStatusCode.NotFound);
        var audit = api.Events.All<ClientActivityRecorded>().Where(e => e.ClientId == client).Select(e => e.Action).ToList();
        Assert.Contains("pm_schedule.created", audit);
        Assert.Contains("pm_schedule.updated", audit);
        Assert.Contains("pm_schedule.deleted", audit);
    }
}
