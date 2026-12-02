using System.Net;
using Inventra.Access.Api;
using Inventra.Contracts.Shared;
using static Inventra.Access.Tests.AccessApi;

namespace Inventra.Access.Tests;

/// <summary>The audit explorer: filters over every service's entries, and the CSV export.</summary>
public sealed class AuditExplorerTests(AccessApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Entries_filter_by_actor_action_subject_support_and_date_and_export_as_csv()
    {
        var company = await api.CreateCompanyAsync();
        var asset = Guid.NewGuid();
        var pass = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await api.DeliverAsync(new ClientActivityRecorded(company.Id, "assets", "u1", "Max Manager", "user", "asset.created", "asset", asset, "Added PMP-000001, \"Pump\".", null, now));
        await api.DeliverAsync(new ClientActivityRecorded(company.Id, "workorders", "u2", "Pat Planner", "user", "workorder.approve", "asset", asset, "Approved WO-000001.", null, now));
        await api.DeliverAsync(new ClientActivityRecorded(company.Id, "inventory", "s1", "Sam (Inventra support)", "support", "stock.received", "part", Guid.NewGuid(),
            "=cmd|' /C calc'!A0", pass, now));
        await api.DeliverAsync(new ClientActivityRecorded(company.Id, "assets", "u1", "Max Manager", "user", "asset.updated", "asset", asset, "Old change.", null, now.AddDays(-40)));
        var owner = api.Client(company.Owner);

        async Task<List<string>> Actions(string query) =>
            (await Read<List<AuditEntryResponse>>(await owner.GetAsync($"/audit?{query}", Ct))).Select(a => a.Action).ToList();

        Assert.Equal(["asset.created", "asset.updated"], (await Actions("actor=max")).Order());
        Assert.Equal(["asset.created", "asset.updated"], (await Actions("action=asset.")).Order());
        Assert.Equal(["workorder.approve"], await Actions("action=workorder."));
        Assert.Equal(["asset.created", "asset.updated", "workorder.approve"], (await Actions($"subjectType=asset&subjectId={asset}")).Order());
        Assert.Equal(["stock.received"], await Actions("supportOnly=true"));
        Assert.Equal(["stock.received"], await Actions("actorKind=support"));
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        Assert.DoesNotContain("asset.updated", await Actions($"from={today.AddDays(-7):yyyy-MM-dd}&to={today:yyyy-MM-dd}"));
        Assert.Equal(["asset.updated"], await Actions($"action=asset.&to={today.AddDays(-30):yyyy-MM-dd}"));
        Assert.Equal("The end date must be on or after the start date.", (await FieldErrors(await owner.GetAsync($"/audit?from={today:yyyy-MM-dd}&to={today.AddDays(-1):yyyy-MM-dd}", Ct)))["to"][0]);
        Assert.Equal("Use user, support, platform, system or api_key.", (await FieldErrors(await owner.GetAsync("/audit?actorKind=robot", Ct)))["actorKind"][0]);

        var csv = await owner.GetAsync("/audit/export.csv?action=asset.created", Ct);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        var text = (await csv.Content.ReadAsStringAsync(Ct)).TrimStart('﻿');
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("At (UTC),Actor,Actor kind,Action,Subject type,Subject id,Details,Support pass", lines[0]);
        Assert.Equal(2, lines.Length);
        Assert.Contains("\"Added PMP-000001, \"\"Pump\"\".\"", lines[1]);
        var support = (await (await owner.GetAsync("/audit/export.csv?supportOnly=true", Ct)).Content.ReadAsStringAsync(Ct)).Split("\r\n")[1];
        Assert.Contains(",'=cmd|' /C calc'!A0,", support); // a formula can't run when the file is opened

        var tech = (await api.AddMemberAsync(company, "technician")).User;
        Assert.Contains("\"View the audit log\"", await Problem(await api.Client(tech).GetAsync("/audit/export.csv", Ct), HttpStatusCode.Forbidden));
    }
}
