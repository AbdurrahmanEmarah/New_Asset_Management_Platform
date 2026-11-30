using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Inventra.Assets.Api;
using Inventra.Assets.Domain;
using Inventra.Contracts.Assets;
using Inventra.Contracts.Shared;
using Inventra.Testing;
using static Inventra.Testing.ServiceApi<Program>;

namespace Inventra.Assets.Tests;

public sealed class ImportTests(AssetsApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MultipartFormDataContent Upload(string csv, Guid typeId, string name = "pumps.csv")
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray());
        content.Headers.ContentType = new("text/csv");
        return new MultipartFormDataContent { { content, "file", name }, { new StringContent(typeId.ToString()), "typeId" } };
    }

    [Fact]
    public async Task An_import_previews_every_row_with_plain_errors_and_commits_all_or_nothing()
    {
        var client = await api.ClientAsync(maxAssets: 10);
        var site = await api.SiteAsync(client, "Plant A");
        var type = await api.PumpTypeAsync(client);
        var http = api.Client(TestUser.Member(client, "Max Manager", "assets.read", "assets.write"));
        var parent = await Read<AssetResponse>(await http.PostAsJsonAsync("/assets",
            new CreateAssetRequest(type.TypeId, "Main pump", null, site, "", null, new JsonObject { ["serial_number"] = "ZZ-0001" }), Ct));

        var template = (await (await http.GetAsync($"/types/{type.TypeId}/import-template", Ct)).Content.ReadAsStringAsync(Ct)).TrimStart('﻿');
        Assert.Equal("Name,Status,Site,Location,Parent tag,Serial number,Flow rate,Duty,Installed on,Feeds\r\n", template);

        var bad = await Read<ImportResponse>(await http.PostAsync("/imports", Upload(
            "Name,Status,Site,Location,Parent tag,Serial number,Flow rate,Duty,Colour\n" +
            "Pump 1,Broken,PL,Bay 1,PMP-000001,AB-1234,12.5,Duty,red\n" +
            ",Melted,Nowhere,,PMP-999999,bad,lots,Sometimes,\n" +
            "\"Pump, 3\",,Plant A,,,CD-5678,,,\n", type.TypeId), Ct));
        Assert.Equal((ImportStatus.Preview, 2, 1), (bad.Status, bad.Valid, bad.Invalid));
        Assert.Equal(["Colour"], bad.Unknown);
        var row = bad.Rows.Single(r => r.Line == 3);
        Assert.Equal("Name is required.", row.Errors["Name"][0]);
        Assert.StartsWith("Use one of Pump's statuses", row.Errors["Status"][0]);
        Assert.Equal("No site is called \"Nowhere\". Use a site's name or code.", row.Errors["Site"][0]);
        Assert.Equal("No asset in use has the tag PMP-999999.", row.Errors["Parent tag"][0]);
        Assert.Equal("Use the format AB-1234.", row.Errors["Serial number"][0]);
        Assert.Contains("number", row.Errors["Flow rate"][0]);
        Assert.Contains("Choose one of the options for Duty", row.Errors["Duty"][0]);
        Assert.Equal("1 row has errors. Fix it in the file and upload it again; nothing was imported.", bad.CannotCommitReason);
        Assert.Equal(bad.CannotCommitReason, await Problem(await http.PostAsync($"/imports/{bad.Id}/commit", null, Ct), HttpStatusCode.Conflict));
        Assert.Single((await Read<AssetPage>(await http.GetAsync("/assets", Ct))).Items); // nothing was created

        var good = await Read<ImportResponse>(await http.PostAsync("/imports", Upload(
            "Name;Status;Site;Location;Parent tag;Serial number;Flow rate\n" +
            "Pump 1;Broken;PL;Bay 1;pmp-000001;AB-1234;12.5\n" +
            "\"Pump; 2\";;Plant A;;;CD-5678;\n", type.TypeId), Ct));
        Assert.Equal((2, 0, (string?)null), (good.Valid, good.Invalid, good.CannotCommitReason));
        var done = await Read<ImportResponse>(await http.PostAsync($"/imports/{good.Id}/commit", null, Ct));
        Assert.Equal((ImportStatus.Committed, 2), (done.Status, done.Created));
        var assets = (await Read<AssetPage>(await http.GetAsync("/assets", Ct))).Items.OrderBy(a => a.Tag).ToList();
        Assert.Equal(["PMP-000001", "PMP-000002", "PMP-000003"], assets.Select(a => a.Tag));
        var first = await Read<AssetResponse>(await http.GetAsync($"/assets/{assets[1].Id}", Ct));
        Assert.Equal(("Pump 1", "broken", site, "Bay 1", parent.Id, 12.5m), (first.Name, first.Status.Key, first.SiteId, first.Location, first.Parent!.Id, first.Values["flow_rate"]!.GetValue<decimal>()));
        Assert.Equal("Pump; 2", assets[2].Name);

        Assert.Contains("already committed", await Problem(await http.PostAsync($"/imports/{good.Id}/commit", null, Ct), HttpStatusCode.Conflict));
        var audit = Assert.Single(api.Events.All<ClientActivityRecorded>(), e => e.ClientId == client && e.Action == "asset.imported");
        Assert.Equal("Imported 2 Pump assets from pumps.csv (PMP-000002 to PMP-000003).", audit.Details);
        Assert.Equal(3, api.Events.All<AssetChanged>().Count(e => e.ClientId == client));
        await api.Events.WaitForAsync<ClientAssetsCounted>(e => e.ClientId == client && e.Assets == 3);
    }

    [Fact]
    public async Task An_import_respects_the_plan_limit_site_scope_and_file_rules()
    {
        var client = await api.ClientAsync(maxAssets: 2);
        var site = await api.SiteAsync(client, "Plant A");
        var other = await api.SiteAsync(client, "Plant B");
        var type = await api.PumpTypeAsync(client);
        var http = api.Client(TestUser.Member(client, "Max Manager", "assets.read", "assets.write") with { Sites = [site] });

        var three = await Read<ImportResponse>(await http.PostAsync("/imports", Upload(
            "Name,Site,Serial number\nA,Plant A,AB-0001\nB,Plant A,AB-0002\nC,Plant B,AB-0003\n", type.TypeId), Ct));
        Assert.Equal("Your role doesn't let you add assets at this site.", three.Rows.Single(r => r.Line == 4).Errors["Site"][0]);
        var fits = await Read<ImportResponse>(await http.PostAsync("/imports", Upload("Name,Site,Serial number\nA,Plant A,AB-0001\nB,Plant A,AB-0002\nC,Plant A,AB-0003\n", type.TypeId), Ct));
        Assert.Contains("don't fit. Import at most 2", await Problem(await http.PostAsync($"/imports/{fits.Id}/commit", null, Ct), HttpStatusCode.Conflict));
        Assert.Empty((await Read<AssetPage>(await http.GetAsync("/assets", Ct))).Items);

        Assert.Contains("no \"Name\" column", (await FieldErrors(await http.PostAsync("/imports", Upload("Title\nx\n", type.TypeId), Ct)))["file"][0]);
        Assert.StartsWith("Upload a .csv or .xlsx file", (await FieldErrors(await http.PostAsync("/imports", Upload("Name\nx\n", type.TypeId, "pumps.pdf"), Ct)))["file"][0]);
        var big = "Name,Site,Serial number\n" + string.Concat(Enumerable.Range(0, 5001).Select(i => $"P{i},Plant A,AB-0001\n"));
        Assert.Contains("more than 5,000 rows", (await FieldErrors(await http.PostAsync("/imports", Upload(big, type.TypeId), Ct)))["file"][0]);
        var reader = api.Client(TestUser.Member(client, "Reader", "assets.read"));
        Assert.Contains("Create and edit assets", await Problem(await reader.PostAsync("/imports", Upload("Name\nx\n", type.TypeId), Ct), HttpStatusCode.Forbidden));
        _ = other;
    }
}
