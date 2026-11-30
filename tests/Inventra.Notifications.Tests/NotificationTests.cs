using System.Net;
using System.Net.Http.Json;
using Inventra.Contracts.WorkOrders;
using Inventra.Notifications.Api;
using Inventra.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Inventra.Testing.ServiceApi<Program>;

namespace Inventra.Notifications.Tests;

public sealed class NotificationTests(NotificationsApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TestUser Person(Guid client, string name, Guid[]? sites = null, params string[] permissions) =>
        TestUser.Member(client, name, permissions.Length == 0 ? ["workorders.read"] : permissions) with { Sites = sites ?? [] };

    private static Guid Id(TestUser user) => TestCallerDirectory.UserIdOf(user);

    private static WorkOrderStatusChanged Moved(Guid client, Guid wo, string from, string to, Guid? requester, Guid? assignee, Guid? actor,
        bool assigneeChanged = false, DateTimeOffset? at = null) =>
        new(client, wo, "WO-000042", Guid.NewGuid(), from, to, "Pat Planner", at ?? DateTimeOffset.UtcNow,
            "Pump leaking", Guid.NewGuid(), requester, assignee, assignee is null ? null : "Tess Technician", actor, assigneeChanged);

    private async Task<NotificationPage> PageAsync(TestUser user, string query = "") =>
        await Read<NotificationPage>(await api.Client(user).GetAsync($"/notifications{query}", Ct));

    [Fact]
    public async Task The_assignee_and_the_requester_hear_about_their_jobs_but_not_about_their_own_actions()
    {
        var client = Guid.NewGuid();
        var rita = Person(client, "Rita Requester");
        var tess = Person(client, "Tess Technician");
        var pat = Person(client, "Pat Planner");
        var wo = Guid.NewGuid();

        await api.DeliverAsync(Moved(client, wo, "", "requested", Id(rita), null, Id(rita))); // raised by Rita herself: nothing
        await api.DeliverAsync(Moved(client, wo, "requested", "approved", Id(rita), null, Id(pat)));
        var assigned = Moved(client, wo, "approved", "assigned", Id(rita), Id(tess), Id(pat), assigneeChanged: true);
        await api.DeliverAsync(assigned);
        await api.DeliverAsync(assigned); // redelivered: nothing more
        await api.DeliverAsync(Moved(client, wo, "assigned", "in_progress", Id(rita), Id(tess), Id(tess))); // Tess's own move: Rita hears, Tess doesn't

        var ritas = await PageAsync(rita);
        Assert.Equal(["WO-000042: Pump leaking is in progress", "WO-000042: Pump leaking is assigned", "WO-000042: Pump leaking is approved"], ritas.Items.Select(i => i.Title));
        Assert.Equal((3, 3), (ritas.Total, ritas.Unread));
        Assert.All(ritas.Items, i => Assert.Equal(("status_changed", $"/work-orders/{wo}", false), (i.Kind, i.Link, i.Read)));
        Assert.Equal("Pat Planner moved your request from requested to approved.", ritas.Items[2].Body);

        var tesses = await PageAsync(tess);
        var only = Assert.Single(tesses.Items);
        Assert.Equal(("assigned", "Assigned to you: WO-000042: Pump leaking"), (only.Kind, only.Title));
        Assert.Empty((await PageAsync(pat)).Items);

        // Reassigned to Otto: he hears; a self-assignment doesn't notify.
        var otto = Person(client, "Otto Other");
        await api.DeliverAsync(Moved(client, wo, "in_progress", "in_progress", Id(rita), Id(otto), Id(pat), assigneeChanged: true));
        await api.DeliverAsync(Moved(client, Guid.NewGuid(), "approved", "assigned", null, Id(pat), Id(pat), assigneeChanged: true));
        Assert.Equal("assigned", Assert.Single((await PageAsync(otto)).Items).Kind);
        Assert.Empty((await PageAsync(pat)).Items);
        Assert.Equal(3, (await PageAsync(rita)).Total); // same status (in_progress to in_progress): not a status change
    }

    [Fact]
    public async Task Overdue_goes_to_the_assignee_or_else_to_the_planners_at_the_site_once_a_day()
    {
        var client = Guid.NewGuid();
        var site = Guid.NewGuid();
        var tess = Person(client, "Tess Technician");
        var planner = Person(client, "Pat Planner", [site], "workorders.read", "workorders.assign");
        var allSites = Person(client, "Alex Allsites", [], "workorders.assign");
        var elsewhere = Person(client, "Far Planner", [Guid.NewGuid()], "workorders.assign");
        var bystander = Person(client, "Rita Requester", [site], "workorders.read");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var mine = new WorkOrderOverdue(client, Guid.NewGuid(), "WO-000001", "Inspect pump", Guid.NewGuid(), site, today.AddDays(-3), Id(tess), today, DateTimeOffset.UtcNow);
        await api.DeliverAsync(mine);
        await api.DeliverAsync(mine with { OccurredAt = DateTimeOffset.UtcNow.AddMinutes(30) }); // same job, same day
        var nobody = new WorkOrderOverdue(client, Guid.NewGuid(), "WO-000002", "Replace filter", Guid.NewGuid(), site, today.AddDays(-1), null, today, DateTimeOffset.UtcNow);
        await api.DeliverAsync(nobody);

        var t = Assert.Single((await PageAsync(tess)).Items);
        Assert.Equal(("overdue", "Overdue: WO-000001: Inspect pump"), (t.Kind, t.Title));
        Assert.Contains("3 days ago", t.Body);
        Assert.Equal("Overdue: WO-000002: Replace filter", Assert.Single((await PageAsync(planner)).Items).Title);
        Assert.Contains("Nobody is assigned yet.", Assert.Single((await PageAsync(allSites)).Items).Body);
        Assert.Empty((await PageAsync(elsewhere)).Items);
        Assert.Empty((await PageAsync(bystander)).Items);

        // Next day: told again. Each planner reads a site notice separately.
        await api.DeliverAsync(mine with { OnDate = today.AddDays(1) });
        Assert.Equal(2, (await PageAsync(tess)).Total);
        var read = await Read<NotificationResponse>(await api.Client(planner).PostAsJsonAsync($"/notifications/{(await PageAsync(planner)).Items[0].Id}/read", new { }, Ct));
        Assert.True(read.Read);
        Assert.Equal(0, (await PageAsync(planner)).Unread);
        Assert.Equal(1, (await PageAsync(allSites)).Unread);
    }

    [Fact]
    public async Task Low_stock_goes_to_the_people_who_manage_inventory_at_the_site_once_a_day()
    {
        var client = Guid.NewGuid();
        var site = Guid.NewGuid();
        var keeper = Person(client, "Sam Storekeeper", [site], "inventory.read", "inventory.manage");
        var allSites = Person(client, "Alex Allsites", [], "inventory.manage");
        var elsewhere = Person(client, "Far Keeper", [Guid.NewGuid()], "inventory.manage");
        var planner = Person(client, "Pat Planner", [site], "inventory.read", "workorders.assign");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var low = new Contracts.Inventory.StockLow(client, Guid.NewGuid(), "Main store", site, Guid.NewGuid(), "BRG-6204", "Bearing 6204", "each",
            1, 4, 10, today, DateTimeOffset.UtcNow);
        await api.DeliverAsync(low);
        await api.DeliverAsync(low with { Available = 0, OccurredAt = DateTimeOffset.UtcNow.AddMinutes(5) }); // same part, store and day

        var n = Assert.Single((await PageAsync(keeper)).Items);
        Assert.Equal(("low_stock", "Low stock: BRG-6204 Bearing 6204 in Main store"), (n.Kind, n.Title));
        Assert.Equal("1 each free, below the minimum of 4. Reorder 10 each.", n.Body);
        Assert.Equal($"/inventory/stock?storeId={low.StoreId}&partId={low.PartId}", n.Link);
        Assert.Single((await PageAsync(allSites)).Items);
        Assert.Empty((await PageAsync(elsewhere)).Items);
        Assert.Empty((await PageAsync(planner)).Items);

        await api.DeliverAsync(low with { OnDate = today.AddDays(1) });
        Assert.Equal(2, (await PageAsync(keeper)).Total);
    }

    [Fact]
    public async Task People_read_their_own_one_by_one_or_all_at_once_and_page_through_them()
    {
        var client = Guid.NewGuid();
        var rita = Person(client, "Rita Requester");
        var start = DateTimeOffset.UtcNow.AddHours(-1);
        for (var i = 0; i < 5; i++)
            await api.DeliverAsync(Moved(client, Guid.NewGuid(), "requested", "approved", Id(rita), null, Guid.NewGuid(), at: start.AddMinutes(i)));

        var first = await PageAsync(rita, "?pageSize=2");
        Assert.Equal((5, 5, 2, 1), (first.Total, first.Unread, first.Items.Count, first.Page));
        var third = await PageAsync(rita, "?pageSize=2&page=3");
        Assert.Single(third.Items);

        var http = api.Client(rita);
        await Read<NotificationResponse>(await http.PostAsJsonAsync($"/notifications/{first.Items[0].Id}/read", new { }, Ct));
        await Read<NotificationResponse>(await http.PostAsJsonAsync($"/notifications/{first.Items[0].Id}/read", new { }, Ct)); // twice: still once
        var unread = await PageAsync(rita, "?unreadOnly=true");
        Assert.Equal((4, 4), (unread.Total, unread.Unread));
        Assert.DoesNotContain(unread.Items, i => i.Id == first.Items[0].Id);

        Assert.Equal(4, (await Read<ReadAllResponse>(await http.PostAsJsonAsync("/notifications/read-all", new { }, Ct))).Marked);
        Assert.Equal(0, (await Read<ReadAllResponse>(await http.PostAsJsonAsync("/notifications/read-all", new { }, Ct))).Marked);
        var all = await PageAsync(rita);
        Assert.Equal((5, 0), (all.Total, all.Unread));
        Assert.All(all.Items, i => Assert.True(i.Read));
    }

    [Fact]
    public async Task Nobody_sees_or_reads_anyone_elses()
    {
        var client = Guid.NewGuid();
        var rita = Person(client, "Rita Requester");
        await api.DeliverAsync(Moved(client, Guid.NewGuid(), "requested", "approved", Id(rita), null, Guid.NewGuid()));
        var ritas = await PageAsync(rita);
        var id = ritas.Items.Single().Id;

        var colleague = Person(client, "Colin Colleague");
        Assert.Empty((await PageAsync(colleague)).Items);
        Assert.Contains("no notification with this id", await Problem(await api.Client(colleague).PostAsJsonAsync($"/notifications/{id}/read", new { }, Ct), HttpStatusCode.NotFound));
        Assert.Empty((await PageAsync(Person(Guid.NewGuid(), "Rita Requester") with { Id = rita.Id })).Items); // same person id, another company

        var support = await Read<NotificationPage>(await api.Support(client, "change").GetAsync("/notifications", Ct));
        Assert.Equal((0, 0), (support.Total, support.Unread));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Client(null).GetAsync("/notifications", Ct)).StatusCode);
        Assert.False((await PageAsync(rita)).Items.Single().Read);
    }

    [Fact]
    public async Task A_delivery_twice_at_the_same_moment_stores_one_notification()
    {
        var client = Guid.NewGuid();
        var rita = Person(client, "Rita Requester");
        var e = Moved(client, Guid.NewGuid(), "requested", "approved", Id(rita), null, Guid.NewGuid());
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => api.DeliverAsync(e)));
        Assert.Equal(1, (await PageAsync(rita)).Total);
    }
}

public sealed class ContractTests(NotificationsApi api)
{
    [Fact]
    public async Task The_contract_matches_and_the_model_has_no_pending_changes()
    {
        await api.AssertContractAsync("notifications");
        await using var scope = api.Services.CreateAsyncScope();
        Assert.False(scope.ServiceProvider.GetRequiredService<Data.NotificationsDbContext>().Database.HasPendingModelChanges());
    }

    [Fact]
    public Task Every_table_has_a_forced_tenant_policy() => api.AssertRowSecurityAsync(Data.NotificationsDbContext.TenantTables);
}
