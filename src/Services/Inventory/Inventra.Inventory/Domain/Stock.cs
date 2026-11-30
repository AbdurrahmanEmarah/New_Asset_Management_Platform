namespace Inventra.Inventory.Domain;

/// <summary>
/// A part in a store: on hand, reserved for work orders, and the reorder settings. Free stock is
/// on hand minus reserved. Every change of OnHand comes with a <see cref="StockMovement"/>.
/// </summary>
public sealed class StockLevel
{
    public const int BinMax = 40;

    private StockLevel() { }

    public Guid TenantId { get; private set; }
    public Guid StoreId { get; private set; }
    public Guid PartId { get; private set; }
    public decimal OnHand { get; private set; }
    public decimal Reserved { get; private set; }
    public decimal MinLevel { get; private set; }
    public decimal ReorderQuantity { get; private set; }
    public string Bin { get; private set; } = "";
    public DateTimeOffset UpdatedAt { get; private set; }

    public decimal Available => OnHand - Reserved;

    /// <summary>Free stock is below the minimum level (and a minimum is set).</summary>
    public bool IsLow => MinLevel > 0 && Available < MinLevel;

    public void Configure(decimal minLevel, decimal reorderQuantity, string bin, DateTimeOffset now) =>
        (MinLevel, ReorderQuantity, Bin, UpdatedAt) = (minLevel, reorderQuantity, bin.Trim(), now);

    /// <summary>Why on hand can't change by this much (it would go below zero), or null.</summary>
    public string? CannotChangeReason(decimal delta, Part part, Store store) =>
        OnHand + delta < 0
            ? $"Only {OnHand:0.###} {part.Unit} of {part.Number} {part.Name} are on hand in {store.Name}, so {-delta:0.###} can't be taken out."
            : null;

    /// <summary>Why this much can't be reserved (not enough free stock), or null.</summary>
    public string? CannotReserveReason(decimal quantity, Part part, Store store) =>
        quantity > Available
            ? $"Only {Math.Max(Available, 0):0.###} {part.Unit} of {part.Number} {part.Name} are free in {store.Name} ({Reserved:0.###} reserved for other work). Plan less, choose another store, or receive more first."
            : null;

    public void Change(decimal delta, DateTimeOffset now) => (OnHand, UpdatedAt) = (OnHand + delta, now);

    public void Reserve(decimal delta, DateTimeOffset now) => (Reserved, UpdatedAt) = (Math.Max(0, Reserved + delta), now);
}

public enum MovementKind
{
    Receive,
    Issue,
    Return,
    Adjust,
    TransferOut,
    TransferIn,
}

/// <summary>
/// One line of the stock ledger. Append-only: nothing ever changes or deletes a movement.
/// Quantity is the signed change of on hand; OnHandAfter is the level right after it.
/// </summary>
public sealed class StockMovement
{
    private StockMovement() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public DateTimeOffset At { get; private set; }
    public MovementKind Kind { get; private set; }
    public Guid PartId { get; private set; }
    public Guid StoreId { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal OnHandAfter { get; private set; }
    public decimal? UnitCost { get; private set; }
    public string Reason { get; private set; } = "";
    public Guid? WorkOrderId { get; private set; }
    public string? WorkOrderNumber { get; private set; }
    public Guid? PurchaseRequestId { get; private set; }

    /// <summary>The two halves of a transfer share this id.</summary>
    public Guid? TransferId { get; private set; }
    public string ByName { get; private set; } = "";

    public static StockMovement Record(Guid tenantId, MovementKind kind, Guid partId, Guid storeId, decimal quantity, decimal onHandAfter,
        string reason, string byName, DateTimeOffset at, decimal? unitCost = null, Guid? workOrderId = null, string? workOrderNumber = null,
        Guid? purchaseRequestId = null, Guid? transferId = null) => new()
    {
        Id = Guid.CreateVersion7(at),
        TenantId = tenantId,
        At = at,
        Kind = kind,
        PartId = partId,
        StoreId = storeId,
        Quantity = quantity,
        OnHandAfter = onHandAfter,
        UnitCost = unitCost,
        Reason = reason.Length > 500 ? reason[..500] : reason,
        WorkOrderId = workOrderId,
        WorkOrderNumber = workOrderNumber,
        PurchaseRequestId = purchaseRequestId,
        TransferId = transferId,
        ByName = byName,
    };
}

/// <summary>StockLow was announced for this part in this store on this day (so it is, once a day).</summary>
public sealed class LowStockNotice
{
    public Guid TenantId { get; set; }
    public Guid StoreId { get; set; }
    public Guid PartId { get; set; }
    public DateOnly OnDate { get; set; }
}
