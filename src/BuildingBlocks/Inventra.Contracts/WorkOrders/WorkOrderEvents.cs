namespace Inventra.Contracts.WorkOrders;

// Published by Work Orders (exchange "inventra.workorders.events").

/// <summary>
/// A work order moved from one status to another (statuses in snake_case, e.g. in_progress; From is ""
/// when it was raised), or was given to someone else (AssigneeChanged, possibly with From == To).
/// The people fields (Access user ids) let Notifications tell the right person. ActorUserId is null
/// for the PM generator and under support passes. Fields after OccurredAt were added in milestones 04
/// (people) and 06 (AssetTag) and default for older messages.
/// </summary>
public sealed record WorkOrderStatusChanged(
    Guid ClientId, Guid WorkOrderId, string Number, Guid AssetId, string From, string To, string ActorName, DateTimeOffset OccurredAt,
    string Title = "", Guid? SiteId = null, Guid? RequesterId = null, Guid? AssigneeId = null, string? AssigneeName = null,
    Guid? ActorUserId = null, bool AssigneeChanged = false, string AssetTag = "");

/// <summary>
/// An open work order is past its due date. Published at most once per work order per day (OnDate, UTC),
/// by Work Orders' hourly background run. AssigneeId null means nobody has it: tell the planners at SiteId.
/// </summary>
public sealed record WorkOrderOverdue(
    Guid ClientId, Guid WorkOrderId, string Number, string Title, Guid AssetId, Guid? SiteId, DateOnly DueOn, Guid? AssigneeId,
    DateOnly OnDate, DateTimeOffset OccurredAt);

/// <summary>A reading taken while doing the work, e.g. "Run hours" 1250 h.</summary>
public sealed record WorkOrderReading(string Label, decimal Value, string? Unit);

/// <summary>A work order was completed. Assets records it on the asset (last serviced, history).</summary>
public sealed record WorkOrderCompleted(
    Guid ClientId,
    Guid WorkOrderId,
    string Number,
    Guid AssetId,
    string Title,
    DateTimeOffset CompletedAt,
    string CompletedByName,
    int LabourMinutes,
    IReadOnlyList<WorkOrderReading> Readings);

/// <summary>
/// Work Orders asks Assets for a copy of every asset of the client (AssetChanged for each), once, for a
/// client from before Work Orders existed. Published by Work Orders, so it lives in its namespace.
/// </summary>
public sealed record AssetsRequested(Guid ClientId, string Service, DateTimeOffset RequestedAt);
