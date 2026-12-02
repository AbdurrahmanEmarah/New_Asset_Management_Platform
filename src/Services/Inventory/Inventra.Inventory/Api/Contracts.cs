using Inventra.Inventory.Domain;

namespace Inventra.Inventory.Api;

// Quantities are decimals with up to 3 decimals (m, l, kg); "each" must be whole. Enums are snake_case.

/// <summary>A part. Unit: each, m, l, kg or another short unit. CompatibleTypeIds: asset types it fits (empty: any).</summary>
public sealed record PartRequest(
    string? Number, string? Name, string? Description, string? Unit, string? Category, IReadOnlyList<Guid>? CompatibleTypeIds, decimal? UnitCost);

public sealed record PartResponse(
    Guid Id, string Number, string Name, string Description, string Unit, string Category, IReadOnlyList<Guid> CompatibleTypeIds,
    decimal UnitCost, bool Active, decimal OnHand, decimal Reserved, decimal Available, DateTimeOffset UpdatedAt, uint Version,
    string? CannotArchiveReason);

public sealed record PartPage(IReadOnlyList<PartResponse> Items, int Total, int Page, int PageSize);

public sealed record StoreRequest(Guid? SiteId, string? Name, bool? Active);

public sealed record StoreResponse(Guid Id, Guid SiteId, string SiteName, string Name, bool Active, int Parts, int LowParts);

/// <summary>Reorder settings and bin for a part in a store.</summary>
public sealed record StockSettingsRequest(decimal? MinLevel, decimal? ReorderQuantity, string? Bin);

public sealed record PartRef(Guid Id, string Number, string Name, string Unit);

public sealed record StoreRef(Guid Id, string Name, Guid SiteId);

public sealed record StockLevelResponse(
    PartRef Part, StoreRef Store, decimal OnHand, decimal Reserved, decimal Available, decimal MinLevel, decimal ReorderQuantity, string Bin,
    bool Low, DateTimeOffset UpdatedAt);

/// <summary>Receive into a store (e.g. a delivery). UnitCost is optional and kept on the movement.</summary>
public sealed record ReceiveRequest(Guid? StoreId, Guid? PartId, decimal? Quantity, decimal? UnitCost, string? Note);

/// <summary>Issue out of a store, optionally to a work order (by id).</summary>
public sealed record IssueRequest(Guid? StoreId, Guid? PartId, decimal? Quantity, Guid? WorkOrderId, string? Note);

/// <summary>Return unused parts to a store, optionally from a work order.</summary>
public sealed record ReturnRequest(Guid? StoreId, Guid? PartId, decimal? Quantity, Guid? WorkOrderId, string? Note);

/// <summary>Corrects on hand: either the counted quantity (CountedQuantity) or a signed change (Change). Reason is required.</summary>
public sealed record AdjustRequest(Guid? StoreId, Guid? PartId, decimal? CountedQuantity, decimal? Change, string? Reason);

public sealed record TransferRequest(Guid? FromStoreId, Guid? ToStoreId, Guid? PartId, decimal? Quantity, string? Note);

/// <summary>
/// A ledger line. Kind: receive, issue, return, adjust, transfer_out, transfer_in. Quantity is the signed
/// change of on hand.
/// </summary>
public sealed record MovementResponse(
    Guid Id, DateTimeOffset At, MovementKind Kind, PartRef Part, StoreRef Store, decimal Quantity, decimal OnHandAfter, decimal? UnitCost,
    string Reason, Guid? WorkOrderId, string? WorkOrderNumber, Guid? PurchaseRequestId, Guid? TransferId, string ByName);

public sealed record MovementPage(IReadOnlyList<MovementResponse> Items, int Total, int Page, int PageSize);

/// <summary>What a stock change answered: the level after it and the ledger line(s) it wrote.</summary>
public sealed record StockChangeResponse(IReadOnlyList<StockLevelResponse> Levels, IReadOnlyList<MovementResponse> Movements);

/// <summary>Plans a part on a work order: reserves Quantity in the store.</summary>
public sealed record PartLineRequest(Guid? PartId, Guid? StoreId, decimal? Quantity);

/// <summary>Changes a planned line: the planned quantity (reserves more or releases some), and/or the quantity actually used.</summary>
public sealed record PartLineUpdateRequest(decimal? Quantity, decimal? UsedQuantity);

/// <summary>State: planned (reserved), issued (taken when the work order completed) or released (work order cancelled).</summary>
public sealed record PartLineResponse(
    Guid Id, Guid WorkOrderId, PartRef Part, StoreRef Store, decimal Planned, decimal? Used, PartLineState State, decimal Issued,
    string AddedByName, DateTimeOffset AddedAt, string? CannotChangeReason);

public sealed record WorkOrderPartsResponse(Guid WorkOrderId, string Number, IReadOnlyList<PartLineResponse> Lines, string? CannotPlanReason);

public sealed record PurchaseLineRequest(Guid? PartId, decimal? Quantity, decimal? UnitCost);

public sealed record PurchaseRequestRequest(Guid? StoreId, IReadOnlyList<PurchaseLineRequest>? Lines, string? Note);

public sealed record ReasonRequest(string? Reason);

public sealed record PurchaseLineResponse(PartRef Part, decimal Quantity, decimal UnitCost, decimal Total);

/// <summary>
/// Status: draft, submitted, approved, rejected, received. Actions: submit, approve, reject, receive, each
/// with the reason it can't be done now (or null).
/// </summary>
public sealed record PurchaseRequestResponse(
    Guid Id, string Number, StoreRef Store, PurchaseStatus Status, IReadOnlyList<PurchaseLineResponse> Lines, decimal Total, string Note,
    string RequestedByName, string? DecidedByName, string? RejectReason, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    DateTimeOffset? SubmittedAt, DateTimeOffset? DecidedAt, DateTimeOffset? ReceivedAt, string? CannotEditReason, IReadOnlyList<ActionOption> Actions);

public sealed record ActionOption(string Action, string? CannotReason);

public sealed record PurchasePage(IReadOnlyList<PurchaseRequestResponse> Items, int Total, int Page, int PageSize);
