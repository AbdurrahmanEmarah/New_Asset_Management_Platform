using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Inventory.Data;
using Inventra.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;
using static Inventra.Inventory.Api.Rules;

namespace Inventra.Inventory.Api;

/// <summary>
/// Purchase requests for a store. People who manage inventory at the store's site draft, submit and
/// receive them; people with purchasing.approve there approve or reject them. Receiving books the
/// quantities into the store as receive movements.
/// </summary>
public static class PurchaseEndpoints
{
    public static RouteGroupBuilder MapPurchaseEndpoints(this RouteGroupBuilder app)
    {
        var pr = app.MapGroup("/purchase-requests").WithTags("Purchase requests");
        pr.MapGet("/", List).RequirePermission(Read, Manage, Approve).Produces<PurchasePage>()
            .WithSummary("Purchase requests at the caller's sites, newest first. Filter by status and storeId.");
        pr.MapGet("/{id:guid}", Get).RequirePermission(Read, Manage, Approve).Produces<PurchaseRequestResponse>().ProducesProblem(404);
        pr.MapPost("/", Create).RequirePermission(Manage).Produces<PurchaseRequestResponse>(201).ProducesValidationProblem().ProducesProblem(404);
        pr.MapPut("/{id:guid}", Edit).RequirePermission(Manage).Produces<PurchaseRequestResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        pr.MapPost("/{id:guid}/submit", Submit).Produces<PurchaseRequestResponse>().ProducesProblem(404).ProducesProblem(409);
        pr.MapPost("/{id:guid}/approve", ApproveAsync).Produces<PurchaseRequestResponse>().ProducesProblem(404).ProducesProblem(409);
        pr.MapPost("/{id:guid}/reject", Reject).Produces<PurchaseRequestResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        pr.MapPost("/{id:guid}/receive", Receive).Produces<PurchaseRequestResponse>().ProducesProblem(404).ProducesProblem(409)
            .WithSummary("Receives everything on an approved request into its store (one receive movement per line).");
        return app;
    }

    private static bool CanSee(ClientCaller c, PurchaseRequest p) => c.HasAt(Read, p.SiteId) || c.HasAt(Manage, p.SiteId) || c.HasAt(Approve, p.SiteId);

    /// <summary>For webhooks: status in lower case (drafted for a new draft).</summary>
    private static Contracts.Inventory.PurchaseRequestChanged Changed(PurchaseRequest p, string byName, DateTimeOffset now) =>
        new(p.TenantId, p.Id, p.Number, p.StoreId, p.Status == PurchaseStatus.Draft ? "drafted" : p.Status.ToString().ToLowerInvariant(), p.Total, byName, now);

    private static IResult NoSuchRequest() => Problems.NotFound("No purchase request has this id, or it's for a store at a site your role doesn't cover.");

    private static string? WhoReason(string action, PurchaseRequest p, ClientCaller c) => action switch
    {
        "submit" or "receive" when !c.HasAt(Manage, p.SiteId) => NeedManage($"{action} purchase requests"),
        "approve" or "reject" when !c.HasAt(Approve, p.SiteId) =>
            "You need the \"Approve purchase requests\" permission at this store's site. Ask your company's Owner or an Admin.",
        _ => null,
    };

    private static string? StatusReason(string action, PurchaseRequest p) => action switch
    {
        "submit" => p.CannotSubmitReason(),
        "approve" or "reject" => p.CannotDecideReason(),
        "receive" => p.CannotReceiveReason(),
        _ => "Unknown action.",
    };

    private static readonly string[] Actions = ["submit", "approve", "reject", "receive"];

    private static async Task<PurchaseRequestResponse> ResponseAsync(PurchaseRequest p, ClientCaller caller, InventoryDbContext db, CancellationToken ct)
    {
        var store = await db.Stores.AsNoTracking().FirstAsync(s => s.Id == p.StoreId, ct);
        var ids = p.Lines.Select(l => l.PartId).Distinct().ToList();
        var parts = await db.Parts.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        return new PurchaseRequestResponse(p.Id, p.Number, Ref(store), p.Status,
            p.Lines.Select(l => new PurchaseLineResponse(Ref(parts[l.PartId]), l.Quantity, l.UnitCost, l.Quantity * l.UnitCost)).ToList(), p.Total, p.Note,
            p.RequestedByName, p.DecidedByName, p.RejectReason, p.CreatedAt, p.UpdatedAt, p.SubmittedAt, p.DecidedAt, p.ReceivedAt,
            p.CannotEditReason() ?? (caller.HasAt(Manage, p.SiteId) ? null : NeedManage("change purchase requests")),
            Actions.Select(a => new ActionOption(a, StatusReason(a, p) ?? WhoReason(a, p, caller))).ToList());
    }

    internal static async Task<IResult> List(string? status, Guid? storeId, int? page, int? pageSize, ClientCaller caller, InventoryDbContext db, CancellationToken ct)
    {
        var query = db.PurchaseRequests.AsNoTracking();
        var sites = new[] { Read, Manage, Approve }.Where(caller.Has).Select(caller.SitesFor).ToList();
        if (!sites.Any(s => s is null))
        {
            var allowed = sites.SelectMany(s => s!).Distinct().ToList();
            query = query.Where(p => allowed.Contains(p.SiteId));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<PurchaseStatus>(status, true, out var s) || int.TryParse(status, out _))
                return new FieldErrors().Add("status", "Use draft, submitted, approved, rejected or received.").ToResult();
            query = query.Where(p => p.Status == s);
        }

        if (storeId is { } store) query = query.Where(p => p.StoreId == store);
        var size = Math.Clamp(pageSize ?? 50, 1, 200);
        var number = Math.Max(page ?? 1, 1);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).Skip((number - 1) * size).Take(size).ToListAsync(ct);
        var items = new List<PurchaseRequestResponse>();
        foreach (var p in rows) items.Add(await ResponseAsync(p, caller, db, ct));
        return TypedResults.Ok(new PurchasePage(items, total, number, size));
    }

    internal static async Task<IResult> Get(Guid id, ClientCaller caller, InventoryDbContext db, CancellationToken ct)
    {
        var p = await db.PurchaseRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return p is null || !CanSee(caller, p) ? NoSuchRequest() : TypedResults.Ok(await ResponseAsync(p, caller, db, ct));
    }

    private static async Task<List<PurchaseLine>?> LinesAsync(IReadOnlyList<PurchaseLineRequest>? lines, InventoryDbContext db, FieldErrors errors, CancellationToken ct)
    {
        var list = new List<PurchaseLine>();
        if (lines is null || lines.Count == 0) return list;
        if (lines.Count > 100) errors.Add("lines", "Use 100 lines or fewer.");
        var ids = lines.Where(l => l.PartId is not null).Select(l => l.PartId!.Value).Distinct().ToList();
        var parts = await db.Parts.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (l.PartId is not { } partId || !parts.TryGetValue(partId, out var part)) { errors.Add($"lines[{i}].partId", "Choose a part from your catalogue."); continue; }
            if (part.CannotUseReason() is { } archived) errors.Add($"lines[{i}].partId", archived);
            if (QuantityProblem(l.Quantity, part) is { } q) errors.Add($"lines[{i}].quantity", q);
            if (l.UnitCost is < 0 or > 10_000_000m) errors.Add($"lines[{i}].unitCost", "Enter the cost of one unit, from 0 to 10,000,000.");
            list.Add(new PurchaseLine(partId, l.Quantity ?? 0, l.UnitCost ?? part.UnitCost));
        }

        if (list.Select(l => l.PartId).Distinct().Count() != list.Count) errors.Add("lines", "Each part can be on the request once. Add up the quantities on one line.");
        return errors.Any ? null : list;
    }

    internal static async Task<IResult> Create(PurchaseRequestRequest request, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (request.StoreId is null) return errors.Add("storeId", "Choose the store the parts go to.").ToResult();
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.StoreId, ct);
        if (store is null || !Rules.CanSee(caller, store)) return NoSuchStore();
        if (!caller.HasAt(Manage, store.SiteId)) return Problems.Forbidden(NeedManage("request purchases for this store"));
        if (request.Note?.Length > PurchaseRequest.NoteMax) errors.Add("note", $"Use {PurchaseRequest.NoteMax} characters or fewer.");
        var lines = await LinesAsync(request.Lines, db, errors, ct);
        if (lines is null || errors.Any) return errors.ToResult();

        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var number = await db.TakeNumberAsync(caller.TenantId, ct);
        var pr = PurchaseRequest.Draft(caller.TenantId, number, store, lines, request.Note ?? "", caller.ActorName, now);
        db.PurchaseRequests.Add(pr);
        await outbox.PublishAsync(caller.Activity(Service, "purchase.drafted", "purchase_request", pr.Id, $"Drafted {pr.Number} for {store.Name} ({pr.Lines.Count} lines).", now));
        await outbox.PublishAsync(Changed(pr, caller.ActorName, now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Created($"/purchase-requests/{pr.Id}", await ResponseAsync(pr, caller, db, ct));
    }

    internal static async Task<IResult> Edit(Guid id, PurchaseRequestRequest request, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var pr = await db.PurchaseRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (pr is null || !CanSee(caller, pr)) return NoSuchRequest();
        if (!caller.HasAt(Manage, pr.SiteId)) return Problems.Forbidden(NeedManage("change purchase requests"));
        if (pr.CannotEditReason() is { } why) return Problems.Conflict(why);
        if (request.StoreId is { } s && s != pr.StoreId) return new FieldErrors().Add("storeId", "A request stays with its store. Start a new request for another store.").ToResult();
        var errors = new FieldErrors();
        if (request.Note?.Length > PurchaseRequest.NoteMax) errors.Add("note", $"Use {PurchaseRequest.NoteMax} characters or fewer.");
        var lines = await LinesAsync(request.Lines, db, errors, ct);
        if (lines is null || errors.Any) return errors.ToResult();
        var now = clock.GetUtcNow();
        pr.Edit(lines, request.Note ?? "", now);
        await outbox.PublishAsync(caller.Activity(Service, "purchase.updated", "purchase_request", pr.Id, $"Changed {pr.Number} ({pr.Lines.Count} lines).", now));
        return await SaveAsync(outbox, ct, $"Someone else changed {pr.Number} at the same moment. Reload it and try again.")
            ?? TypedResults.Ok(await ResponseAsync(pr, caller, db, ct));
    }

    private static async Task<IResult> MoveAsync(Guid id, string action, Func<PurchaseRequest, IResult?> validate, Func<PurchaseRequest, DateTimeOffset, Task<string>> apply,
        ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        var pr = await db.PurchaseRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (pr is null || !CanSee(caller, pr)) return NoSuchRequest();
        if (WhoReason(action, pr, caller) is { } who) return Problems.Forbidden(who);
        if (StatusReason(action, pr) is { } why) return Problems.Conflict(why);
        if (validate(pr) is { } invalid) return invalid;
        var now = clock.GetUtcNow();
        var details = await apply(pr, now);
        await outbox.PublishAsync(caller.Activity(Service, $"purchase.{action}", "purchase_request", pr.Id, details, now));
        await outbox.PublishAsync(Changed(pr, caller.ActorName, now));
        return await SaveAsync(outbox, ct, $"Someone else changed {pr.Number} at the same moment. Reload it and try again.")
            ?? TypedResults.Ok(await ResponseAsync(pr, caller, db, ct));
    }

    private static IResult? NoCheck(PurchaseRequest _) => null;

    internal static Task<IResult> Submit(Guid id, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
        MoveAsync(id, "submit", NoCheck, (p, now) => { p.Submit(now); return Task.FromResult($"Submitted {p.Number} for approval ({p.Total:0.##} in total)."); },
            caller, db, outbox, clock, ct);

    internal static Task<IResult> ApproveAsync(Guid id, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
        MoveAsync(id, "approve", NoCheck, (p, now) => { p.Approve(caller.ActorName, now); return Task.FromResult($"Approved {p.Number} ({p.Total:0.##} in total)."); },
            caller, db, outbox, clock, ct);

    internal static Task<IResult> Reject(Guid id, ReasonRequest request, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox,
        TimeProvider clock, CancellationToken ct) =>
        MoveAsync(id, "reject",
            _ => string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 500
                ? new FieldErrors().Add("reason", "Say why it's rejected (up to 500 characters), e.g. Over budget this month.").ToResult()
                : null,
            (p, now) => { p.Reject(request.Reason!, caller.ActorName, now); return Task.FromResult($"Rejected {p.Number}: {p.RejectReason}"); },
            caller, db, outbox, clock, ct);

    internal static async Task<IResult> Receive(Guid id, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, Ledger ledger,
        TimeProvider clock, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        return await MoveAsync(id, "receive", NoCheck, async (p, now) =>
        {
            var store = await db.Stores.AsNoTracking().FirstAsync(s => s.Id == p.StoreId, ct);
            var ids = p.Lines.Select(l => l.PartId).ToList();
            var parts = await db.Parts.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            foreach (var line in p.Lines)
                await ledger.MoveAsync(parts[line.PartId], store, MovementKind.Receive, line.Quantity, $"Purchase request {p.Number}", caller.ActorName, ct,
                    line.UnitCost, purchaseRequestId: p.Id);
            p.Receive(now);
            return $"Received {p.Number} into {store.Name}: {string.Join(", ", p.Lines.Select(l => $"{l.Quantity:0.###} {parts[l.PartId].Unit} {parts[l.PartId].Number}"))}.";
        }, caller, db, outbox, clock, ct);
    }
}
