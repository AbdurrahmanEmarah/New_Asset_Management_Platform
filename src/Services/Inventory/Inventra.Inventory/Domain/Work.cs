namespace Inventra.Inventory.Domain;

/// <summary>Inventory's copy of a work order (from Work Orders' status events): enough to check who may plan parts on it.</summary>
public sealed class WorkOrderCopy
{
    private WorkOrderCopy() { }

    public Guid WorkOrderId { get; private set; }
    public Guid TenantId { get; private set; }
    public string Number { get; private set; } = "";
    public string Title { get; private set; } = "";
    public Guid? SiteId { get; private set; }

    /// <summary>snake_case, as Work Orders sends it: requested, approved, assigned, in_progress, on_hold, completed, closed, cancelled.</summary>
    public string Status { get; private set; } = "";
    public Guid? AssigneeId { get; private set; }

    /// <summary>The asset the work is on (from milestone 06), for parts usage per asset.</summary>
    public Guid? AssetId { get; private set; }
    public string AssetTag { get; private set; } = "";
    public DateTimeOffset ChangedAt { get; private set; }

    public static readonly string[] OpenStatuses = ["requested", "approved", "assigned", "in_progress", "on_hold"];

    public bool IsOpen => OpenStatuses.Contains(Status);

    public static WorkOrderCopy Create(Guid tenantId, Guid workOrderId) =>
        new() { TenantId = tenantId, WorkOrderId = workOrderId, ChangedAt = DateTimeOffset.MinValue };

    public bool TryApply(string number, string title, Guid? siteId, string status, Guid? assigneeId, DateTimeOffset at)
    {
        if (at < ChangedAt) return false;
        (Number, Title, SiteId, Status, AssigneeId, ChangedAt) = (number, title.Length > 0 ? title : Title, siteId, status, assigneeId, at);
        return true;
    }

    public string? CannotPlanPartsReason() =>
        IsOpen ? null : $"{Number} is {Status.Replace('_', ' ')}, so its parts can't be changed. Reopen it first if more parts are needed.";
}

public enum PartLineState
{
    /// <summary>Reserved in the store, waiting for the work to be completed.</summary>
    Planned,
    /// <summary>Taken from the store when the work order was completed.</summary>
    Issued,
    /// <summary>The work order was cancelled; the reservation was given back.</summary>
    Released,
}

/// <summary>
/// A part planned on a work order: reserves Planned in the store until the work order completes
/// (then Used, or Planned if no used quantity was given, is issued) or is cancelled (released).
/// </summary>
public sealed class PartLine
{
    private PartLine() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid WorkOrderId { get; private set; }
    public Guid PartId { get; private set; }
    public Guid StoreId { get; private set; }
    public decimal Planned { get; private set; }
    public decimal? Used { get; private set; }
    public PartLineState State { get; private set; }
    public decimal Issued { get; private set; }
    public string AddedByName { get; private set; } = "";
    public DateTimeOffset AddedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public uint Version { get; private set; }

    /// <summary>What completing the work order takes from the store.</summary>
    public decimal ToIssue => Used ?? Planned;

    public static PartLine Plan(Guid tenantId, Guid workOrderId, Guid partId, Guid storeId, decimal quantity, string byName, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now), TenantId = tenantId, WorkOrderId = workOrderId, PartId = partId, StoreId = storeId, Planned = quantity,
        State = PartLineState.Planned, AddedByName = byName, AddedAt = now,
    };

    public string? CannotChangeReason() => State == PartLineState.Planned ? null : $"This part line is already {State.ToString().ToLowerInvariant()}, so it can't be changed.";

    /// <summary>Used can't be more than reserved; plan more first (that reserves it).</summary>
    public string? CannotUseReason(decimal used, string unit) =>
        used > Planned ? $"Only {Planned:0.###} {unit} are planned on this line. Change the planned quantity first, so the extra is reserved." : null;

    public void ChangePlanned(decimal quantity) => Planned = quantity;

    public void SetUsed(decimal? used) => Used = used;

    public void MarkIssued(decimal issued, DateTimeOffset now) => (State, Issued, ClosedAt) = (PartLineState.Issued, issued, now);

    public void MarkReleased(DateTimeOffset now) => (State, ClosedAt) = (PartLineState.Released, now);
}

public enum PurchaseStatus
{
    Draft,
    Submitted,
    Approved,
    Rejected,
    Received,
}

public sealed record PurchaseLine(Guid PartId, decimal Quantity, decimal UnitCost);

/// <summary>A simple purchase request for one store: draft → submitted → approved or rejected → received.</summary>
public sealed class PurchaseRequest
{
    public const int NoteMax = 1000;

    private PurchaseRequest() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string Number { get; private set; } = "";
    public Guid StoreId { get; private set; }
    public Guid SiteId { get; private set; }
    public PurchaseStatus Status { get; private set; }
    public List<PurchaseLine> Lines { get; private set; } = [];
    public string Note { get; private set; } = "";
    public string RequestedByName { get; private set; } = "";
    public string? DecidedByName { get; private set; }
    public string? RejectReason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? SubmittedAt { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public DateTimeOffset? ReceivedAt { get; private set; }
    public uint Version { get; private set; }

    public decimal Total => Lines.Sum(l => l.Quantity * l.UnitCost);

    public static PurchaseRequest Draft(Guid tenantId, string number, Store store, IEnumerable<PurchaseLine> lines, string note, string byName, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now), TenantId = tenantId, Number = number, StoreId = store.Id, SiteId = store.SiteId, Status = PurchaseStatus.Draft,
        Lines = lines.ToList(), Note = note.Trim(), RequestedByName = byName, CreatedAt = now, UpdatedAt = now,
    };

    private string Label => $"{Number} is {Status.ToString().ToLowerInvariant()}";

    public string? CannotEditReason() => Status == PurchaseStatus.Draft ? null : $"{Label}. Only a draft can be changed.";

    public string? CannotSubmitReason() =>
        Status != PurchaseStatus.Draft ? $"{Label}. Only a draft can be submitted."
        : Lines.Count == 0 ? $"{Number} has no lines. Add the parts to order first."
        : null;

    public string? CannotDecideReason() => Status == PurchaseStatus.Submitted ? null : $"{Label}. Only a submitted request can be approved or rejected.";

    public string? CannotReceiveReason() => Status == PurchaseStatus.Approved ? null : $"{Label}. Only an approved request can be received.";

    public void Edit(IEnumerable<PurchaseLine> lines, string note, DateTimeOffset now) => (Lines, Note, UpdatedAt) = (lines.ToList(), note.Trim(), now);

    public void Submit(DateTimeOffset now) => (Status, SubmittedAt, UpdatedAt) = (PurchaseStatus.Submitted, now, now);

    public void Approve(string byName, DateTimeOffset now) => (Status, DecidedByName, DecidedAt, UpdatedAt) = (PurchaseStatus.Approved, byName, now, now);

    public void Reject(string reason, string byName, DateTimeOffset now) =>
        (Status, RejectReason, DecidedByName, DecidedAt, UpdatedAt) = (PurchaseStatus.Rejected, reason.Trim(), byName, now, now);

    public void Receive(DateTimeOffset now) => (Status, ReceivedAt, UpdatedAt) = (PurchaseStatus.Received, now, now);
}
