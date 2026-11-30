using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Contracts.Inventory;
using Inventra.Inventory.Data;
using Inventra.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Inventra.Inventory.Api;

/// <summary>A stock change that would break a rule (e.g. on hand below zero). Answered with 409 and the sentence.</summary>
public sealed class StockRefusedException(string reason) : Exception(reason);

/// <summary>
/// The only way stock changes. Each change locks the part's level in the store (FOR UPDATE) inside the
/// caller's transaction, refuses anything that would take on hand below zero, writes the ledger line,
/// and announces StockLow (once a day per part and store) when free stock drops below the minimum.
/// </summary>
public sealed class Ledger(InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, TimeProvider clock)
{
    public DateTimeOffset Now { get; } = clock.GetUtcNow();

    public async Task<(StockLevel Level, StockMovement Movement)> MoveAsync(Part part, Store store, MovementKind kind, decimal delta, string reason,
        string byName, CancellationToken ct, decimal? unitCost = null, Guid? workOrderId = null, string? workOrderNumber = null,
        Guid? purchaseRequestId = null, Guid? transferId = null)
    {
        if (store.CannotMoveStockReason() is { } closed) throw new StockRefusedException(closed);
        var level = await db.LockStockAsync(part.TenantId, store.Id, part.Id, Now, ct);
        if (level.CannotChangeReason(delta, part, store) is { } why) throw new StockRefusedException(why);
        level.Change(delta, Now);
        var movement = StockMovement.Record(part.TenantId, kind, part.Id, store.Id, delta, level.OnHand, reason, byName, Now, unitCost,
            workOrderId, workOrderNumber, purchaseRequestId, transferId);
        db.Movements.Add(movement);
        await CheckLowAsync(level, part, store, ct);
        return (level, movement);
    }

    /// <summary>Reserves (positive) or releases (negative) stock for work orders. Reserving more than is free is refused.</summary>
    public async Task<StockLevel> ReserveAsync(Part part, Store store, decimal delta, CancellationToken ct)
    {
        var level = await db.LockStockAsync(part.TenantId, store.Id, part.Id, Now, ct);
        if (delta > 0 && level.CannotReserveReason(delta, part, store) is { } why) throw new StockRefusedException(why);
        level.Reserve(delta, Now);
        await CheckLowAsync(level, part, store, ct);
        return level;
    }

    private async Task CheckLowAsync(StockLevel level, Part part, Store store, CancellationToken ct)
    {
        if (!level.IsLow) return;
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        var first = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO low_stock_notices (tenant_id, store_id, part_id, on_date) VALUES ({part.TenantId}, {store.Id}, {part.Id}, {today})
            ON CONFLICT DO NOTHING
            """, ct);
        if (first == 0) return; // already announced today
        await outbox.PublishAsync(new StockLow(part.TenantId, store.Id, store.Name, store.SiteId, part.Id, part.Number, part.Name, part.Unit,
            level.Available, level.MinLevel, level.ReorderQuantity, today, Now));
    }
}

/// <summary>Shared checks for Inventory's endpoints.</summary>
internal static class Rules
{
    public const string Service = "inventory";
    public const string Read = "inventory.read";
    public const string Manage = "inventory.manage";
    public const string Approve = "purchasing.approve";
    public const decimal MaxQuantity = 1_000_000_000m;

    /// <summary>The caller sees this store: their roles grant inventory.read or inventory.manage at its site.</summary>
    public static bool CanSee(ClientCaller c, Store s) => c.HasAt(Read, s.SiteId) || c.HasAt(Manage, s.SiteId);

    public static IQueryable<Store> VisibleStores(InventoryDbContext db, ClientCaller c)
    {
        var read = c.SitesFor(Read);
        var manage = c.SitesFor(Manage);
        if ((c.Has(Read) && read is null) || (c.Has(Manage) && manage is null)) return db.Stores;
        var sites = (c.Has(Read) ? read!.AsEnumerable() : []).Concat(c.Has(Manage) ? manage!.AsEnumerable() : []).Distinct().ToList();
        return db.Stores.Where(s => sites.Contains(s.SiteId));
    }

    public static string NeedManage(string what = "do this") =>
        $"You need the \"Manage parts, stores and stock\" permission at this store's site to {what}. Ask your company's Owner or an Admin.";

    public static IResult NoSuchStore() => Problems.NotFound("No store has this id, or it's at a site your role doesn't cover.");

    public static IResult NoSuchPart() => Problems.NotFound("No part has this id in your company's catalogue.");

    /// <summary>A positive quantity in the part's unit: whole for "each", up to 3 decimals otherwise.</summary>
    public static string? QuantityProblem(decimal? quantity, Part? part, bool allowZero = false)
    {
        if (quantity is not { } q || q < 0 || (!allowZero && q == 0) || q > MaxQuantity)
            return allowZero ? "Enter a quantity from 0 to 1,000,000,000." : "Enter a quantity above 0 (up to 1,000,000,000).";
        if (decimal.Round(q, 3) != q) return "Use at most 3 decimals.";
        if (part is not null && IsCountable(part.Unit) && decimal.Truncate(q) != q) return $"{part.Number} is counted in {part.Unit}, so use a whole number.";
        return null;
    }

    public static bool IsCountable(string unit) => unit.Equals("each", StringComparison.OrdinalIgnoreCase) || unit.Equals("ea", StringComparison.OrdinalIgnoreCase)
        || unit.Equals("pcs", StringComparison.OrdinalIgnoreCase) || unit.Equals("pc", StringComparison.OrdinalIgnoreCase);

    public static PartRef Ref(Part p) => new(p.Id, p.Number, p.Name, p.Unit);

    public static StoreRef Ref(Store s) => new(s.Id, s.Name, s.SiteId);

    public static StockLevelResponse Level(StockLevel l, Part p, Store s) =>
        new(Ref(p), Ref(s), l.OnHand, l.Reserved, l.Available, l.MinLevel, l.ReorderQuantity, l.Bin, l.IsLow, l.UpdatedAt);

    public static MovementResponse Movement(StockMovement m, Part p, Store s) =>
        new(m.Id, m.At, m.Kind, Ref(p), Ref(s), m.Quantity, m.OnHandAfter, m.UnitCost, m.Reason, m.WorkOrderId, m.WorkOrderNumber, m.PurchaseRequestId,
            m.TransferId, m.ByName);

    /// <summary>Saves the change with its events in the transaction; a concurrency clash or a refused move answers 409.</summary>
    public static async Task<IResult?> SaveAsync(IDbContextOutbox<InventoryDbContext> outbox, CancellationToken ct, string clash = "Someone else changed this at the same moment. Reload it and try again.")
    {
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return Problems.Conflict(clash);
        }
    }
}
