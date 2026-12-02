using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Inventory.Data;
using Inventra.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;
using static Inventra.Inventory.Api.Rules;

namespace Inventra.Inventory.Api;

/// <summary>Stock levels and the movement ledger. Every movement needs inventory.manage at the store's site.</summary>
public static class StockEndpoints
{
    public static RouteGroupBuilder MapStockEndpoints(this RouteGroupBuilder app)
    {
        var stock = app.MapGroup("/stock").WithTags("Stock");
        stock.MapGet("/", ListLevels).RequirePermission(Read, Manage).Produces<List<StockLevelResponse>>()
            .WithSummary("Stock levels at the caller's stores. Filter by storeId, partId, siteId and low=true (free stock below the minimum).");
        stock.MapPut("/{storeId:guid}/{partId:guid}", Configure).RequirePermission(Manage).Produces<StockLevelResponse>().ProducesValidationProblem().ProducesProblem(404)
            .WithSummary("Sets the minimum level, reorder quantity and bin location of a part in a store.");

        var movements = app.MapGroup("/movements").WithTags("Stock movements");
        movements.MapGet("/", ListMovements).RequirePermission(Read, Manage).Produces<MovementPage>()
            .WithSummary("The stock ledger, newest first. Filter by storeId, partId, workOrderId and kind (receive, issue, return, adjust, transfer, transfer_out, transfer_in).");
        movements.MapPost("/receive", Receive).RequirePermission(Manage).Produces<StockChangeResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        movements.MapPost("/issue", Issue).RequirePermission(Manage).Produces<StockChangeResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        movements.MapPost("/return", Return).RequirePermission(Manage).Produces<StockChangeResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        movements.MapPost("/adjust", Adjust).RequirePermission(Manage).Produces<StockChangeResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        movements.MapPost("/transfer", Transfer).RequirePermission(Manage).Produces<StockChangeResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        return app;
    }

    internal static async Task<IResult> ListLevels(Guid? storeId, Guid? partId, Guid? siteId, bool? low, ClientCaller caller, InventoryDbContext db, CancellationToken ct)
    {
        var stores = VisibleStores(db, caller).AsNoTracking();
        if (storeId is { } s) stores = stores.Where(x => x.Id == s);
        if (siteId is { } site) stores = stores.Where(x => x.SiteId == site);
        var storeList = await stores.ToDictionaryAsync(x => x.Id, ct);
        var ids = storeList.Keys.ToList();
        var levels = db.StockLevels.AsNoTracking().Where(l => ids.Contains(l.StoreId));
        if (partId is { } p) levels = levels.Where(l => l.PartId == p);
        if (low == true) levels = levels.Where(l => l.MinLevel > 0 && l.OnHand - l.Reserved < l.MinLevel);
        var rows = await levels.Take(1000).ToListAsync(ct);
        var partIds = rows.Select(r => r.PartId).Distinct().ToList();
        var parts = await db.Parts.AsNoTracking().Where(x => partIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        return TypedResults.Ok(rows.Select(r => Level(r, parts[r.PartId], storeList[r.StoreId]))
            .OrderBy(r => r.Store.Name).ThenBy(r => r.Part.Number).ToList());
    }

    private static async Task<(Store? Store, Part? Part, IResult? Problem)> FindAsync(Guid? storeId, Guid? partId, ClientCaller caller, InventoryDbContext db,
        CancellationToken ct, string storeField = "storeId", bool forMove = true)
    {
        var errors = new FieldErrors();
        if (storeId is null) errors.Add(storeField, "Choose the store.");
        if (partId is null) errors.Add("partId", "Choose the part.");
        if (errors.Any) return (null, null, errors.ToResult());
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null || !CanSee(caller, store)) return (null, null, NoSuchStore());
        if (!caller.HasAt(Manage, store.SiteId)) return (null, null, Problems.Forbidden(NeedManage("move stock in this store")));
        var part = await db.Parts.AsNoTracking().FirstOrDefaultAsync(p => p.Id == partId, ct);
        if (part is null) return (null, null, NoSuchPart());
        if (forMove && store.CannotMoveStockReason() is { } closed) return (null, null, Problems.Conflict(closed));
        return (store, part, null);
    }

    internal static async Task<IResult> Configure(Guid storeId, Guid partId, StockSettingsRequest request, ClientCaller caller, InventoryDbContext db,
        IDbContextOutbox<InventoryDbContext> outbox, Ledger ledger, CancellationToken ct)
    {
        var (store, part, problem) = await FindAsync(storeId, partId, caller, db, ct, forMove: false);
        if (problem is not null) return problem;
        var errors = new FieldErrors();
        if (QuantityProblem(request.MinLevel ?? 0, part, allowZero: true) is { } m) errors.Add("minLevel", m);
        if (QuantityProblem(request.ReorderQuantity ?? 0, part, allowZero: true) is { } r) errors.Add("reorderQuantity", r);
        if (request.Bin?.Trim().Length > StockLevel.BinMax) errors.Add("bin", $"Use {StockLevel.BinMax} characters or fewer, e.g. A-03-2.");
        if (errors.Any) return errors.ToResult();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var level = await db.LockStockAsync(caller.TenantId, store!.Id, part!.Id, ledger.Now, ct);
        level.Configure(request.MinLevel ?? 0, request.ReorderQuantity ?? 0, request.Bin ?? "", ledger.Now);
        await ledger.ReserveAsync(part, store, 0, ct); // announces StockLow if the new minimum is above free stock
        await outbox.PublishAsync(caller.Activity(Service, "stock.configured", "part", part.Id,
            $"Set {part.Number} in {store.Name}: minimum {level.MinLevel:0.###}, reorder {level.ReorderQuantity:0.###} {part.Unit}, bin {(level.Bin.Length > 0 ? level.Bin : "none")}.", ledger.Now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Ok(Level(level, part, store));
    }

    internal static async Task<IResult> ListMovements(Guid? storeId, Guid? partId, Guid? workOrderId, string? kind, int? page, int? pageSize,
        ClientCaller caller, InventoryDbContext db, CancellationToken ct)
    {
        var stores = await VisibleStores(db, caller).AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        var ids = stores.Keys.ToList();
        var query = db.Movements.AsNoTracking().Where(m => ids.Contains(m.StoreId));
        if (storeId is { } s) query = query.Where(m => m.StoreId == s);
        if (partId is { } p) query = query.Where(m => m.PartId == p);
        if (workOrderId is { } w) query = query.Where(m => m.WorkOrderId == w);
        if (!string.IsNullOrWhiteSpace(kind))
        {
            if (kind.Trim().Equals("transfer", StringComparison.OrdinalIgnoreCase))
                query = query.Where(m => m.Kind == MovementKind.TransferOut || m.Kind == MovementKind.TransferIn); // both halves of each transfer
            else if (!Enum.TryParse<MovementKind>(kind.Replace("_", ""), true, out var k) || int.TryParse(kind, out _))
                return new FieldErrors().Add("kind", "Use receive, issue, return, adjust, transfer (both halves), transfer_out or transfer_in.").ToResult();
            else query = query.Where(m => m.Kind == k);
        }

        var size = Math.Clamp(pageSize ?? 50, 1, 200);
        var number = Math.Max(page ?? 1, 1);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(m => m.At).ThenByDescending(m => m.Id).Skip((number - 1) * size).Take(size).ToListAsync(ct);
        var partIds = rows.Select(r => r.PartId).Distinct().ToList();
        var parts = await db.Parts.AsNoTracking().Where(x => partIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        return TypedResults.Ok(new MovementPage(rows.Select(m => Movement(m, parts[m.PartId], stores[m.StoreId])).ToList(), total, number, size));
    }

    private static string? NoteProblem(string? note, FieldErrors errors, string field = "note", bool required = false, string example = "")
    {
        if (required && string.IsNullOrWhiteSpace(note)) errors.Add(field, $"Say why{example} (up to 500 characters).");
        else if (note?.Trim().Length > 500) errors.Add(field, "Use 500 characters or fewer.");
        return null;
    }

    private static async Task<(Guid? Id, string? Number, IResult? Problem)> WorkOrderAsync(Guid? id, InventoryDbContext db, CancellationToken ct)
    {
        if (id is null) return (null, null, null);
        var w = await db.WorkOrders.AsNoTracking().FirstOrDefaultAsync(x => x.WorkOrderId == id, ct);
        return w is null
            ? (null, null, new FieldErrors().Add("workOrderId", "Inventory doesn't know this work order yet. Check the id, or try again in a few seconds.").ToResult())
            : (w.WorkOrderId, w.Number, null);
    }

    private static async Task<IResult> SimpleMoveAsync(MovementKind kind, Guid? storeId, Guid? partId, decimal? quantity, bool outward, string reason,
        string action, Func<Part, Store, decimal, string> details, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, Ledger ledger,
        CancellationToken ct, FieldErrors? errors = null, decimal? unitCost = null, Guid? workOrderId = null)
    {
        var (store, part, problem) = await FindAsync(storeId, partId, caller, db, ct);
        if (problem is not null) return problem;
        errors ??= new FieldErrors();
        if (QuantityProblem(quantity, part) is { } q) errors.Add("quantity", q);
        if (part!.CannotUseReason() is { } archived && !outward) errors.Add("partId", archived);
        var (woId, woNumber, woProblem) = await WorkOrderAsync(workOrderId, db, ct);
        if (woProblem is not null) return woProblem;
        if (errors.Any) return errors.ToResult();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var delta = outward ? -quantity!.Value : quantity!.Value;
        var (level, movement) = await ledger.MoveAsync(part, store!, kind, delta, reason.Trim(), caller.ActorName, ct, unitCost, woId, woNumber);
        await outbox.PublishAsync(caller.Activity(Service, action, "part", part.Id, details(part, store!, quantity.Value) + (woNumber is null ? "" : $" Work order {woNumber}.")
            + (reason.Trim().Length > 0 ? $" {reason.Trim()}" : ""), ledger.Now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Ok(new StockChangeResponse([Level(level, part, store!)], [Movement(movement, part, store!)]));
    }

    internal static Task<IResult> Receive(ReceiveRequest r, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, Ledger ledger, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (r.UnitCost is < 0 or > 10_000_000m) errors.Add("unitCost", "Enter the cost of one unit, from 0 to 10,000,000.");
        NoteProblem(r.Note, errors);
        return SimpleMoveAsync(MovementKind.Receive, r.StoreId, r.PartId, r.Quantity, false, r.Note ?? "", "stock.received",
            (p, s, q) => $"Received {q:0.###} {p.Unit} of {p.Number} {p.Name} into {s.Name}.", caller, db, outbox, ledger, ct, errors, r.UnitCost);
    }

    internal static Task<IResult> Issue(IssueRequest r, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, Ledger ledger, CancellationToken ct)
    {
        var errors = new FieldErrors();
        NoteProblem(r.Note, errors);
        return SimpleMoveAsync(MovementKind.Issue, r.StoreId, r.PartId, r.Quantity, true, r.Note ?? "", "stock.issued",
            (p, s, q) => $"Issued {q:0.###} {p.Unit} of {p.Number} {p.Name} from {s.Name}.", caller, db, outbox, ledger, ct, errors, workOrderId: r.WorkOrderId);
    }

    internal static Task<IResult> Return(ReturnRequest r, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, Ledger ledger, CancellationToken ct)
    {
        var errors = new FieldErrors();
        NoteProblem(r.Note, errors);
        return SimpleMoveAsync(MovementKind.Return, r.StoreId, r.PartId, r.Quantity, false, r.Note ?? "", "stock.returned",
            (p, s, q) => $"Returned {q:0.###} {p.Unit} of {p.Number} {p.Name} to {s.Name}.", caller, db, outbox, ledger, ct, errors, workOrderId: r.WorkOrderId);
    }

    internal static async Task<IResult> Adjust(AdjustRequest r, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, Ledger ledger,
        CancellationToken ct)
    {
        var (store, part, problem) = await FindAsync(r.StoreId, r.PartId, caller, db, ct);
        if (problem is not null) return problem;
        var errors = new FieldErrors();
        NoteProblem(r.Reason, errors, "reason", required: true, " the stock is corrected, e.g. Stock count 30 Nov");
        if (r.CountedQuantity is null == r.Change is null)
            errors.Add("countedQuantity", "Give either the counted quantity or the change (+ or −), not both.");
        else if (r.CountedQuantity is { } counted && QuantityProblem(counted, part, allowZero: true) is { } cq) errors.Add("countedQuantity", cq);
        else if (r.Change is { } change && (change == 0 || QuantityProblem(Math.Abs(change), part) is not null))
            errors.Add("change", QuantityProblem(Math.Abs(change), part) ?? "Enter a change other than 0, e.g. -2 or 5.");
        if (errors.Any) return errors.ToResult();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var current = await db.LockStockAsync(caller.TenantId, store!.Id, part!.Id, ledger.Now, ct);
        var delta = r.Change ?? r.CountedQuantity!.Value - current.OnHand;
        if (delta == 0) return Problems.Conflict($"{store.Name} already has {current.OnHand:0.###} {part.Unit} of {part.Number}, so nothing changes.");
        var (level, movement) = await ledger.MoveAsync(part, store, MovementKind.Adjust, delta, r.Reason!.Trim(), caller.ActorName, ct);
        await outbox.PublishAsync(caller.Activity(Service, "stock.adjusted", "part", part.Id,
            $"Adjusted {part.Number} in {store.Name} by {delta:+0.###;-0.###} {part.Unit} to {level.OnHand:0.###}. Reason: {r.Reason.Trim()}", ledger.Now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Ok(new StockChangeResponse([Level(level, part, store)], [Movement(movement, part, store)]));
    }

    internal static async Task<IResult> Transfer(TransferRequest r, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, Ledger ledger,
        CancellationToken ct)
    {
        var (from, part, problem) = await FindAsync(r.FromStoreId, r.PartId, caller, db, ct, "fromStoreId");
        if (problem is not null) return problem;
        var (to, _, toProblem) = await FindAsync(r.ToStoreId, r.PartId, caller, db, ct, "toStoreId");
        if (toProblem is not null) return toProblem;
        var errors = new FieldErrors();
        if (from!.Id == to!.Id) errors.Add("toStoreId", "Choose a different store to transfer to.");
        if (QuantityProblem(r.Quantity, part) is { } q) errors.Add("quantity", q);
        NoteProblem(r.Note, errors);
        if (errors.Any) return errors.ToResult();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var transferId = Guid.CreateVersion7(ledger.Now);
        var note = r.Note?.Trim() ?? "";
        // Lock in a fixed order (by store id), so two opposite transfers at once can't deadlock.
        var first = from.Id.CompareTo(to.Id) < 0 ? from : to;
        await db.LockStockAsync(caller.TenantId, first.Id, part!.Id, ledger.Now, ct);
        var (outLevel, outMove) = await ledger.MoveAsync(part, from, MovementKind.TransferOut, -r.Quantity!.Value, note, caller.ActorName, ct, transferId: transferId);
        var (inLevel, inMove) = await ledger.MoveAsync(part, to, MovementKind.TransferIn, r.Quantity.Value, note, caller.ActorName, ct, transferId: transferId);
        await outbox.PublishAsync(caller.Activity(Service, "stock.transferred", "part", part.Id,
            $"Moved {r.Quantity:0.###} {part.Unit} of {part.Number} from {from.Name} to {to.Name}.{(note.Length > 0 ? $" {note}" : "")}", ledger.Now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Ok(new StockChangeResponse([Level(outLevel, part, from), Level(inLevel, part, to)], [Movement(outMove, part, from), Movement(inMove, part, to)]));
    }
}
