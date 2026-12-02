using System.Globalization;
using Inventra.BuildingBlocks.Auth;
using Inventra.BuildingBlocks.Data;
using Inventra.BuildingBlocks.Http;
using Inventra.Tenancy.Data;
using Inventra.Tenancy.Domain;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Tenancy.Api;

/// <summary>Currency: ISO 4217, e.g. EUR. Amount: the total, up to 2 decimals. DueOn and Note are optional.</summary>
public sealed record InvoiceRequest(
    Guid? ClientId, string? Number, DateOnly? PeriodStart, DateOnly? PeriodEnd, decimal? Amount, string? Currency, DateOnly? DueOn, string? Note);

/// <summary>PaidAt defaults to now. Reference: what the payment was matched on, e.g. the bank transfer reference.</summary>
public sealed record MarkPaidRequest(DateTimeOffset? PaidAt, string? Reference);

/// <summary>Status: draft, sent or paid. Overdue: sent and past DueOn.</summary>
public sealed record InvoiceResponse(
    Guid Id, Guid ClientId, string ClientName, string Number, DateOnly PeriodStart, DateOnly PeriodEnd, decimal Amount, string Currency, DateOnly? DueOn,
    string? Note, string Status, bool Overdue, DateTimeOffset CreatedAt, string CreatedByName, DateTimeOffset? SentAt, DateTimeOffset? PaidAt, string? PaymentReference);

/// <summary>
/// Invoices to clients, entered by hand (no payment provider yet). Platform owner and billing only; every
/// change is in the platform audit. Draft → sent → paid; only drafts can be changed or deleted.
/// </summary>
public static class InvoiceEndpoints
{
    public static IEndpointRouteBuilder MapInvoiceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/invoices").WithTags("Invoices").RequireAuthorization(PlatformPolicies.ManageBilling);
        group.MapGet("/", List).Produces<List<InvoiceResponse>>()
            .WithSummary("Invoices, newest period first. Filter by clientId and status (draft, sent, paid or overdue).");
        group.MapGet("/{id:guid}", Get).Produces<InvoiceResponse>().ProducesProblem(404);
        group.MapPost("/", Create).Produces<InvoiceResponse>(201).ProducesValidationProblem();
        group.MapPut("/{id:guid}", Update).Produces<InvoiceResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409)
            .WithSummary("Changes a draft.");
        group.MapDelete("/{id:guid}", Delete).Produces(204).ProducesProblem(404).ProducesProblem(409).WithSummary("Deletes a draft.");
        group.MapPost("/{id:guid}/send", Send).Produces<InvoiceResponse>().ProducesProblem(404).ProducesProblem(409)
            .WithSummary("Marks a draft as sent to the client (send the document yourself; nothing is emailed yet).");
        group.MapPost("/{id:guid}/mark-paid", MarkPaid).Produces<InvoiceResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        return app;
    }

    private static IResult NotFound() => Problems.NotFound("No invoice has this id. Reload the list.");

    private static IResult NumberTaken(string number) =>
        new FieldErrors().Add("number", $"Invoice number {number} is already used. Use the next free number.").ToResult();

    internal static async Task<IResult> List(TenancyDbContext db, Guid? clientId, string? status, TimeProvider clock, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var query = db.Invoices.AsNoTracking();
        if (clientId is { } id) query = query.Where(i => i.ClientId == id);
        switch (status)
        {
            case null or "" or "all": break;
            case "overdue": query = query.Where(i => i.Status == InvoiceStatus.Sent && i.DueOn != null && i.DueOn < today); break;
            default:
                if (!Enum.TryParse<InvoiceStatus>(status, ignoreCase: true, out var s) || !Enum.IsDefined(s))
                    return new FieldErrors().Add("status", "Use draft, sent, paid or overdue, or leave it out for all invoices.").ToResult();
                query = query.Where(i => i.Status == s);
                break;
        }

        var invoices = await query.OrderByDescending(i => i.PeriodStart).ThenByDescending(i => i.Number).Take(500).ToListAsync(ct);
        var names = await NamesAsync(db, invoices, ct);
        return TypedResults.Ok(invoices.Select(i => Response(i, names, today)).ToList());
    }

    internal static async Task<IResult> Get(Guid id, TenancyDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var invoice = await db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        return invoice is null ? NotFound() : TypedResults.Ok(await ResponseAsync(invoice, db, clock, ct));
    }

    internal static async Task<IResult> Create(InvoiceRequest request, TenancyDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var errors = Validate(request);
        var client = request.ClientId is { } cid ? await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct) : null;
        if (client is null) errors.Add("clientId", "Choose the client this invoice is for.");
        if (errors.Any) return errors.ToResult();
        if (await db.Invoices.AnyAsync(i => i.Number == request.Number!.Trim(), ct)) return NumberTaken(request.Number!.Trim());

        var invoice = Invoice.Create(client!.Id, request.Number!, request.PeriodStart!.Value, request.PeriodEnd!.Value, request.Amount!.Value, request.Currency!,
            request.DueOn, request.Note, user.Name, now);
        db.Invoices.Add(invoice);
        db.AuditEntries.Add(PlatformAuditEntry.For(user.Id, user.Name, AuditActions.InvoiceCreated, client, $"Drafted invoice {Describe(invoice)}.", now));
        return await SaveAsync(db, invoice, ct, created: true) ?? TypedResults.Created($"/invoices/{invoice.Id}", await ResponseAsync(invoice, db, clock, ct));
    }

    internal static async Task<IResult> Update(Guid id, InvoiceRequest request, TenancyDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (invoice is null) return NotFound();
        if (invoice.CannotEditReason() is { } why) return Problems.Conflict(why);
        var errors = Validate(request);
        if (request.ClientId is { } cid && cid != invoice.ClientId)
            errors.Add("clientId", "An invoice can't move to another client. Delete this draft and enter it again for the right client.");
        if (errors.Any) return errors.ToResult();
        var number = request.Number!.Trim();
        if (number != invoice.Number && await db.Invoices.AnyAsync(i => i.Number == number, ct)) return NumberTaken(number);

        invoice.Edit(number, request.PeriodStart!.Value, request.PeriodEnd!.Value, request.Amount!.Value, request.Currency!, request.DueOn, request.Note);
        var client = await db.Clients.AsNoTracking().FirstAsync(c => c.Id == invoice.ClientId, ct);
        db.AuditEntries.Add(PlatformAuditEntry.For(user.Id, user.Name, AuditActions.InvoiceChanged, client, $"Changed the draft invoice {Describe(invoice)}.", clock.GetUtcNow()));
        return await SaveAsync(db, invoice, ct) ?? TypedResults.Ok(await ResponseAsync(invoice, db, clock, ct));
    }

    internal static async Task<IResult> Delete(Guid id, TenancyDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (invoice is null) return NotFound();
        if (invoice.CannotDeleteReason() is { } why) return Problems.Conflict(why);
        var client = await db.Clients.AsNoTracking().FirstAsync(c => c.Id == invoice.ClientId, ct);
        db.Invoices.Remove(invoice);
        db.AuditEntries.Add(PlatformAuditEntry.For(user.Id, user.Name, AuditActions.InvoiceDeleted, client, $"Deleted the draft invoice {Describe(invoice)}.", clock.GetUtcNow()));
        return await SaveAsync(db, invoice, ct) ?? TypedResults.NoContent();
    }

    internal static async Task<IResult> Send(Guid id, TenancyDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (invoice is null) return NotFound();
        if (invoice.CannotSendReason() is { } why) return Problems.Conflict(why);
        invoice.Send(now);
        var client = await db.Clients.AsNoTracking().FirstAsync(c => c.Id == invoice.ClientId, ct);
        db.AuditEntries.Add(PlatformAuditEntry.For(user.Id, user.Name, AuditActions.InvoiceSent, client, $"Marked invoice {Describe(invoice)} as sent.", now));
        return await SaveAsync(db, invoice, ct) ?? TypedResults.Ok(await ResponseAsync(invoice, db, clock, ct));
    }

    internal static async Task<IResult> MarkPaid(Guid id, MarkPaidRequest? request, TenancyDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (invoice is null) return NotFound();
        if (invoice.CannotMarkPaidReason() is { } why) return Problems.Conflict(why);
        var paidAt = request?.PaidAt ?? now;
        var errors = new FieldErrors();
        if (paidAt > now.AddMinutes(5)) errors.Add("paidAt", "Choose the day the payment arrived; it can't be in the future.");
        else if (invoice.SentAt is { } sent && paidAt < sent.AddDays(-1)) errors.Add("paidAt", "Choose a day on or after the invoice was sent.");
        if (request?.Reference?.Trim().Length > 120) errors.Add("reference", "Use 120 characters or fewer.");
        if (errors.Any) return errors.ToResult();

        invoice.MarkPaid(paidAt, request?.Reference);
        var client = await db.Clients.AsNoTracking().FirstAsync(c => c.Id == invoice.ClientId, ct);
        db.AuditEntries.Add(PlatformAuditEntry.For(user.Id, user.Name, AuditActions.InvoicePaid, client,
            $"Marked invoice {Describe(invoice)} as paid on {paidAt:yyyy-MM-dd}{(invoice.PaymentReference is { } r ? $" (reference {r})" : "")}.", now));
        return await SaveAsync(db, invoice, ct) ?? TypedResults.Ok(await ResponseAsync(invoice, db, clock, ct));
    }

    private static FieldErrors Validate(InvoiceRequest r)
    {
        var errors = new FieldErrors().Require("number", r.Number, "Invoice number");
        if (r.Number?.Trim().Length > Invoice.NumberMax) errors.Add("number", $"Use {Invoice.NumberMax} characters or fewer.");
        if (r.PeriodStart is null) errors.Add("periodStart", "Choose the first day the invoice covers.");
        if (r.PeriodEnd is null) errors.Add("periodEnd", "Choose the last day the invoice covers.");
        else if (r.PeriodStart is { } start && r.PeriodEnd < start) errors.Add("periodEnd", "Choose a last day on or after the first day.");
        if (r.Amount is not { } amount) errors.Add("amount", "Enter the invoice total, e.g. 249.00.");
        else if (amount < 0 || amount > 9_999_999_999.99m) errors.Add("amount", "Enter a total from 0 to 9,999,999,999.99.");
        else if (decimal.Round(amount, 2) != amount) errors.Add("amount", "Use at most 2 decimals, e.g. 249.50.");
        if (string.IsNullOrWhiteSpace(r.Currency) || !IsCurrency(r.Currency.Trim())) errors.Add("currency", "Use a 3-letter currency code, e.g. EUR, USD or GBP.");
        if (r.DueOn is { } due && r.PeriodStart is { } from && due < from) errors.Add("dueOn", "Choose a due date on or after the period starts, or leave it empty.");
        if (r.Note?.Trim().Length > Invoice.NoteMax) errors.Add("note", $"Use {Invoice.NoteMax} characters or fewer.");
        return errors;
    }

    private static readonly HashSet<string> Currencies = CultureInfo.GetCultures(CultureTypes.SpecificCultures)
        .Select(c => { try { return new RegionInfo(c.Name).ISOCurrencySymbol; } catch (ArgumentException) { return null; } })
        .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Known ISO 4217 codes; any 3 letters when the runtime has no culture data (invariant globalization).</summary>
    private static bool IsCurrency(string code) =>
        code.Length == 3 && code.All(char.IsAsciiLetter) && (Currencies.Count < 10 || Currencies.Contains(code));

    private static async Task<IResult?> SaveAsync(TenancyDbContext db, Invoice invoice, CancellationToken ct, bool created = false)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(TenancyDbContext.InvoiceNumberIndex))
        {
            return NumberTaken(invoice.Number);
        }
        catch (DbUpdateConcurrencyException) when (!created)
        {
            return Problems.Conflict($"Someone else changed invoice {invoice.Number} a moment ago. Reload it and try again.");
        }
    }

    private static string Describe(Invoice i) =>
        $"{i.Number} for {i.PeriodStart:yyyy-MM-dd} to {i.PeriodEnd:yyyy-MM-dd}: {i.Amount.ToString("0.00", CultureInfo.InvariantCulture)} {i.Currency}";

    private static async Task<Dictionary<Guid, string>> NamesAsync(TenancyDbContext db, IEnumerable<Invoice> invoices, CancellationToken ct)
    {
        var ids = invoices.Select(i => i.ClientId).Distinct().ToList();
        return await db.Clients.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
    }

    private static async Task<InvoiceResponse> ResponseAsync(Invoice invoice, TenancyDbContext db, TimeProvider clock, CancellationToken ct) =>
        Response(invoice, await NamesAsync(db, [invoice], ct), DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));

    private static InvoiceResponse Response(Invoice i, Dictionary<Guid, string> names, DateOnly today) => new(
        i.Id, i.ClientId, names.GetValueOrDefault(i.ClientId, ""), i.Number, i.PeriodStart, i.PeriodEnd, i.Amount, i.Currency, i.DueOn, i.Note,
        i.Status.ToString().ToLowerInvariant(), i.IsOverdue(today), i.CreatedAt, i.CreatedByName, i.SentAt, i.PaidAt, i.PaymentReference);
}
