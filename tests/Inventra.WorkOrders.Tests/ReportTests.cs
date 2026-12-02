using System.Net;
using System.Net.Http.Json;
using Inventra.WorkOrders.Api;
using Inventra.WorkOrders.Domain;
using static Inventra.Testing.ServiceApi<Program>;
using static Inventra.WorkOrders.Tests.WorkOrdersApi;

namespace Inventra.WorkOrders.Tests;

public sealed class ReportTests(WorkOrdersApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Day(int offset) => DateTime.UtcNow.AddDays(offset).ToString("yyyy-MM-dd");

    [Fact]
    public async Task Reports_cover_history_pm_compliance_repair_time_and_downtime()
    {
        var client = Guid.NewGuid();
        var site = Guid.NewGuid();
        api.People.Site(site, "Plant A");
        var type = Guid.NewGuid();
        var asset = await api.AssetAsync(client, site, type, "PMP-0001");
        var tech = api.Member(client, "Tess Technician", [site], Technician);
        var planner = api.Client(api.Member(client, "Pat Planner", [site], [.. Planner, "reports.view"]));

        // Unplanned repair with a hold: MTTR and downtime.
        var repair = await RaiseAsync(planner, asset, "Seal leaking");
        await MoveAsync(planner, repair.Id, "approve");
        await MoveAsync(planner, repair.Id, "assign", new { assigneeId = UserId(tech) });
        await MoveAsync(planner, repair.Id, "start");
        await MoveAsync(planner, repair.Id, "hold", new { reason = "Waiting for parts" });
        await Task.Delay(50, Ct);
        await MoveAsync(planner, repair.Id, "resume");
        await MoveAsync(planner, repair.Id, "complete");

        // Planned work: one late, one on time, one missed, one pending.
        async Task<Guid> PlanAsync(string title, int dueIn) =>
            (await Read<ScheduleResponse>(await planner.PostAsJsonAsync("/pm-schedules",
                new { title, assetId = asset, every = 1, unit = "months", firstDueOn = Day(dueIn), leadDays = 7, autoApprove = true }, Ct))).Id;
        var late = await PlanAsync("Late check", -1);
        var onTime = await PlanAsync("On-time check", 3);
        await PlanAsync("Missed check", -2);
        await PlanAsync("Pending check", 5);
        Assert.Equal(4, (await Read<PmRunResponse>(await planner.PostAsJsonAsync("/pm-schedules/run", new { }, Ct))).Raised);
        var all = (await Read<WorkOrderPage>(await planner.GetAsync("/workorders?pageSize=50", Ct))).Items;
        foreach (var schedule in new[] { late, onTime })
        {
            var id = all.Single(w => w.ScheduleId == schedule).Id;
            await MoveAsync(planner, id, "assign", new { assigneeId = UserId(tech) });
            await MoveAsync(planner, id, "start");
            await MoveAsync(planner, id, "complete");
        }

        var pm = await Read<List<PmComplianceRow>>(await planner.GetAsync($"/reports/pm-compliance?from={Day(-10)}&to={Day(10)}", Ct));
        Assert.All(pm, r => Assert.Equal("Plant A", r.SiteName));
        Assert.Equal((4, 1, 1, 1, 1), (pm.Sum(r => r.Due), pm.Sum(r => r.OnTime), pm.Sum(r => r.Late), pm.Sum(r => r.Missed), pm.Sum(r => r.Pending)));

        var mttr = Assert.Single(await Read<List<MttrRow>>(await planner.GetAsync("/reports/mttr", Ct)));
        Assert.Equal((type, "Pump", 1), (mttr.AssetTypeId, mttr.AssetType, mttr.Repairs));
        Assert.True(mttr.MeanHours > 0);

        var down = Assert.Single(await Read<List<DowntimeRow>>(await planner.GetAsync("/reports/downtime", Ct)));
        Assert.Equal(("PMP-0001", "Plant A", 1), (down.AssetTag, down.SiteName, down.Holds));
        Assert.True(down.HoursOnHold > 0);

        var history = await Read<WorkOrderReportPage>(await planner.GetAsync("/reports/work-orders?pageSize=2", Ct));
        Assert.Equal((5, 2), (history.Total, history.Items.Count));
        var done = await Read<WorkOrderReportPage>(await planner.GetAsync($"/reports/work-orders?status=completed&assetTypeId={type}", Ct));
        Assert.Equal(3, done.Total);
        var seal = done.Items.Single(i => i.Title == "Seal leaking");
        Assert.Equal((false, "Pump", "Plant A", "Tess Technician"), (seal.Planned, seal.AssetType, seal.SiteName, seal.AssigneeName));
        Assert.True(seal.HoursOnHold > 0);

        var csv = (await (await planner.GetAsync("/reports/work-orders?format=csv", Ct)).Content.ReadAsStringAsync(Ct)).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("Number,Title,Status,Priority,Planned,Asset tag,Asset,Asset type,Site,", csv[0]);
        Assert.Equal(6, csv.Length);
        var xlsx = await planner.GetAsync("/reports/pm-compliance?format=xlsx", Ct);
        Assert.Equal(HttpStatusCode.OK, xlsx.StatusCode);
        Assert.Equal((byte)'P', (await xlsx.Content.ReadAsByteArrayAsync(Ct))[0]); // a zip (xlsx) file
    }

    [Fact]
    public async Task Reports_need_the_permission_follow_site_scope_and_check_their_filters()
    {
        var client = Guid.NewGuid();
        var site = Guid.NewGuid();
        var asset = await api.AssetAsync(client, site);
        var planner = api.Client(api.Member(client, "Pat Planner", [site], [.. Planner, "reports.view"]));
        await RaiseAsync(planner, asset);

        Assert.Contains("View reports", await Problem(await api.Client(api.Member(client, "No Reports", [site], Planner)).GetAsync("/reports/mttr", Ct), HttpStatusCode.Forbidden));
        var elsewhere = api.Client(api.Member(client, "Far Viewer", [Guid.NewGuid()], "workorders.read", "reports.view"));
        Assert.Equal(0, (await Read<WorkOrderReportPage>(await elsewhere.GetAsync("/reports/work-orders", Ct))).Total);
        var viewer = api.Client(api.Member(client, "Vic Viewer", [], "workorders.read", "reports.view"));
        Assert.Equal(1, (await Read<WorkOrderReportPage>(await viewer.GetAsync("/reports/work-orders", Ct))).Total); // not only their own

        Assert.Equal("The end date must be on or after the start date.", (await FieldErrors(await planner.GetAsync($"/reports/mttr?from={Day(0)}&to={Day(-1)}", Ct)))["to"][0]);
        Assert.Equal("Choose a period of up to 3 years.", (await FieldErrors(await planner.GetAsync($"/reports/mttr?from={Day(-1200)}", Ct)))["from"][0]);
        Assert.Equal("Choose json, csv or xlsx.", (await FieldErrors(await planner.GetAsync("/reports/downtime?format=pdf", Ct)))["format"][0]);
    }
}
