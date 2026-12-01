namespace Inventra.Tenancy.Domain;

public enum InvoiceStatus
{
    Draft,
    Sent,
    Paid,
}

/// <summary>
/// An invoice to a client, entered by hand by platform billing (there's no payment provider yet).
/// Draft (editable, deletable) → Sent → Paid.
/// </summary>
public sealed class Invoice
{
    public const int NumberMax = 32;
    public const int NoteMax = 500;

    private Invoice() { }

    public Guid Id { get; private set; }
    public Guid ClientId { get; private set; }

    /// <summary>The invoice number as printed, unique across the platform, e.g. INV-2026-0042.</summary>
    public string Number { get; private set; } = "";

    public DateOnly PeriodStart { get; private set; }
    public DateOnly PeriodEnd { get; private set; }
    public decimal Amount { get; private set; }

    /// <summary>ISO 4217 code in capitals, e.g. EUR.</summary>
    public string Currency { get; private set; } = "";

    public DateOnly? DueOn { get; private set; }
    public string? Note { get; private set; }
    public InvoiceStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string CreatedByName { get; private set; } = "";
    public DateTimeOffset? SentAt { get; private set; }
    public DateTimeOffset? PaidAt { get; private set; }

    /// <summary>What the payment was matched on, e.g. a bank transfer reference.</summary>
    public string? PaymentReference { get; private set; }

    public static Invoice Create(Guid clientId, string number, DateOnly periodStart, DateOnly periodEnd, decimal amount, string currency, DateOnly? dueOn,
        string? note, string byName, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(now),
            ClientId = clientId,
            Number = number.Trim(),
            PeriodStart = periodStart,
            PeriodEnd = periodEnd,
            Amount = amount,
            Currency = currency.Trim().ToUpperInvariant(),
            DueOn = dueOn,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            Status = InvoiceStatus.Draft,
            CreatedAt = now,
            CreatedByName = byName,
        };

    public string? CannotEditReason() => Status == InvoiceStatus.Draft ? null
        : $"Invoice {Number} has been sent, so it can't be changed. If it's wrong, enter a new invoice that corrects it.";

    public string? CannotDeleteReason() => Status == InvoiceStatus.Draft ? null
        : $"Invoice {Number} has been sent, so it stays on record. Enter a new invoice that corrects it instead.";

    public string? CannotSendReason() => Status switch
    {
        InvoiceStatus.Draft => null,
        InvoiceStatus.Sent => $"Invoice {Number} is already marked as sent.",
        _ => $"Invoice {Number} is already paid.",
    };

    public string? CannotMarkPaidReason() => Status switch
    {
        InvoiceStatus.Sent => null,
        InvoiceStatus.Draft => $"Invoice {Number} is still a draft. Mark it as sent first.",
        _ => $"Invoice {Number} is already marked as paid.",
    };

    public void Edit(string number, DateOnly periodStart, DateOnly periodEnd, decimal amount, string currency, DateOnly? dueOn, string? note)
    {
        Number = number.Trim();
        PeriodStart = periodStart;
        PeriodEnd = periodEnd;
        Amount = amount;
        Currency = currency.Trim().ToUpperInvariant();
        DueOn = dueOn;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
    }

    public void Send(DateTimeOffset now)
    {
        Status = InvoiceStatus.Sent;
        SentAt = now;
    }

    public void MarkPaid(DateTimeOffset paidAt, string? reference)
    {
        Status = InvoiceStatus.Paid;
        PaidAt = paidAt;
        PaymentReference = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
    }

    /// <summary>Sent and past its due date.</summary>
    public bool IsOverdue(DateOnly today) => Status == InvoiceStatus.Sent && DueOn is { } due && due < today;
}
