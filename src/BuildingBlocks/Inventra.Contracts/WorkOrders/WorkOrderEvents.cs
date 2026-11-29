namespace Inventra.Contracts.WorkOrders;

// Published by Work Orders (exchange "inventra.workorders.events").

/// <summary>A work order moved from one status to another (statuses in snake_case, e.g. in_progress).</summary>
public sealed record WorkOrderStatusChanged(
    Guid ClientId, Guid WorkOrderId, string Number, Guid AssetId, string From, string To, string ActorName, DateTimeOffset OccurredAt);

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
