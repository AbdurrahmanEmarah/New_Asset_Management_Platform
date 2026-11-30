using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Inventra.Assets.Api;
using Inventra.Contracts.Shared;
using Inventra.Testing;
using static Inventra.Testing.ServiceApi<Program>;

namespace Inventra.Assets.Tests;

/// <summary>"Authorization: ApiKey …" through the real scheme and the client gate: scopes act as permissions, sites as scope.</summary>
public sealed class ApiKeyTests(AssetsApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_api_key_acts_with_its_scopes_at_its_sites_and_is_audited_as_api_key()
    {
        var client = await api.ClientAsync();
        var site = await api.SiteAsync(client, "Plant A");
        var other = await api.SiteAsync(client, "Plant B");
        var type = await api.PumpTypeAsync(client);
        var manager = api.Client(TestUser.Member(client, "Max Manager", "assets.read", "assets.write"));
        var far = await Read<AssetResponse>(await manager.PostAsJsonAsync("/assets",
            new CreateAssetRequest(type.TypeId, "Far pump", null, other, "", null, new JsonObject { ["serial_number"] = "ZZ-0001" }), Ct));

        var readOnly = api.KeyClient(api.ApiKeys.Add(client, "BI export", ["assets.read"], [site]));
        Assert.Empty((await Read<AssetPage>(await readOnly.GetAsync("/assets", Ct))).Items); // the asset is at Plant B
        await Problem(await readOnly.GetAsync($"/assets/{far.Id}", Ct), HttpStatusCode.NotFound);
        Assert.Contains("Create and edit assets", await Problem(await readOnly.PostAsJsonAsync("/assets",
            new CreateAssetRequest(type.TypeId, "Pump", null, site, "", null, new JsonObject { ["serial_number"] = "AB-1234" }), Ct), HttpStatusCode.Forbidden));

        var writerKey = api.ApiKeys.Add(client, "ERP sync", ["assets.read", "assets.write"], [site]);
        var writer = api.KeyClient(writerKey);
        var made = await Read<AssetResponse>(await writer.PostAsJsonAsync("/assets",
            new CreateAssetRequest(type.TypeId, "ERP pump", null, site, "", null, new JsonObject { ["serial_number"] = "AB-1234" }), Ct));
        var audit = await api.Events.WaitForAsync<ClientActivityRecorded>(e => e.TargetId == made.Id && e.Action == "asset.created");
        Assert.Equal(("api_key", "API key ERP sync"), (audit.ActorKind, audit.ActorName));
        Assert.StartsWith("apikey:", audit.ActorId);

        api.ApiKeys.Revoke(writerKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await writer.GetAsync("/assets", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.KeyClient("ik_nonsense").GetAsync("/assets", Ct)).StatusCode);
        var otherCompany = api.KeyClient(api.ApiKeys.Add(Guid.NewGuid(), "Other Co", ["assets.read"]));
        await Problem(await otherCompany.GetAsync($"/assets/{made.Id}", Ct), HttpStatusCode.NotFound);
    }
}
