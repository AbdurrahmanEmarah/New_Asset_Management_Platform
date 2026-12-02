using System.Net.Http.Json;
using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Inventory.Data;
using Inventra.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;
using static Inventra.Inventory.Api.Rules;

namespace Inventra.Inventory.Api;

/// <summary>What Work Orders says about one work order, for the moment before its first event arrives here.</summary>
public sealed record WorkOrderFacts(Guid Id, string Number, string Title, Guid? SiteId, string Status, WorkOrderPerson? Assignee, DateTimeOffset UpdatedAt,
    WorkOrderAsset? Asset = null);

public sealed record WorkOrderAsset(Guid Id, string Tag);

public sealed record WorkOrderPerson(Guid UserId, string Name);

public enum LookupResult { Found, NotFound, Unavailable }

/// <summary>Asks Work Orders (GET /workorders/{id}) with the caller's own token, so Work Orders applies its own visibility rules.</summary>
public interface IWorkOrderLookup
{
    Task<(LookupResult Result, WorkOrderFacts? WorkOrder)> FindAsync(HttpContext http, Guid workOrderId, CancellationToken ct);
}

internal sealed class WorkOrdersServiceLookup(HttpClient http, ILogger<WorkOrdersServiceLookup> log) : IWorkOrderLookup
{
    public async Task<(LookupResult, WorkOrderFacts?)> FindAsync(HttpContext context, Guid workOrderId, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/workorders/{workOrderId}");
            request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
            var pass = context.Request.Headers["X-Support-Pass"].ToString();
            if (pass.Length > 0) request.Headers.TryAddWithoutValidation("X-Support-Pass", pass);
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return (LookupResult.NotFound, null);
            if (!response.IsSuccessStatusCode)
            {
                log.LogWarning("Work Orders answered {Status} for work order {WorkOrderId}; treating it as not loaded yet.", (int)response.StatusCode, workOrderId);
                return (LookupResult.Unavailable, null);
            }

            return (LookupResult.Found, await response.Content.ReadFromJsonAsync<WorkOrderFacts>(ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Couldn't reach Work Orders for work order {WorkOrderId}; treating it as not loaded yet.", workOrderId);
            return (LookupResult.Unavailable, null);
        }
    }
}

/// <summary>
/// Parts planned on work orders. Inventory owns them: a line reserves stock in its store, is issued when
/// the work order completes, and is released when it's cancelled. Work Orders doesn't hold or call for
/// part lines; Inventory follows its events.
/// </summary>
public static class WorkOrderPartsEndpoints
{
    public static RouteGroupBuilder MapWorkOrderPartsEndpoints(this RouteGroupBuilder app)
    {
        var parts = app.MapGroup("/work-orders/{workOrderId:guid}/parts").WithTags("Work order parts");
        parts.MapGet("/", List).Produces<WorkOrderPartsResponse>().ProducesProblem(404).ProducesProblem(409);
        parts.MapPost("/", Add).Produces<WorkOrderPartsResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409)
            .WithSummary("Plans a part on the work order and reserves it in the store. Refused (409) if not enough is free.");
        parts.MapPut("/{lineId:guid}", Update).Produces<WorkOrderPartsResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409)
            .WithSummary("Changes the planned quantity (reserving more or releasing some) and/or records the quantity used. Completing the work order issues the used quantity, or the planned one if none was recorded.");
        parts.MapDelete("/{lineId:guid}", Remove).Produces<WorkOrderPartsResponse>().ProducesProblem(404).ProducesProblem(409);
        return app;
    }

    private static readonly string[] WorkPermissions = ["workorders.read", "workorders.request", "workorders.approve", "workorders.assign", "workorders.complete"];

    private static bool CanView(ClientCaller c, WorkOrderCopy w) =>
        c.IsSupport || WorkPermissions.Any(p => c.HasAt(p, w.SiteId)) || c.HasAt(Read, w.SiteId) || c.HasAt(Manage, w.SiteId);

    /// <summary>Who plans parts: planners at the work order's site, its assignee, or someone who manages inventory there.</summary>
    private static string? CannotPlanReason(ClientCaller c, WorkOrderCopy w) =>
        c.HasAt("workorders.assign", w.SiteId) || c.HasAt(Manage, w.SiteId) || (c.Has("workorders.complete") && c.Info.UserId is { } me && w.AssigneeId == me)
            ? null
            : $"Only the person assigned to {w.Number}, a planner at its site, or someone who manages inventory there can plan its parts.";

    private static IResult NoSuchWorkOrder() => Problems.NotFound("No work order has this id, or you can't see it.");

    /// <summary>The work order, from Inventory's copy or, the first time, from Work Orders itself.</summary>
    private static async Task<(WorkOrderCopy? W, IResult? Problem)> WorkOrderAsync(Guid id, HttpContext http, ClientCaller caller, InventoryDbContext db,
        IWorkOrderLookup lookup, CancellationToken ct)
    {
        var w = await db.WorkOrders.AsNoTracking().FirstOrDefaultAsync(x => x.WorkOrderId == id, ct);
        if (w is null)
        {
            var (result, facts) = await lookup.FindAsync(http, id, ct);
            if (result == LookupResult.NotFound) return (null, NoSuchWorkOrder());
            if (result == LookupResult.Unavailable || facts is null)
                return (null, Problems.Conflict("This work order is still being loaded into inventory. Try again in a few seconds."));
            await db.UpsertWorkOrderAsync(caller.TenantId, facts.Id, facts.Number, facts.Title, facts.SiteId, facts.Status, facts.Assignee?.UserId, facts.UpdatedAt, ct, facts.Asset?.Id, facts.Asset?.Tag ?? "");
            w = await db.WorkOrders.AsNoTracking().FirstAsync(x => x.WorkOrderId == id, ct);
        }

        return CanView(caller, w) ? (w, null) : (null, NoSuchWorkOrder());
    }

    private static async Task<WorkOrderPartsResponse> ResponseAsync(WorkOrderCopy w, ClientCaller caller, InventoryDbContext db, CancellationToken ct)
    {
        var lines = await db.PartLines.AsNoTracking().Where(l => l.WorkOrderId == w.WorkOrderId).OrderBy(l => l.AddedAt).ThenBy(l => l.Id).ToListAsync(ct);
        var partIds = lines.Select(l => l.PartId).Distinct().ToList();
        var storeIds = lines.Select(l => l.StoreId).Distinct().ToList();
        var parts = await db.Parts.AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var stores = await db.Stores.AsNoTracking().Where(s => storeIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var cannot = w.CannotPlanPartsReason() ?? CannotPlanReason(caller, w);
        return new WorkOrderPartsResponse(w.WorkOrderId, w.Number,
            lines.Select(l => new PartLineResponse(l.Id, l.WorkOrderId, Ref(parts[l.PartId]), Ref(stores[l.StoreId]), l.Planned, l.Used, l.State, l.Issued,
                l.AddedByName, l.AddedAt, l.CannotChangeReason() ?? cannot)).ToList(),
            cannot);
    }

    internal static async Task<IResult> List(Guid workOrderId, HttpContext http, ClientCaller caller, InventoryDbContext db, IWorkOrderLookup lookup, CancellationToken ct)
    {
        var (w, problem) = await WorkOrderAsync(workOrderId, http, caller, db, lookup, ct);
        return w is null ? problem! : TypedResults.Ok(await ResponseAsync(w, caller, db, ct));
    }

    private static async Task<(WorkOrderCopy? W, IResult? Problem)> ForChangeAsync(Guid workOrderId, HttpContext http, ClientCaller caller, InventoryDbContext db,
        IWorkOrderLookup lookup, CancellationToken ct)
    {
        var (w, problem) = await WorkOrderAsync(workOrderId, http, caller, db, lookup, ct);
        if (w is null) return (null, problem);
        if (CannotPlanReason(caller, w) is { } who) return (null, Problems.Forbidden(who));
        if (w.CannotPlanPartsReason() is { } why) return (null, Problems.Conflict(why));
        return (w, null);
    }

    internal static async Task<IResult> Add(Guid workOrderId, PartLineRequest request, HttpContext http, ClientCaller caller, InventoryDbContext db,
        IDbContextOutbox<InventoryDbContext> outbox, IWorkOrderLookup lookup, Ledger ledger, CancellationToken ct)
    {
        var (w, problem) = await ForChangeAsync(workOrderId, http, caller, db, lookup, ct);
        if (w is null) return problem!;
        var errors = new FieldErrors();
        if (request.PartId is null) errors.Add("partId", "Choose the part.");
        if (request.StoreId is null) errors.Add("storeId", "Choose the store it comes from.");
        if (errors.Any) return errors.ToResult();
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.StoreId, ct);
        if (store is null || !CanSee(caller, store)) return NoSuchStore();
        var part = await db.Parts.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.PartId, ct);
        if (part is null) return NoSuchPart();
        if (part.CannotUseReason() is { } archived) errors.Add("partId", archived);
        if (store.CannotMoveStockReason() is { } closed) errors.Add("storeId", closed);
        if (QuantityProblem(request.Quantity, part) is { } q) errors.Add("quantity", q);
        if (errors.Any) return errors.ToResult();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ledger.ReserveAsync(part, store, request.Quantity!.Value, ct);
        var line = PartLine.Plan(caller.TenantId, w.WorkOrderId, part.Id, store.Id, request.Quantity.Value, caller.ActorName, ledger.Now);
        db.PartLines.Add(line);
        await outbox.PublishAsync(caller.Activity(Service, "workorder_part.planned", "part", part.Id,
            $"Planned {line.Planned:0.###} {part.Unit} of {part.Number} {part.Name} from {store.Name} for {w.Number} (reserved).", ledger.Now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Ok(await ResponseAsync(w, caller, db, ct));
    }

    internal static async Task<IResult> Update(Guid workOrderId, Guid lineId, PartLineUpdateRequest request, HttpContext http, ClientCaller caller,
        InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, IWorkOrderLookup lookup, Ledger ledger, CancellationToken ct)
    {
        var (w, problem) = await ForChangeAsync(workOrderId, http, caller, db, lookup, ct);
        if (w is null) return problem!;
        var line = await db.PartLines.FirstOrDefaultAsync(l => l.Id == lineId && l.WorkOrderId == workOrderId, ct);
        if (line is null) return Problems.NotFound($"{w.Number} has no part line with this id. Reload it.");
        if (line.CannotChangeReason() is { } why) return Problems.Conflict(why);
        var part = await db.Parts.AsNoTracking().FirstAsync(p => p.Id == line.PartId, ct);
        var store = await db.Stores.AsNoTracking().FirstAsync(s => s.Id == line.StoreId, ct);
        var errors = new FieldErrors();
        if (request.Quantity is null && request.UsedQuantity is null) errors.Add("quantity", "Give the new planned quantity, the used quantity, or both.");
        if (request.Quantity is not null && QuantityProblem(request.Quantity, part) is { } q) errors.Add("quantity", q);
        if (request.UsedQuantity is not null && QuantityProblem(request.UsedQuantity, part, allowZero: true) is { } u) errors.Add("usedQuantity", u);
        if (errors.Any) return errors.ToResult();
        var planned = request.Quantity ?? line.Planned;
        if (request.UsedQuantity is { } used && used > planned)
            return new FieldErrors().Add("usedQuantity", $"Only {planned:0.###} {part.Unit} are planned on this line. Raise the planned quantity first, so the extra is reserved.").ToResult();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (planned != line.Planned) await ledger.ReserveAsync(part, store, planned - line.Planned, ct);
        var before = line.Planned;
        line.ChangePlanned(planned);
        if (request.UsedQuantity is not null) line.SetUsed(request.UsedQuantity);
        else if (line.Used > planned) line.SetUsed(planned);
        await outbox.PublishAsync(caller.Activity(Service, "workorder_part.changed", "part", part.Id,
            $"Changed {part.Number} on {w.Number}: planned {before:0.###} → {planned:0.###} {part.Unit}{(line.Used is { } x ? $", used {x:0.###}" : "")}.", ledger.Now));
        return await SaveAsync(outbox, ct, "Someone else changed this part line at the same moment. Reload it and try again.")
            ?? TypedResults.Ok(await ResponseAsync(w, caller, db, ct));
    }

    internal static async Task<IResult> Remove(Guid workOrderId, Guid lineId, HttpContext http, ClientCaller caller, InventoryDbContext db,
        IDbContextOutbox<InventoryDbContext> outbox, IWorkOrderLookup lookup, Ledger ledger, CancellationToken ct)
    {
        var (w, problem) = await ForChangeAsync(workOrderId, http, caller, db, lookup, ct);
        if (w is null) return problem!;
        var line = await db.PartLines.FirstOrDefaultAsync(l => l.Id == lineId && l.WorkOrderId == workOrderId, ct);
        if (line is null) return Problems.NotFound($"{w.Number} has no part line with this id. Reload it.");
        if (line.CannotChangeReason() is { } why) return Problems.Conflict(why);
        var part = await db.Parts.AsNoTracking().FirstAsync(p => p.Id == line.PartId, ct);
        var store = await db.Stores.AsNoTracking().FirstAsync(s => s.Id == line.StoreId, ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ledger.ReserveAsync(part, store, -line.Planned, ct);
        db.PartLines.Remove(line);
        await outbox.PublishAsync(caller.Activity(Service, "workorder_part.removed", "part", part.Id,
            $"Removed {part.Number} from {w.Number}; {line.Planned:0.###} {part.Unit} released in {store.Name}.", ledger.Now));
        return await SaveAsync(outbox, ct, "Someone else changed this part line at the same moment. Reload it and try again.")
            ?? TypedResults.Ok(await ResponseAsync(w, caller, db, ct));
    }
}
