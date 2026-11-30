using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Inventra.Assets.Api;
using Inventra.Testing;
using static Inventra.Testing.ServiceApi<Program>;

namespace Inventra.Assets.Tests;

public sealed class ExportTests(AssetsApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_register_exports_as_csv_or_xlsx_with_type_fields_as_columns_and_site_scope()
    {
        var client = await api.ClientAsync();
        var site = await api.SiteAsync(client, "Plant A");
        var other = await api.SiteAsync(client, "Plant B");
        var type = await api.PumpTypeAsync(client);
        var manager = TestUser.Member(client, "Max Manager", "assets.read", "assets.write", "reports.view");
        var http = api.Client(manager);
        await Read<AssetResponse>(await http.PostAsJsonAsync("/assets", new CreateAssetRequest(type.TypeId, "Pump, north", null, site, "Bay 1", null,
            new JsonObject { ["serial_number"] = "AB-1234", ["flow_rate"] = 12.5, ["duty"] = "Duty" }), Ct));
        await Read<AssetResponse>(await http.PostAsJsonAsync("/assets", new CreateAssetRequest(type.TypeId, "Pump south", null, other, "", null,
            new JsonObject { ["serial_number"] = "CD-5678" }), Ct));

        var csv = await http.GetAsync($"/assets/export?typeId={type.TypeId}", Ct);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        Assert.StartsWith("assets-", csv.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var lines = (await csv.Content.ReadAsStringAsync(Ct)).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Tag,Name,Type,Status,Site,Location,Parent,Last serviced (UTC),Created (UTC),Updated (UTC),Retired (UTC),Serial number,Flow rate,Duty,Installed on,Feeds", lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("PMP-000001,\"Pump, north\",Pump,In service,Plant A,Bay 1,", lines[1]);
        Assert.EndsWith(",AB-1234,12.5,Duty,,", lines[1]);

        // Someone who can only see Plant B gets only its assets.
        var scoped = api.Client(TestUser.Member(client, "Bea", "assets.read", "reports.view") with { Sites = [other] });
        var mine = (await (await scoped.GetAsync("/assets/export", Ct)).Content.ReadAsStringAsync(Ct)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, mine.Length);
        Assert.StartsWith("PMP-000002,Pump south", mine[1]);

        var xlsx = await http.GetAsync($"/assets/export?format=xlsx&siteId={site}", Ct);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", xlsx.Content.Headers.ContentType!.MediaType);
        using (var zip = new ZipArchive(await xlsx.Content.ReadAsStreamAsync(Ct)))
        {
            var sheet = await new StreamReader(zip.Entries.First(e => e.FullName.Contains("sheet1")).Open()).ReadToEndAsync(Ct);
            var strings = zip.GetEntry("xl/sharedStrings.xml") is { } ss ? await new StreamReader(ss.Open()).ReadToEndAsync(Ct) : sheet;
            Assert.Contains("Pump, north", strings + sheet);
            Assert.DoesNotContain("Pump south", strings + sheet);
        }

        Assert.Equal("Choose csv or xlsx.", (await FieldErrors(await http.GetAsync("/assets/export?format=pdf", Ct)))["format"][0]);
        var noReports = api.Client(TestUser.Member(client, "Ann", "assets.read"));
        Assert.Contains("View reports", await Problem(await noReports.GetAsync("/assets/export", Ct), HttpStatusCode.Forbidden));
    }
}
