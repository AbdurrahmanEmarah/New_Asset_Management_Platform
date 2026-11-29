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
