using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Inventra.EndToEnd.Tests;

/// <summary>Milestone 07: asset import, API keys, webhooks, the platform console and client branding.</summary>
public sealed class IntegrationAdminTests(PlatformStack stack) : AccessTest(stack)
{
    // A real 1×1 PNG (logos are checked by their first bytes).
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private sealed record Works(string Company, IPage Owner, string ClientId, string SiteA, string SiteB, string CodeA, string TypeId);

    [Fact]
    public async Task An_import_previews_problems_refuses_to_commit_them_then_creates_the_fixed_rows()
    {
        var w = await WorksAsync("Imp");
        var owner = w.Owner;
        var header = await TemplateHeaderAsync(owner, w.TypeId);
        var id = Guid.NewGuid().ToString("N")[..4];

        await owner.GotoAsync($"{Stack.ClientUrl}/assets/import");
        await Expect(owner.GetByRole(AriaRole.Heading, new() { Name = "Import assets", Level = 1 })).ToBeVisibleAsync();
        await owner.GetByRole(AriaRole.Combobox, new() { Name = "Asset type" }).SelectOptionAsync(new SelectOptionValue { Label = "Pump" });

        // One good row and one whose site doesn't exist.
        var bad = Csv(header, new[] { ($"Pump good {id}", w.CodeA), ($"Pump bad {id}", "XY") });
        await owner.GetByLabel("File", new() { Exact = true }).SetInputFilesAsync(new FilePayload { Name = "pumps.csv", MimeType = "text/csv", Buffer = bad });
        await owner.GetByRole(AriaRole.Button, new() { Name = "Upload and check" }).ClickAsync();
        var preview = owner.GetByRole(AriaRole.Region, new() { Name = "Preview" });
        await Expect(preview.GetByText("No site is called \"XY\". Use a site's name or code.").First).ToBeVisibleAsync();
        var commit = preview.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^(Import|Commit|Create)") });
        await Expect(commit).ToHaveAttributeAsync("aria-disabled", "true");
        Assert.False(string.IsNullOrWhiteSpace(await commit.GetAttributeAsync("title")));

        // Fix the file and commit: both rows become assets.
        await preview.GetByRole(AriaRole.Button, new() { Name = "Choose another file" }).ClickAsync();
        await owner.GetByRole(AriaRole.Combobox, new() { Name = "Asset type" }).SelectOptionAsync(new SelectOptionValue { Label = "Pump" });
        var good = Csv(header, new[] { ($"Pump good {id}", w.CodeA), ($"Pump fixed {id}", w.CodeA) });
        await owner.GetByLabel("File", new() { Exact = true }).SetInputFilesAsync(new FilePayload { Name = "pumps.csv", MimeType = "text/csv", Buffer = good });
        await owner.GetByRole(AriaRole.Button, new() { Name = "Upload and check" }).ClickAsync();
        await Expect(commit).Not.ToHaveAttributeAsync("aria-disabled", "true");
        await commit.ClickAsync();
        await Expect(owner.GetByRole(AriaRole.Region, new() { Name = "Import finished" })).ToBeVisibleAsync();

        var register = (await ApiAsync(owner, "GET", $"/api/assets/assets?search={Uri.EscapeDataString(id)}")).Body.GetRawText();
        Assert.Contains($"Pump good {id}", register, StringComparison.Ordinal);
        Assert.Contains($"Pump fixed {id}", register, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_import_that_would_pass_the_plans_asset_limit_is_refused()
    {
        var w = await WorksAsync("ImpLimit");
        var header = await TemplateHeaderAsync(w.Owner, w.TypeId);
        // Trial allows 500: make 499, then import 2.
        var made = await w.Owner.EvaluateAsync<int>(
            """
            async ([url, typeId, siteId]) => {
              const key = Object.keys(sessionStorage).find(k => k.startsWith('oidc.user:'));
              const token = JSON.parse(sessionStorage.getItem(key)).access_token;
              const headers = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };
              let made = 0;
              for (let i = 0; i < 499; i++) {
                const r = await fetch(url, { method: 'POST', headers, body: JSON.stringify({ typeId, siteId, name: `Filler ${i}`, statusKey: null, location: null, parentId: null, values: {} }) });
                if (r.status !== 201) break;
                made++;
              }
              return made;
            }
            """,
            new object[] { $"{Stack.GatewayUrl}/api/assets/assets", w.TypeId, w.SiteA });
        Assert.Equal(499, made);

        var upload = await UploadAsync(w.Owner, "/api/assets/imports", "file", "two.csv", "text/csv",
            Csv(header, new[] { ("Over 1", w.CodeA), ("Over 2", w.CodeA) }), new Dictionary<string, string> { ["typeId"] = w.TypeId });
        Assert.True(upload.Status is 200 or 201, $"Uploading answered {upload.Status}: {upload.Body}");
        var importId = upload.Body.GetProperty("id").GetString();
        var commit = await ApiAsync(w.Owner, "POST", $"/api/assets/imports/{importId}/commit");
        Assert.True(commit.Status == 409, $"Committing past the limit answered {commit.Status}: {commit.Body}");
        Assert.Contains("500", commit.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_API_key_reads_its_sites_only_cant_write_or_touch_Access_and_stops_when_revoked()
    {
        var w = await WorksAsync("Key");
        var assetA = await AssetAsync(w, w.SiteA, "Pump at A");
        var assetB = await AssetAsync(w, w.SiteB, "Pump at B");

        var created = await ApiAsync(w.Owner, "POST", "/api/integration/api-keys",
            new { name = "ERP reader", scopes = new[] { "assets.read" }, siteIds = new[] { w.SiteA }, expiresAt = (string?)null });
        Assert.True(created.Status == 201, $"Making the key answered {created.Status}: {created.Body}");
        var secret = created.Body.GetProperty("key").GetString()!;
        Assert.StartsWith("ik_", secret);
        var keyId = created.Body.GetProperty("apiKey").GetProperty("id").GetString();
        // Shown once: the list has only a hint.
        Assert.DoesNotContain(secret, (await ApiAsync(w.Owner, "GET", "/api/integration/api-keys")).Body.GetRawText(), StringComparison.Ordinal);

        using var http = KeyClient(secret);
        var list = await http.GetAsync("/api/assets/assets", TestContext.Current.CancellationToken);
        var body = await list.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True((int)list.StatusCode == 200, $"Reading with the key answered {(int)list.StatusCode}: {body}");
        Assert.Contains(assetA, body, StringComparison.Ordinal);
        Assert.DoesNotContain(assetB, body, StringComparison.Ordinal);

        var write = await http.PostAsync("/api/assets/assets", Json(new { typeId = w.TypeId, name = "By key", statusKey = (string?)null, siteId = w.SiteA, location = (string?)null, parentId = (string?)null, values = new { } }), TestContext.Current.CancellationToken);
        var writeBody = await write.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True((int)write.StatusCode == 403, $"A write with a read key answered {(int)write.StatusCode}: {writeBody}");
        Assert.Contains("\"detail\"", writeBody, StringComparison.Ordinal);

        var access = await http.GetAsync("/api/access/users", TestContext.Current.CancellationToken);
        Assert.True((int)access.StatusCode is 401 or 403, $"Access answered {(int)access.StatusCode} to a key");

        // The key's own changes are audited under its name: a second key that may write makes an asset.
        var writer = await ApiAsync(w.Owner, "POST", "/api/integration/api-keys",
            new { name = "ERP writer", scopes = new[] { "assets.read", "assets.write" }, siteIds = new[] { w.SiteA }, expiresAt = (string?)null });
        Assert.True(writer.Status == 201, $"Making the writer key answered {writer.Status}: {writer.Body}");
        using (var writeHttp = KeyClient(writer.Body.GetProperty("key").GetString()!))
        {
            var made = await writeHttp.PostAsync("/api/assets/assets", Json(new { typeId = w.TypeId, name = "Made by ERP", statusKey = (string?)null, siteId = w.SiteA, location = (string?)null, parentId = (string?)null, values = new { } }), TestContext.Current.CancellationToken);
            Assert.True((int)made.StatusCode == 201, $"Creating with the writer key answered {(int)made.StatusCode}: {await made.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        }
        await UntilAsync(async () => (await ApiAsync(w.Owner, "GET", "/audit?action=asset.")).Body.GetRawText().Contains("API key ERP writer", StringComparison.Ordinal),
            "The audit log never showed actor \"API key ERP writer\".");

        // Revoked: refused within the 30-second cache.
        Assert.Equal(200, (await ApiAsync(w.Owner, "POST", $"/api/integration/api-keys/{keyId}/revoke")).Status);
        await UntilAsync(async () => (int)(await http.GetAsync("/api/assets/assets", TestContext.Current.CancellationToken)).StatusCode is 401 or 403,
            "The revoked key still worked after 40 seconds.", seconds: 40);
    }

    [Fact]
    public async Task A_webhook_records_failed_deliveries_and_resend_adds_one()
    {
        var w = await WorksAsync("Hook");

        // Private addresses are refused when saving.
        var privateUrl = await ApiAsync(w.Owner, "POST", "/api/integration/webhooks", new { name = "Local", url = "https://10.0.0.5/hook", events = new[] { "asset.created" }, active = true });
        Assert.True(privateUrl.Status == 400, $"A private URL answered {privateUrl.Status}: {privateUrl.Body}");

        var hook = await ApiAsync(w.Owner, "POST", "/api/integration/webhooks",
            new { name = "Unreachable", url = "https://unreachable.inventra-e2e.invalid/hook", events = new[] { "asset.created" }, active = true });
        if (hook.Status == 400)
        {
            // A name that can't resolve may be refused at save; use a public, real host that won't accept the post.
            hook = await ApiAsync(w.Owner, "POST", "/api/integration/webhooks",
                new { name = "Unreachable", url = "https://example.com/inventra-e2e-hook", events = new[] { "asset.created" }, active = true });
        }
        Assert.True(hook.Status == 201, $"Making the webhook answered {hook.Status}: {hook.Body}");
        var secret = hook.Body.GetProperty("secret").GetString()!;
        Assert.StartsWith("whsec_", secret);
        var hookId = hook.Body.GetProperty("webhook").GetProperty("id").GetString();
        Assert.DoesNotContain(secret, (await ApiAsync(w.Owner, "GET", $"/api/integration/webhooks/{hookId}")).Body.GetRawText(), StringComparison.Ordinal);

        await AssetAsync(w, w.SiteA, "Pump for the hook");
        JsonElement delivery = default;
        await UntilAsync(async () =>
        {
            var page = (await ApiAsync(w.Owner, "GET", $"/api/integration/webhooks/{hookId}/deliveries")).Body;
            var first = page.GetProperty("items").EnumerateArray().FirstOrDefault(d => d.GetProperty("event").GetString() == "asset.created");
            if (first.ValueKind == JsonValueKind.Undefined || first.GetProperty("attempts").GetInt32() < 1) return false;
            delivery = first;
            return true;
        }, "No asset.created delivery with an attempt appeared within 40 seconds.", seconds: 40);
        Assert.Contains(delivery.GetProperty("status").GetString(), new[] { "pending", "failed", "retrying" });

        var resend = await ApiAsync(w.Owner, "POST", $"/api/integration/webhooks/{hookId}/deliveries/{delivery.GetProperty("id").GetString()}/resend");
        Assert.True(resend.Status is 200 or 201 or 202, $"Resend answered {resend.Status}: {resend.Body}");
        await UntilAsync(async () => (await ApiAsync(w.Owner, "GET", $"/api/integration/webhooks/{hookId}/deliveries")).Body.GetProperty("total").GetInt32() >= 2,
            "Resend didn't add a delivery.");
    }

    [Fact]
    public async Task The_console_shows_health_to_owner_and_support_but_not_billing_and_invoices_lock_once_sent()
    {
        var w = await WorksAsync("Ops");
        await Page.GetByRole(AriaRole.Link, new() { Name = "Health & jobs" }).ClickAsync();
        var services = Page.GetByRole(AriaRole.Region, new() { Name = "Services" });
        foreach (var name in new[] { "access", "assets", "inventory", "integration" })
        {
            await Expect(services.GetByRole(AriaRole.Row).Filter(new() { HasText = name }).First).ToBeVisibleAsync(new() { Timeout = 30_000 });
        }

        var support = await NewPageAsync();
        await SignInAsync(support, StaffAccount.Support);
        await Expect(support.GetByRole(AriaRole.Link, new() { Name = "Health & jobs" })).ToBeVisibleAsync();
        Assert.Equal(200, (await ApiAsync(support, "GET", "/api/tenancy/platform/health")).Status);

        var billing = await NewPageAsync();
        await SignInAsync(billing, StaffAccount.Billing);
        await Expect(billing.GetByRole(AriaRole.Link, new() { Name = "Billing" })).ToBeVisibleAsync();
        await Expect(billing.GetByRole(AriaRole.Link, new() { Name = "Health & jobs" })).ToHaveCountAsync(0);
        Assert.Equal(403, (await ApiAsync(billing, "GET", "/api/tenancy/platform/health")).Status);

        // An invoice: draft → sent (then locked) → paid.
        var number = $"INV-E2E-{Guid.NewGuid().ToString("N")[..6]}";
        var start = DateTime.UtcNow.ToString("yyyy-MM-01", CultureInfo.InvariantCulture);
        var invoice = new { clientId = w.ClientId, number, periodStart = start, periodEnd = start, amount = 99.5m, currency = "EUR", dueOn = (string?)null, note = "E2E" };
        var draft = await ApiAsync(billing, "POST", "/api/tenancy/invoices", invoice);
        Assert.True(draft.Status == 201, $"The draft answered {draft.Status}: {draft.Body}");
        var invoiceId = draft.Body.GetProperty("id").GetString();
        Assert.Equal("sent", (await ApiAsync(billing, "POST", $"/api/tenancy/invoices/{invoiceId}/send")).Body.GetProperty("status").GetString());
        var edit = await ApiAsync(billing, "PUT", $"/api/tenancy/invoices/{invoiceId}", invoice with { });
        Assert.True(edit.Status == 409, $"Editing a sent invoice answered {edit.Status}: {edit.Body}");
        Assert.False(string.IsNullOrWhiteSpace(edit.Detail));
        var paid = await ApiAsync(billing, "POST", $"/api/tenancy/invoices/{invoiceId}/mark-paid", new { paidAt = (string?)null, reference = "BANK-42" });
        Assert.True(paid.Status == 200, $"Marking paid answered {paid.Status}: {paid.Body}");
        Assert.Equal("paid", paid.Body.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Announcements_reach_the_right_clients_only_once_they_start_and_can_be_dismissed()
    {
        var a = await WorksAsync("AnnA");
        var (_, ownerB) = await JoinedClientAsync("AnnB");
        var clientB = (await ApiAsync(ownerB, "GET", "/me")).Body.GetProperty("company").GetProperty("id").GetString();
        var id = Guid.NewGuid().ToString("N")[..6];

        await AnnounceAsync($"Maintenance window {id}", null, null);
        await AnnounceAsync($"Only for B {id}", new[] { clientB! }, null);
        await AnnounceAsync($"Next week {id}", null, DateTime.UtcNow.AddDays(7));

        await a.Owner.GotoAsync($"{Stack.ClientUrl}/dashboard");
        var banner = a.Owner.GetByRole(AriaRole.Region, new() { Name = "Announcements" });
        await Expect(banner.GetByText($"Maintenance window {id}")).ToBeVisibleAsync();
        await Expect(banner.GetByText($"Only for B {id}")).ToHaveCountAsync(0);
        await Expect(banner.GetByText($"Next week {id}")).ToHaveCountAsync(0);
        await banner.GetByRole(AriaRole.Button, new() { Name = $"Dismiss: Maintenance window {id}" }).ClickAsync();
        await Expect(a.Owner.GetByText($"Maintenance window {id}")).ToHaveCountAsync(0);

        await ownerB.GotoAsync($"{Stack.ClientUrl}/dashboard");
        await Expect(ownerB.GetByRole(AriaRole.Region, new() { Name = "Announcements" }).GetByText($"Only for B {id}")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task The_Owner_brands_the_workspace_an_Admin_only_reads_it_and_SVG_is_refused()
    {
        var w = await WorksAsync("Brand");
        var owner = w.Owner;
        var name = $"Acme Pumps {Guid.NewGuid().ToString("N")[..4]}";

        await GoToSettingsAsync(owner, "company", "Company profile");
        await owner.GetByLabel("Display name").FillAsync(name);
        await owner.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Save prof") }).ClickAsync();
        await owner.Locator("input[type=file]").SetInputFilesAsync(new FilePayload { Name = "logo.png", MimeType = "image/png", Buffer = Png });
        var upload = owner.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Upload") });
        await Expect(upload).Not.ToHaveAttributeAsync("aria-disabled", "true");
        await upload.ClickAsync();

        // Documents keeps the logo; Access learns its revision by event.
        await UntilAsync(async () => (await ApiAsync(owner, "GET", "/api/documents/branding/logo")).Status == 200,
            "Documents never served the uploaded logo.");
        await UntilAsync(async () => (await ApiAsync(owner, "GET", "/branding")).Body.GetRawText().Contains("logoUrl\":\"", StringComparison.Ordinal),
            "Access never learned the logo's revision (no logoUrl in /branding).");

        // Top bar: the display name and the logo (after Documents tells Access the new revision).
        await ReloadUntilAsync(owner, $"{Stack.ClientUrl}/dashboard", owner.Locator("img.topbar-logo"));
        await Expect(owner.GetByRole(AriaRole.Banner).GetByText(name)).ToBeVisibleAsync();

        var svg = await UploadAsync(owner, "/api/documents/branding/logo", "file", "logo.svg", "image/svg+xml",
            Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"), null, "PUT");
        Assert.True(svg.Status is 400 or 415, $"An SVG logo answered {svg.Status}: {svg.Body}");

        // An Admin sees the profile but can't change it.
        var admin = await MemberAsync(owner, w.Company, "Ada Admin", "Admin", $"Site A {w.CodeA}");
        await GoToSettingsAsync(admin, "company", "Company profile");
        var save = admin.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Save prof") });
        await Expect(save).ToHaveAttributeAsync("aria-disabled", "true");
        Assert.Equal(403, (await ApiAsync(admin, "PUT", "/branding", new { displayName = "Hijacked", defaultTheme = "dark" })).Status);
    }

    // ---------- helpers ----------

    private async Task<Works> WorksAsync(string prefix)
    {
        var (company, owner) = await JoinedClientAsync(prefix);
        var id = Guid.NewGuid().ToString("N")[..4].ToUpperInvariant();
        var codeA = $"A{id}";
        var siteA = await IdOfAsync(owner, "POST", "/sites", new { name = $"Site A {codeA}", code = codeA, isActive = true });
        var siteB = await IdOfAsync(owner, "POST", "/sites", new { name = $"Site B {id}", code = $"B{id}", isActive = true });
        var typeId = await IdOfAsync(owner, "POST", "/api/catalog/types/from-template", new { templateKey = "pump", name = "Pump", tagPrefix = "PMP" });
        var clientId = (await ApiAsync(owner, "GET", "/me")).Body.GetProperty("company").GetProperty("id").GetString()!;
        return new Works(company, owner, clientId, siteA, siteB, codeA, typeId);
    }

    private async Task<string> AssetAsync(Works w, string siteId, string name)
    {
        var asset = await UntilLoadedAsync(w.Owner, "POST", "/api/assets/assets",
            new { typeId = w.TypeId, name, statusKey = (string?)null, siteId, location = (string?)null, parentId = (string?)null, values = new { } });
        Assert.True(asset.Status == 201, $"Creating {name} answered {asset.Status}: {asset.Body}");
        return asset.Body.GetProperty("id").GetString()!;
    }

    private async Task<string[]> TemplateHeaderAsync(IPage owner, string typeId)
    {
        // Assets learns the new type by event: wait until the template is served.
        string text = "";
        await UntilAsync(async () =>
        {
            var t = await ApiAsync(owner, "GET", $"/api/assets/types/{typeId}/import-template?format=csv");
            text = t.Body.ValueKind == JsonValueKind.String ? t.Body.GetString()! : "";
            return t.Status == 200 && text.Length > 0;
        }, "The import template wasn't served.");
        return text.TrimStart('﻿').Split('\n')[0].TrimEnd('\r').Split(',').Select(c => c.Trim('"')).ToArray();
    }

    /// <summary>A CSV with the template's columns, filling Name and Site and leaving the rest empty.</summary>
    private static byte[] Csv(string[] header, IEnumerable<(string Name, string Site)> rows)
    {
        var sb = new StringBuilder(string.Join(',', header)).Append('\n');
        foreach (var (name, site) in rows)
        {
            sb.Append(string.Join(',', header.Select(h => h switch { "Name" => name, "Site" => site, _ => "" }))).Append('\n');
        }
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private async Task<ApiResult> UploadAsync(IPage page, string path, string field, string fileName, string mime, byte[] bytes, Dictionary<string, string>? fields, string method = "POST")
    {
        var result = await page.EvaluateAsync<JsonElement>(
            """
            async ([url, method, field, fileName, mime, base64, fields]) => {
              const key = Object.keys(sessionStorage).find(k => k.startsWith('oidc.user:'));
              const token = JSON.parse(sessionStorage.getItem(key)).access_token;
              const form = new FormData();
              form.append(field, new Blob([Uint8Array.from(atob(base64), c => c.charCodeAt(0))], { type: mime }), fileName);
              for (const [k, v] of Object.entries(fields ?? {})) form.append(k, v);
              const r = await fetch(url, { method, headers: { Authorization: `Bearer ${token}` }, body: form });
              const text = await r.text();
              let json = null;
              try { json = text ? JSON.parse(text) : null; } catch { json = text; }
              return { status: r.status, body: json };
            }
            """,
            new object?[] { Stack.GatewayUrl + path, method, field, fileName, mime, Convert.ToBase64String(bytes), fields });
        return new ApiResult(result.GetProperty("status").GetInt32(), result.GetProperty("body"));
    }

    private async Task AnnounceAsync(string title, string[]? clientIds, DateTime? startsAt)
    {
        var made = await ApiAsync(Page, "POST", "/api/tenancy/announcements", new
        {
            title, message = "From the end-to-end tests.", level = "info", clientIds = clientIds ?? Array.Empty<string>(),
            startsAt = startsAt?.ToString("o", CultureInfo.InvariantCulture), endsAt = (string?)null,
        });
        Assert.True(made.Status == 201, $"Announcing \"{title}\" answered {made.Status}: {made.Body}");
    }

    private HttpClient KeyClient(string key)
    {
        var http = new HttpClient { BaseAddress = new Uri(Stack.GatewayUrl) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", key);
        return http;
    }

    private static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static async Task UntilAsync(Func<Task<bool>> check, string failure, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!await check())
        {
            Assert.True(DateTime.UtcNow < deadline, failure);
            await Task.Delay(1000);
        }
    }
}
