using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inventra.BuildingBlocks.Auth;
using Inventra.Contracts.Assets;
using Inventra.Contracts.Inventory;
using Inventra.Contracts.Shared;
using Inventra.Contracts.WorkOrders;
using Inventra.Integration.Api;
using Inventra.Integration.Domain;
using Inventra.Integration.Messaging;
using Inventra.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Inventra.Testing.ServiceApi<Program>;

namespace Inventra.Integration.Tests;

public sealed class ApiKeyTests(IntegrationApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpResponseMessage> ResolveAsync(string key) => await api.Client(null).PostAsJsonAsync("/internal/api-keys/resolve", new { key }, Ct);

    [Fact]
    public async Task A_key_is_shown_once_resolves_to_its_scopes_and_stops_working_when_rotated_or_revoked()
    {
        var client = Guid.NewGuid();
        var site = Guid.NewGuid();
        var admin = api.Client(TestUser.Member(client, "Ada Admin", IntegrationApi.Admin));
        var made = await Read<ApiKeySecretResponse>(await admin.PostAsJsonAsync("/api-keys",
            new { name = "ERP sync", scopes = new[] { "assets.read", "assets.write" }, siteIds = new[] { site } }, Ct));
        Assert.StartsWith($"ik_{client:N}_", made.Key);
        Assert.Equal(("ERP sync", "active", made.Key[^4..]), (made.ApiKey.Name, made.ApiKey.Status, made.ApiKey.Hint));
        var listed = Assert.Single(await Read<List<ApiKeyResponse>>(await admin.GetAsync("/api-keys", Ct)));
        Assert.DoesNotContain(made.Key, JsonSerializer.Serialize(listed));

        var info = await Read<ApiKeyInfo>(await ResolveAsync(made.Key));
        Assert.Equal((client, "ERP sync", site), (info.ClientId, info.Name, info.SiteIds.Single()));
        Assert.Equal(["assets.read", "assets.write"], info.Scopes);
        Assert.NotNull((await Read<List<ApiKeyResponse>>(await admin.GetAsync("/api-keys", Ct))).Single().LastUsedAt);

        var rotated = await Read<ApiKeySecretResponse>(await admin.PostAsync($"/api-keys/{made.ApiKey.Id}/rotate", null, Ct));
        Assert.NotEqual(made.Key, rotated.Key);
        Assert.Equal(HttpStatusCode.NotFound, (await ResolveAsync(made.Key)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ResolveAsync(rotated.Key)).StatusCode);

        var revoked = await Read<ApiKeyResponse>(await admin.PostAsync($"/api-keys/{made.ApiKey.Id}/revoke", null, Ct));
        Assert.Equal(("revoked", "Ada Admin"), (revoked.Status, revoked.RevokedByName));
        Assert.Equal(HttpStatusCode.NotFound, (await ResolveAsync(rotated.Key)).StatusCode);
        Assert.Contains("is revoked", await Problem(await admin.PostAsync($"/api-keys/{made.ApiKey.Id}/rotate", null, Ct), HttpStatusCode.Conflict));

        foreach (var junk in new[] { "", "nonsense", $"ik_{client:N}_short", $"ik_{Guid.NewGuid():N}_{new string('x', 40)}", rotated.Key + "x" })
            Assert.Equal(HttpStatusCode.NotFound, (await ResolveAsync(junk)).StatusCode);

        foreach (var action in new[] { "api_key.created", "api_key.rotated", "api_key.revoked" })
            await api.Events.WaitForAsync<ClientActivityRecorded>(e => e.ClientId == client && e.Action == action);
        Assert.DoesNotContain(api.Events.All<ClientActivityRecorded>(), e => e.Details.Contains(made.Key) || e.Details.Contains(rotated.Key));
    }

    [Fact]
    public async Task Keys_carry_only_allowed_scopes_the_maker_holds_and_expire()
    {
        var client = Guid.NewGuid();
        var site = Guid.NewGuid();
        var admin = api.Client(TestUser.Member(client, "Ada Admin", IntegrationApi.Admin));
        var errors = await FieldErrors(await admin.PostAsJsonAsync("/api-keys",
            new { name = "", scopes = new[] { "users.manage", "inventory.manage", "flying" }, expiresAt = DateTimeOffset.UtcNow.AddDays(-1) }, Ct));
        Assert.StartsWith("Name the key", errors["name"][0]);
        Assert.Contains(errors["scopes"], m => m.Contains("people, roles, settings and keys are managed by people"));
        Assert.Contains(errors["scopes"], m => m.Contains("because you don't have it yourself"));
        Assert.Contains(errors["scopes"], m => m.Contains("\"flying\" isn't a permission"));
        Assert.StartsWith("Choose an expiry date in the future", errors["expiresAt"][0]);

        var scoped = api.Client(TestUser.Member(client, "Sam Sitekeeper", ["integrations.manage", "assets.read"]) with { Sites = [site] });
        Assert.StartsWith("Choose the sites", (await FieldErrors(await scoped.PostAsJsonAsync("/api-keys", new { name = "x", scopes = new[] { "assets.read" } }, Ct)))["siteIds"][0]);
        Assert.StartsWith("Choose only sites", (await FieldErrors(await scoped.PostAsJsonAsync("/api-keys",
            new { name = "x", scopes = new[] { "assets.read" }, siteIds = new[] { Guid.NewGuid() } }, Ct)))["siteIds"][0]);

        var scopes = await Read<List<ScopeOption>>(await admin.GetAsync("/api-keys/scopes", Ct));
        Assert.DoesNotContain(scopes, s => s.Key == "users.manage" || s.Key == "integrations.manage");
        Assert.Contains(scopes, s => s.Key == "assets.read" && s.Label == "View assets");

        var soon = await Read<ApiKeySecretResponse>(await admin.PostAsJsonAsync("/api-keys",
            new { name = "Soon", scopes = new[] { "assets.read" }, expiresAt = DateTimeOffset.UtcNow.AddSeconds(2) }, Ct));
        Assert.Equal(HttpStatusCode.OK, (await ResolveAsync(soon.Key)).StatusCode);
        await Task.Delay(2500, Ct);
        Assert.Equal(HttpStatusCode.NotFound, (await ResolveAsync(soon.Key)).StatusCode);
        Assert.Equal("expired", (await Read<List<ApiKeyResponse>>(await admin.GetAsync("/api-keys", Ct))).Single(k => k.Id == soon.ApiKey.Id).Status);

        var nobody = api.Client(TestUser.Member(client, "No Admin", "assets.read"));
        Assert.Contains("Integrations and API keys", await Problem(await nobody.GetAsync("/api-keys", Ct), HttpStatusCode.Forbidden));
    }
}

public sealed class WebhookTests(IntegrationApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<DeliveryResponse>> UntilAsync(HttpClient http, Guid hook, Func<List<DeliveryResponse>, bool> done)
    {
        for (var i = 0; ; i++)
        {
            var items = (await Read<DeliveryPage>(await http.GetAsync($"/webhooks/{hook}/deliveries", Ct))).Items.ToList();
            if (done(items) || i > 150) return items;
            await Task.Delay(200, Ct);
        }
    }

    [Fact]
    public async Task Subscribed_events_are_delivered_signed_and_backfills_send_nothing()
    {
        var client = Guid.NewGuid();
        var admin = api.Client(TestUser.Member(client, "Ada Admin", IntegrationApi.Admin));
        var errors = await FieldErrors(await admin.PostAsJsonAsync("/webhooks", new { url = "http://example.com/hook", events = new[] { "asset.exploded" } }, Ct));
        Assert.StartsWith("Use an https:// URL", errors["url"][0]);
        Assert.StartsWith("\"asset.exploded\" isn't an event", errors["events"][0]);
        foreach (var inside in new[] { "https://localhost/x", "https://10.1.2.3/x", "https://192.168.0.5/x", "https://169.254.169.254/latest" })
            Assert.StartsWith("Use a public address", (await FieldErrors(await admin.PostAsJsonAsync("/webhooks", new { url = inside, events = new[] { "asset.created" } }, Ct)))["url"][0]);

        var url = $"https://hooks.example.com/{Guid.NewGuid():N}";
        var made = await Read<WebhookSecretResponse>(await admin.PostAsJsonAsync("/webhooks",
            new { name = "ERP", url, events = new[] { "asset.created", "workorder.status_changed", "purchase_request.*" } }, Ct));
        Assert.StartsWith("whsec_", made.Secret);

        var asset = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        await api.DeliverAsync(new AssetChanged(client, asset, "PMP-000001", "Pump", Guid.NewGuid(), null, false, at, "Pump", "", "", "created"));
        await api.DeliverAsync(new AssetChanged(client, asset, "PMP-000001", "Pump", Guid.NewGuid(), null, false, at, "Pump", "", "", ""));        // a backfill
        await api.DeliverAsync(new AssetChanged(client, asset, "PMP-000001", "Pump 2", Guid.NewGuid(), null, false, at, "Pump", "", "", "updated")); // not subscribed
        var wo = Guid.NewGuid();
        await api.DeliverAsync(new WorkOrderStatusChanged(client, wo, "WO-000001", asset, "approved", "approved", "x", at));                             // an edit
        await api.DeliverAsync(new WorkOrderStatusChanged(client, wo, "WO-000001", asset, "approved", "assigned", "x", at));
        await api.DeliverAsync(new PurchaseRequestChanged(client, Guid.NewGuid(), "PR-000001", Guid.NewGuid(), "approved", 90m, "Ann", at));
        await api.DeliverAsync(new StockLow(client, Guid.NewGuid(), "Main", Guid.NewGuid(), Guid.NewGuid(), "BRG", "Bearing", "each", 1, 4, 10, DateOnly.FromDateTime(at.UtcDateTime), at)); // not subscribed

        var log = await UntilAsync(admin, made.Webhook.Id, l => l.Count == 3 && l.All(d => d.Status == DeliveryStatus.Succeeded));
        Assert.Equal(["asset.created", "purchase_request.approved", "workorder.status_changed"], log.Select(d => d.Event).Order());
        Assert.All(log, d => Assert.Equal((DeliveryStatus.Succeeded, 1, 200), (d.Status, d.Attempts, d.LastStatusCode!.Value)));

        var sent = api.Receiver.All.Where(r => r.Url == url).ToList();
        Assert.Equal(3, sent.Count);
        var created = sent.Single(r => r.Event == "asset.created");
        using var body = JsonDocument.Parse(created.Body);
        Assert.Equal(("asset.created", created.DeliveryId.ToString(), client.ToString(), "PMP-000001"),
            (body.RootElement.GetProperty("event").GetString(), body.RootElement.GetProperty("id").GetString(), body.RootElement.GetProperty("clientId").GetString(),
                body.RootElement.GetProperty("data").GetProperty("tag").GetString()));
        Assert.Equal(made.Secret, created.Secret);
        Assert.Matches("^t=1[0-9]{9},v1=[0-9a-f]{64}$", WebhookSignature.Header(created.Secret, 1_700_000_000, created.Body));

        var ping = await Read<DeliveryResponse>(await admin.PostAsync($"/webhooks/{made.Webhook.Id}/ping", null, Ct));
        Assert.Equal("ping", ping.Event);
        var again = await Read<DeliveryResponse>(await admin.PostAsync($"/webhooks/{made.Webhook.Id}/deliveries/{log[0].Id}/resend", null, Ct));
        Assert.Equal((log[0].Payload, log[0].Id), (again.Payload, again.ResendOf!.Value));
        await UntilAsync(admin, made.Webhook.Id, l => l.Count == 5 && l.All(d => d.Status == DeliveryStatus.Succeeded));
        Assert.Contains(api.Events.All<ClientActivityRecorded>(), e => e.ClientId == client && e.Action == "webhook.created" && !e.Details.Contains(made.Secret));
    }

    [Fact]
    public async Task Failed_deliveries_are_retried_then_given_up_and_repeated_failures_turn_the_webhook_off()
    {
        var client = Guid.NewGuid();
        var admin = api.Client(TestUser.Member(client, "Ada Admin", IntegrationApi.Admin));
        var url = $"https://down.example.com/{Guid.NewGuid():N}";
        api.Receiver.Answer(url, 500);
        var hook = (await Read<WebhookSecretResponse>(await admin.PostAsJsonAsync("/webhooks", new { url, events = new[] { "workorder.completed" } }, Ct))).Webhook;

        for (var i = 0; i < WebhookSubscription.DisableAfter; i++)
            await api.DeliverAsync(new WorkOrderCompleted(client, Guid.NewGuid(), $"WO-00000{i}", Guid.NewGuid(), "Fix", DateTimeOffset.UtcNow, "Tess", 10, []));
        var log = await UntilAsync(admin, hook.Id, l => l.Count == WebhookSubscription.DisableAfter && l.All(d => d.Status == DeliveryStatus.Failed));
        Assert.All(log, d => Assert.Equal((DeliveryStatus.Failed, 3, 500), (d.Status, d.Attempts, d.LastStatusCode!.Value))); // first try + 2 retries

        var off = (await Read<List<WebhookResponse>>(await admin.GetAsync("/webhooks", Ct))).Single();
        Assert.False(off.Active);
        var one = await Read<WebhookResponse>(await admin.GetAsync($"/webhooks/{hook.Id}", Ct));
        Assert.Equal((off.Id, off.Active, off.DisabledReason), (one.Id, one.Active, one.DisabledReason));
        Assert.Equal(off.Events, one.Events);
        Assert.Equal("Turned off after 5 deliveries in a row failed (last: HTTP 500). Check that the endpoint answers 2xx, then turn the webhook back on.", off.DisabledReason);
        Assert.Contains("is off", await Problem(await admin.PostAsync($"/webhooks/{hook.Id}/ping", null, Ct), HttpStatusCode.Conflict));
        await api.Events.WaitForAsync<ClientActivityRecorded>(e => e.ClientId == client && e.Action == "webhook.disabled");

        api.Receiver.Answer(url, 204);
        var on = await Read<WebhookResponse>(await admin.PutAsJsonAsync($"/webhooks/{hook.Id}", new { url, events = new[] { "workorder.*" }, active = true }, Ct));
        Assert.Equal((true, null, 0), (on.Active, on.DisabledReason, on.ConsecutiveFailures));
        await admin.PostAsync($"/webhooks/{hook.Id}/ping", null, Ct);
        await UntilAsync(admin, hook.Id, l => l.Any(d => d.Event == "ping" && d.Status == DeliveryStatus.Succeeded));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/webhooks/{hook.Id}", Ct)).StatusCode);
        Assert.Empty(await Read<List<WebhookResponse>>(await admin.GetAsync("/webhooks", Ct)));
        Assert.Contains("No webhook has this id", await Problem(await admin.GetAsync($"/webhooks/{hook.Id}", Ct), HttpStatusCode.NotFound));
    }
}

public sealed class ContractTests(IntegrationApi api)
{
    [Fact]
    public async Task The_contract_matches_and_the_model_has_no_pending_changes()
    {
        await api.AssertContractAsync("integration");
        await using var scope = api.Services.CreateAsyncScope();
        Assert.False(scope.ServiceProvider.GetRequiredService<Data.IntegrationDbContext>().Database.HasPendingModelChanges());
    }

    [Fact]
    public Task Every_table_has_a_forced_tenant_policy() => api.AssertRowSecurityAsync(Data.IntegrationDbContext.TenantTables);
}
