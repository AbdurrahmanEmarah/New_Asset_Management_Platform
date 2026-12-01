using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inventra.BuildingBlocks.Messaging;
using Inventra.Tenancy.Api;
using Inventra.Testing;
using Npgsql;

namespace Inventra.Tenancy.Tests;

public sealed class PlatformAdminTests(TenancyApi api) : IClassFixture<TenancyApi>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<ClientResponse> NewClientAsync(string name)
    {
        var slug = $"pa-{Guid.NewGuid():N}"[..16];
        var response = await api.Client(TestUser.PlatformOwner).PostAsJsonAsync("/clients",
            new CreateClientRequest(name, slug, "west-europe", "starter", "Olga Owner", $"olga@{slug}.example"), TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ClientResponse>(Json, TestContext.Current.CancellationToken))!;
    }

    private async Task<List<AuditEntryResponse>> AuditAsync(Guid? clientId = null) =>
        (await api.Client(TestUser.PlatformSupport).GetFromJsonAsync<List<AuditEntryResponse>>($"/audit?take=200{(clientId is { } c ? $"&clientId={c}" : "")}", Json,
            TestContext.Current.CancellationToken))!;

    private static async Task<string> ProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {(int)status}, got {(int)response.StatusCode}: {body}");
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("detail").GetString()!;
    }

    [Fact]
    public async Task Announcements_reach_the_chosen_clients_while_live()
    {
        var ct = TestContext.Current.CancellationToken;
        var acme = await NewClientAsync("Acme Announce");
        var other = await NewClientAsync("Other Announce");
        var owner = api.Client(TestUser.PlatformOwner);
        var now = DateTimeOffset.UtcNow;

        var bad = await owner.PostAsJsonAsync("/announcements", new AnnouncementRequest("", "x", "loud", [], now, now.AddMinutes(-5)), ct);
        var errors = await ServiceApi<Program>.FieldErrors(bad);
        Assert.Equal("Title is required.", errors["title"][0]);
        Assert.Equal("Choose info or warn.", errors["level"][0]);
        Assert.StartsWith("Choose an end after the start", errors["endsAt"][0]);

        var forbidden = await api.Client(TestUser.PlatformSupport).PostAsJsonAsync("/announcements", new AnnouncementRequest("t", "m", "info", [], null, null), ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var created = await owner.PostAsJsonAsync("/announcements",
            new AnnouncementRequest("Maintenance tonight", "Inventra is read-only from 22:00 to 23:00 UTC.", "warn", [acme.Id], null, now.AddHours(2)), ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var targeted = (await created.Content.ReadFromJsonAsync<AnnouncementResponse>(Json, ct))!;
        Assert.Equal("live", targeted.State);
        Assert.Equal("Acme Announce", Assert.Single(targeted.Clients).Name);

        var everyone = (await (await owner.PostAsJsonAsync("/announcements",
            new AnnouncementRequest("New reports", "Downtime and MTTR reports are here.", "info", null, null, null), ct)).Content.ReadFromJsonAsync<AnnouncementResponse>(Json, ct))!;
        var later = (await (await owner.PostAsJsonAsync("/announcements",
            new AnnouncementRequest("Next week", "Not yet.", "info", [], now.AddDays(7), null), ct)).Content.ReadFromJsonAsync<AnnouncementResponse>(Json, ct))!;
        Assert.Equal("scheduled", later.State);

        var acmeUser = api.Client(TestUser.Member(acme.Id, "Ann at Acme"));
        var seen = (await acmeUser.GetFromJsonAsync<List<CurrentAnnouncement>>("/announcements/current", Json, ct))!;
        Assert.Contains(seen, a => a.Id == targeted.Id && a.Level == "warn");
        Assert.Contains(seen, a => a.Id == everyone.Id);
        Assert.DoesNotContain(seen, a => a.Id == later.Id);
        Assert.Equal("warn", seen[0].Level); // warnings first

        var otherSeen = (await api.Client(TestUser.Member(other.Id, "Oscar at Other")).GetFromJsonAsync<List<CurrentAnnouncement>>("/announcements/current", Json, ct))!;
        Assert.DoesNotContain(otherSeen, a => a.Id == targeted.Id);
        Assert.Contains(otherSeen, a => a.Id == everyone.Id);

        var supportView = (await api.Client(TestUser.PlatformSupport).GetFromJsonAsync<List<CurrentAnnouncement>>($"/announcements/current?clientId={acme.Id}", Json, ct))!;
        Assert.Contains(supportView, a => a.Id == targeted.Id);

        var changed = await owner.PutAsJsonAsync($"/announcements/{targeted.Id}",
            new AnnouncementRequest("Maintenance moved", "Now 23:00 to 23:30 UTC.", "warn", [acme.Id, other.Id], null, now.AddHours(3)), ct);
        changed.EnsureSuccessStatusCode();
        Assert.Equal(2, (await changed.Content.ReadFromJsonAsync<AnnouncementResponse>(Json, ct))!.Clients.Count);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/announcements/{targeted.Id}", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.DeleteAsync($"/announcements/{targeted.Id}", ct)).StatusCode);
        seen = (await acmeUser.GetFromJsonAsync<List<CurrentAnnouncement>>("/announcements/current", Json, ct))!;
        Assert.DoesNotContain(seen, a => a.Id == targeted.Id);

        var audit = await AuditAsync();
        Assert.Contains(audit, a => a.Action == "announcement.created" && a.Details.Contains("Maintenance tonight") && a.Details.Contains("Acme Announce"));
        Assert.Contains(audit, a => a.Action == "announcement.changed" && a.Details.Contains("Maintenance moved"));
        Assert.Contains(audit, a => a.Action == "announcement.deleted" && a.ActorName == "Platform Owner");
    }

    [Fact]
    public async Task Invoices_go_from_draft_to_sent_to_paid_and_are_audited()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = await NewClientAsync("Invoice Co");
        var billing = api.Client(TestUser.PlatformBilling);
        var number = $"INV-{Guid.NewGuid():N}"[..14];

        Assert.Equal(HttpStatusCode.Forbidden, (await api.Client(TestUser.PlatformSupport).GetAsync("/invoices", ct)).StatusCode);

        var bad = await billing.PostAsJsonAsync("/invoices", new InvoiceRequest(client.Id, "", new DateOnly(2026, 11, 1), new DateOnly(2026, 10, 1), 10.555m, "euro", null, null), ct);
        var errors = await ServiceApi<Program>.FieldErrors(bad);
        Assert.Equal("Invoice number is required.", errors["number"][0]);
        Assert.Equal("Choose a last day on or after the first day.", errors["periodEnd"][0]);
        Assert.Equal("Use at most 2 decimals, e.g. 249.50.", errors["amount"][0]);
        Assert.StartsWith("Use a 3-letter currency code", errors["currency"][0]);

        var request = new InvoiceRequest(client.Id, number, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), 249.00m, "eur", new DateOnly(2026, 12, 15), "Starter plan, November");
        var created = await billing.PostAsJsonAsync("/invoices", request, ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var invoice = (await created.Content.ReadFromJsonAsync<InvoiceResponse>(Json, ct))!;
        Assert.Equal(("draft", "EUR", "Invoice Co"), (invoice.Status, invoice.Currency, invoice.ClientName));

        var duplicate = await ServiceApi<Program>.FieldErrors(await billing.PostAsJsonAsync("/invoices", request, ct));
        Assert.Equal($"Invoice number {number} is already used. Use the next free number.", duplicate["number"][0]);

        var notSent = await ProblemAsync(await billing.PostAsJsonAsync($"/invoices/{invoice.Id}/mark-paid", new MarkPaidRequest(null, null), ct), HttpStatusCode.Conflict);
        Assert.Equal($"Invoice {number} is still a draft. Mark it as sent first.", notSent);

        var edited = await billing.PutAsJsonAsync($"/invoices/{invoice.Id}", request with { Amount = 299.00m }, ct);
        Assert.Equal(299.00m, (await edited.Content.ReadFromJsonAsync<InvoiceResponse>(Json, ct))!.Amount);

        var sent = (await (await billing.PostAsync($"/invoices/{invoice.Id}/send", null, ct)).Content.ReadFromJsonAsync<InvoiceResponse>(Json, ct))!;
        Assert.Equal("sent", sent.Status);
        Assert.NotNull(sent.SentAt);

        var locked = await ProblemAsync(await billing.PutAsJsonAsync($"/invoices/{invoice.Id}", request, ct), HttpStatusCode.Conflict);
        Assert.StartsWith($"Invoice {number} has been sent, so it can't be changed.", locked);
        Assert.Equal(HttpStatusCode.Conflict, (await billing.DeleteAsync($"/invoices/{invoice.Id}", ct)).StatusCode);

        var sentList = (await billing.GetFromJsonAsync<List<InvoiceResponse>>($"/invoices?clientId={client.Id}&status=sent", Json, ct))!;
        Assert.Equal(invoice.Id, Assert.Single(sentList).Id);
        var badFilter = await ServiceApi<Program>.FieldErrors(await billing.GetAsync("/invoices?status=late", ct));
        Assert.Equal("Use draft, sent, paid or overdue, or leave it out for all invoices.", badFilter["status"][0]);

        var paid = await api.Client(TestUser.PlatformOwner).PostAsJsonAsync($"/invoices/{invoice.Id}/mark-paid", new MarkPaidRequest(null, "SEPA 4711"), ct);
        var paidInvoice = (await paid.Content.ReadFromJsonAsync<InvoiceResponse>(Json, ct))!;
        Assert.Equal(("paid", "SEPA 4711"), (paidInvoice.Status, paidInvoice.PaymentReference));
        var again = await ProblemAsync(await billing.PostAsJsonAsync($"/invoices/{invoice.Id}/mark-paid", new MarkPaidRequest(null, null), ct), HttpStatusCode.Conflict);
        Assert.Equal($"Invoice {number} is already marked as paid.", again);

        var draft = (await (await billing.PostAsJsonAsync("/invoices", request with { Number = number + "X" }, ct)).Content.ReadFromJsonAsync<InvoiceResponse>(Json, ct))!;
        Assert.Equal(HttpStatusCode.NoContent, (await billing.DeleteAsync($"/invoices/{draft.Id}", ct)).StatusCode);

        var audit = (await AuditAsync(client.Id)).Select(a => a.Action).ToList();
        Assert.Contains("invoice.created", audit);
        Assert.Contains("invoice.changed", audit);
        Assert.Contains("invoice.sent", audit);
        Assert.Contains("invoice.paid", audit);
        Assert.Contains("invoice.deleted", audit);
    }

    [Fact]
    public async Task Health_lists_every_service_and_dead_letters_can_be_replayed_or_discarded()
    {
        var ct = TestContext.Current.CancellationToken;
        var support = api.Client(TestUser.PlatformSupport);
        var id = Guid.CreateVersion7();
        await InsertDeadLetterAsync(id, ct);

        Assert.Equal(HttpStatusCode.Forbidden, (await api.Client(TestUser.PlatformBilling).GetAsync("/platform/health", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.Client(TestUser.PlatformBilling).GetAsync("/platform/dead-letters", ct)).StatusCode);

        var health = (await support.GetFromJsonAsync<PlatformHealth>("/platform/health", Json, ct))!;
        Assert.Equal(["tenancy", "assets", "search"], health.Services.Select(s => s.Service).ToArray());
        Assert.Equal("unreachable", health.Status);
        Assert.Equal("healthy", health.Services[0].Status);
        Assert.True(health.Services[0].DeadLetters >= 1);
        Assert.Equal(health.Services[0].DeadLetters + 2, health.DeadLetters);

        // Tenancy's own dead letters, read from its database.
        var own = (await support.GetFromJsonAsync<DeadLetterList>("/platform/services/tenancy/dead-letters", Json, ct))!;
        var letter = Assert.Single(own.Items, d => d.Id == id);
        Assert.Equal(("Inventra.Contracts.Test.Stuck", "Something broke"), (letter.MessageType, letter.ExceptionMessage));
        var direct = (await support.GetFromJsonAsync<DeadLetterCount>("/platform/dead-letters/count", Json, ct))!;
        Assert.True(direct.Total >= 1);

        var replayed = await support.PostAsync($"/platform/services/tenancy/dead-letters/{id}/replay", null, ct);
        Assert.Equal("Inventra.Contracts.Test.Stuck", (await replayed.Content.ReadFromJsonAsync<DeadLetterChanged>(Json, ct))!.MessageType);
        var discardId = Guid.CreateVersion7();
        await InsertDeadLetterAsync(discardId, ct);
        Assert.Equal(HttpStatusCode.OK, (await support.DeleteAsync($"/platform/services/tenancy/dead-letters/{discardId}", ct)).StatusCode);
        var gone = await ProblemAsync(await support.DeleteAsync($"/platform/services/tenancy/dead-letters/{discardId}", ct), HttpStatusCode.NotFound);
        Assert.StartsWith("This failed message isn't there any more", gone);

        // Another service's, through the service itself.
        var assets = (await support.GetFromJsonAsync<DeadLetterList>("/platform/services/assets/dead-letters", Json, ct))!;
        Assert.Equal(FakePlatformServices.Stuck, Assert.Single(assets.Items).Id);
        Assert.Equal(HttpStatusCode.OK, (await support.PostAsync($"/platform/services/assets/dead-letters/{FakePlatformServices.Stuck}/replay", null, ct)).StatusCode);
        Assert.Contains(api.Services_.Calls, c => c is ("assets", "replay", _, _));
        var down = await ProblemAsync(await support.GetAsync("/platform/services/search/dead-letters", ct), HttpStatusCode.BadGateway);
        Assert.StartsWith("The search service didn't answer", down);
        var unknown = await ProblemAsync(await support.GetAsync("/platform/services/payroll/dead-letters", ct), HttpStatusCode.NotFound);
        Assert.Equal("There's no service called \"payroll\". Use one of: tenancy, assets, search.", unknown);

        var audit = await AuditAsync();
        Assert.Contains(audit, a => a.Action == "dead_letter.replayed" && a.Details.Contains("Inventra.Contracts.Test.Stuck") && a.Details.Contains("tenancy"));
        Assert.Contains(audit, a => a.Action == "dead_letter.replayed" && a.Details.Contains("in assets"));
        Assert.Contains(audit, a => a.Action == "dead_letter.discarded" && a.ActorName == "Support Agent");
    }

    [Fact]
    public async Task Me_says_who_may_operate_the_platform()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.True((await api.Client(TestUser.PlatformSupport).GetFromJsonAsync<MeResponse>("/me", Json, ct))!.CanOperate);
        Assert.False((await api.Client(TestUser.PlatformBilling).GetFromJsonAsync<MeResponse>("/me", Json, ct))!.CanOperate);
    }

    [Fact]
    public async Task The_published_OpenAPI_document_matches_the_service() => await ContractFile.AssertAsync(api.Client(null), "tenancy");

    private async Task InsertDeadLetterAsync(Guid id, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            INSERT INTO wolverine.wolverine_dead_letters (id, body, message_type, exception_type, exception_message, source, failed_at, replayable)
            VALUES (@id, '\x00'::bytea, 'Inventra.Contracts.Test.Stuck', 'System.InvalidOperationException', 'Something broke', 'access', now(), false)
            """, connection);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(ct);
    }
}
