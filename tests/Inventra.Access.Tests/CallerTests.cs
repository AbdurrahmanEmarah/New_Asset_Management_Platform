using System.Net;
using System.Net.Http.Json;
using Inventra.Access.Api;
using Inventra.Contracts.Access;
using Inventra.Contracts.Shared;
using Inventra.Testing;
using static Inventra.Access.Tests.AccessApi;

namespace Inventra.Access.Tests;

/// <summary>What other client services learn about the caller, and how their activity reaches the audit log.</summary>
public sealed class CallerTests(AccessApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Members_get_their_permissions_and_assignment_sites()
    {
        var company = await api.CreateCompanyAsync();
        var hq = await Read<SiteResponse>(await api.Client(company.Owner).PostAsJsonAsync("/sites", new SiteRequest("HQ", "HQ", null), Ct));
        var roles = await Read<List<RoleResponse>>(await api.Client(company.Owner).GetAsync("/roles", Ct));
        var (tech, techId) = await api.AddMemberWithRolesAsync(company, [new(roles.Single(r => r.BuiltInKey == "technician").Id, [hq.Id])]);

        var info = await Read<CallerInfo>(await api.Client(tech).GetAsync("/internal/caller", Ct));
        Assert.Equal((company.Id, "user", techId, false, false), (info.ClientId, info.ActorKind, info.UserId!.Value, info.IsOwner, info.ReadOnly));
        Assert.Contains("assets.read", info.Permissions);
        Assert.Equal([hq.Id], Assert.Single(info.Grants).SiteIds);

        var owner = await Read<CallerInfo>(await api.Client(company.Owner).GetAsync("/internal/caller", Ct));
        Assert.True(owner.IsOwner);
        Assert.Equal(PermissionNames.Labels.Count, owner.Permissions.Count);
        Assert.Contains("isn't linked to a company", await Problem(await api.Client(TestUser.Tenant(null, "x", "X", "x@example.test")).GetAsync("/internal/caller", Ct), HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task Work_orders_can_ask_who_may_be_given_work_at_a_site()
    {
        var company = await api.CreateCompanyAsync();
        var owner = api.Client(company.Owner);
        var hq = await Read<SiteResponse>(await owner.PostAsJsonAsync("/sites", new SiteRequest("HQ", "HQ", null), Ct));
        var annex = await Read<SiteResponse>(await owner.PostAsJsonAsync("/sites", new SiteRequest("Annex", "AX", null), Ct));
        var roles = await Read<List<RoleResponse>>(await owner.GetAsync("/roles", Ct));
        Guid Role(string key) => roles.Single(r => r.BuiltInKey == key).Id;
        var (_, hqTech) = await api.AddMemberWithRolesAsync(company, [new(Role("technician"), [hq.Id])]);
        var (_, annexTech) = await api.AddMemberWithRolesAsync(company, [new(Role("technician"), [annex.Id])]);
        var (planner, plannerId) = await api.AddMemberWithRolesAsync(company, [new(Role("maintenance_planner"), [])]);
        var (requester, _) = await api.AddMemberWithRolesAsync(company, [new(Role("requester"), [])]);

        var atHq = await Read<List<PersonInfo>>(await api.Client(planner).GetAsync($"/internal/people?permission=workorders.complete&siteId={hq.Id}", Ct));
        Assert.Contains(atHq, p => p.UserId == hqTech);
        Assert.Contains(atHq, p => p.UserId == plannerId); // an all-sites assignment covers HQ
        Assert.DoesNotContain(atHq, p => p.UserId == annexTech);
        var everywhere = await Read<List<PersonInfo>>(await api.Client(planner).GetAsync("/internal/people?permission=workorders.complete", Ct));
        Assert.DoesNotContain(everywhere, p => p.UserId == hqTech); // no site: only all-sites assignments

        Assert.Contains("Assign technicians", await Problem(await api.Client(requester).GetAsync("/internal/people?permission=workorders.complete", Ct), HttpStatusCode.Forbidden));
        Assert.Equal(HttpStatusCode.BadRequest, (await api.Client(planner).GetAsync("/internal/people?permission=workorders.fly", Ct)).StatusCode);
    }

    [Fact]
    public async Task Built_in_roles_split_work_order_permissions_by_job()
    {
        var company = await api.CreateCompanyAsync();
        var roles = await Read<List<RoleResponse>>(await api.Client(company.Owner).GetAsync("/roles", Ct));
        IEnumerable<string> Work(string key) => roles.Single(r => r.BuiltInKey == key).Permissions.Where(p => p.StartsWith("workorders.", StringComparison.Ordinal)).Order();
        Assert.Equal(["workorders.approve", "workorders.assign", "workorders.close", "workorders.complete", "workorders.read", "workorders.request"], Work("maintenance_planner"));
        Assert.Equal(["workorders.complete", "workorders.read", "workorders.request"], Work("technician"));
        Assert.Equal(["workorders.read", "workorders.request"], Work("requester"));

        IEnumerable<string> Stock(string key) => roles.Single(r => r.BuiltInKey == key).Permissions
            .Where(p => p.StartsWith("inventory.", StringComparison.Ordinal) || p.StartsWith("purchasing.", StringComparison.Ordinal)).Order();
        Assert.Equal(["inventory.manage", "inventory.read"], Stock("storekeeper"));
        Assert.Equal(["inventory.read"], Stock("maintenance_planner"));
        Assert.Equal(["inventory.manage", "inventory.read", "purchasing.approve"], Stock("admin"));
    }

    [Fact]
    public async Task Support_passes_are_described_but_the_lookup_itself_is_not_audited()
    {
        var company = await api.CreateCompanyAsync();
        var started = await Read<StartedSupportPassResponse>(await api.Client(TestUser.PlatformSupport).PostAsJsonAsync(
            $"/platform/clients/{company.Id}/support-passes", new StartSupportPassRequest("Checking the asset register", 30, "read"), Ct));
        var info = await Read<CallerInfo>(await api.SupportClient(TestUser.PlatformSupport, started.HeaderValue).GetAsync("/internal/caller", Ct));
        Assert.Equal(("support", started.Pass.Id, true), (info.ActorKind, info.SupportPassId!.Value, info.ReadOnly));

        var audit = await Read<List<AuditEntryResponse>>(await api.Client(company.Owner).GetAsync($"/audit?supportPassId={started.Pass.Id}", Ct));
        Assert.DoesNotContain(audit, a => a.Details.Contains("/internal/caller"));
    }

    [Fact]
    public async Task Activity_from_other_services_lands_in_the_clients_audit_log()
    {
        var company = await api.CreateCompanyAsync();
        var target = Guid.NewGuid();
        await api.DeliverAsync(new ClientActivityRecorded(company.Id, "assets", "u1", "Max Manager", "user", "asset.created", "asset", target,
            "Added PMP-000001 Pump.", null, DateTimeOffset.UtcNow));
        await api.DeliverAsync(new ClientActivityRecorded(company.Id, "catalog", "s1", "Sam (Inventra support)", "support", "support.request", "support_pass", null,
            "catalog: GET /types", Guid.NewGuid(), DateTimeOffset.UtcNow));

        var audit = await Read<List<AuditEntryResponse>>(await api.Client(company.Owner).GetAsync("/audit", Ct));
        Assert.Contains(audit, a => a.Action == "asset.created" && a.TargetId == target && a.ActorName == "Max Manager");
        Assert.Contains(audit, a => a.Action == "support.request" && a.ActorKind == Domain.ActorKind.Support);
        var other = await api.CreateCompanyAsync("Other Co.");
        Assert.DoesNotContain(await Read<List<AuditEntryResponse>>(await api.Client(other.Owner).GetAsync("/audit", Ct)), a => a.TargetId == target);
    }

    [Fact]
    public void Permission_labels_shared_with_other_services_match_the_catalog()
    {
        var catalog = Domain.Permissions.Catalog.SelectMany(a => a.Permissions).ToDictionary(p => p.Key, p => p.Label);
        Assert.Equal(catalog.OrderBy(kv => kv.Key), PermissionNames.Labels.OrderBy(kv => kv.Key));
    }

    [Fact]
    public async Task Sites_are_sent_to_Assets_on_every_change_and_again_on_request()
    {
        var company = await api.CreateCompanyAsync();
        var site = await Read<SiteResponse>(await api.Client(company.Owner).PostAsJsonAsync("/sites", new SiteRequest("Tower C", "TWC", null), Ct));
        await api.Events.WaitForAsync<SiteCreated>(e => e.SiteId == site.Id && e.Code == "TWC" && e.IsActive);
        await Read<SiteResponse>(await api.Client(company.Owner).PutAsJsonAsync($"/sites/{site.Id}", new SiteRequest("Tower C", "TWC", false), Ct));
        await api.Events.WaitForAsync<SiteUpdated>(e => e.SiteId == site.Id && !e.IsActive);

        var at = DateTimeOffset.UtcNow.AddMinutes(1);
        await api.DeliverAsync(new Contracts.Assets.SitesRequested(company.Id, at));
        await api.Events.WaitForAsync<SiteUpdated>(e => e.SiteId == site.Id && e.OccurredAt == at);
    }

    [Fact]
    public async Task The_audit_log_filters_by_subject()
    {
        var company = await api.CreateCompanyAsync();
        var asset = Guid.NewGuid();
        foreach (var action in new[] { "asset.created", "asset.updated" })
            await api.DeliverAsync(new ClientActivityRecorded(company.Id, "assets", "u1", "Max", "user", action, "asset", asset, action, null, DateTimeOffset.UtcNow));
        await api.DeliverAsync(new ClientActivityRecorded(company.Id, "assets", "u1", "Max", "user", "asset.created", "asset", Guid.NewGuid(), "other", null, DateTimeOffset.UtcNow));

        var history = await Read<List<AuditEntryResponse>>(await api.Client(company.Owner).GetAsync($"/audit?subjectId={asset}", Ct));
        Assert.Equal(["asset.updated", "asset.created"], history.Select(a => a.Action).ToArray());
    }
}
