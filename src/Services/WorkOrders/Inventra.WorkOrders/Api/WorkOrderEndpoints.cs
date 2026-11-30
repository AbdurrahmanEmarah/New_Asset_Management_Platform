using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Contracts.Access;
using Inventra.Contracts.WorkOrders;
using Inventra.WorkOrders.Data;
using Inventra.WorkOrders.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Inventra.WorkOrders.Api;

/// <summary>
/// Work orders. Site scope follows the asset. People who manage work (approve, assign or close) see
/// every work order at their sites; everyone else sees the ones they requested or are assigned to.
/// </summary>
public static class WorkOrderEndpoints
{
    public const string Service = "workorders";
    public const string Read = "workorders.read";
    public const string Request = "workorders.request";
    public const string Approve = "workorders.approve";
    public const string AssignPermission = "workorders.assign";
    public const string CompletePermission = "workorders.complete";
    public const string ClosePermission = "workorders.close";

    public static RouteGroupBuilder MapWorkOrderEndpoints(this RouteGroupBuilder app)
    {
        var wo = app.MapGroup("/workorders").WithTags("Work orders");
        wo.MapGet("/", List).RequirePermission(Read, Request).Produces<WorkOrderPage>()
            .WithSummary("Work orders, newest first. Filter by status, siteId, assigneeId, assetId, overdue=true, mine=true (assigned to me), search (number or title), and due date: dueAfter (on or after, YYYY-MM-DD) and dueBefore (before, not on; YYYY-MM-DD). Due this week: dueAfter=Monday&dueBefore=next Monday.");
        wo.MapGet("/{id:guid}", Get).RequirePermission(Read, Request).Produces<WorkOrderResponse>().ProducesProblem(404);
        wo.MapPost("/", Raise).RequirePermission(Request).Produces<WorkOrderResponse>(201).ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        wo.MapPut("/{id:guid}", Edit).RequirePermission(Request, Approve, AssignPermission).Produces<WorkOrderResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        wo.MapGet("/assignees", Assignees).RequirePermission(AssignPermission).Produces<List<PersonResponse>>().ProducesProblem(404)
            .WithSummary("People who can be assigned work on this asset: their roles grant \"Complete and sign off\" at its site.");

        foreach (var (action, handler) in new (string, Delegate)[]
        {
            ("approve", ApproveAsync), ("start", StartAsync), ("resume", ResumeAsync), ("close", CloseAsync),
        })
        {
            wo.MapPost($"/{{id:guid}}/{action}", handler).Produces<WorkOrderResponse>().ProducesProblem(404).ProducesProblem(409);
        }

        wo.MapPost("/{id:guid}/assign", AssignAsync).Produces<WorkOrderResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        wo.MapPost("/{id:guid}/hold", HoldAsync).Produces<WorkOrderResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        wo.MapPost("/{id:guid}/complete", CompleteAsync).Produces<WorkOrderResponse>().ProducesProblem(404).ProducesProblem(409);
        wo.MapPost("/{id:guid}/cancel", CancelAsync).Produces<WorkOrderResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        wo.MapPost("/{id:guid}/reopen", ReopenAsync).Produces<WorkOrderResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        wo.MapPost("/{id:guid}/checklist", AddChecklistItem).Produces<WorkOrderResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        wo.MapPut("/{id:guid}/checklist/{itemId:guid}", Tick).Produces<WorkOrderResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        wo.MapPost("/{id:guid}/notes", AddNote).Produces<WorkOrderResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        wo.MapPost("/{id:guid}/labour", AddLabour).Produces<WorkOrderResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        return app;
    }

    // ---- visibility and rules -------------------------------------------------------------------

    /// <summary>Manages work (approve, assign or close) at this site: sees and handles every work order there.</summary>
    private static bool Manages(ClientCaller c, Guid? site) => c.HasAt(Approve, site) || c.HasAt(AssignPermission, site) || c.HasAt(ClosePermission, site);

    private static bool IsMine(ClientCaller c, WorkOrder w) => c.Info.UserId is { } me && (w.AssigneeId == me || w.RequesterId == me);

    private static bool CanSee(ClientCaller c, WorkOrder w) =>
        c.IsSupport || Manages(c, w.SiteId) || (IsMine(c, w) && (c.HasAt(Read, w.SiteId) || c.HasAt(Request, w.SiteId)));

    private static IQueryable<WorkOrder> Visible(WorkOrdersDbContext db, ClientCaller c)
    {
        var query = db.WorkOrders.AsQueryable();
        if (c.IsSupport || c.IsOwner) return query;
        var me = c.Info.UserId;
        var manageSites = new[] { Approve, AssignPermission, ClosePermission }.Select(c.SitesFor).ToList();
        if (manageSites.Any(s => s is null)) return query; // manages work at every site
        var managed = manageSites.SelectMany(s => s!).Distinct().ToList();
        var readSites = c.SitesFor(Read) ?? c.SitesFor(Request);
        var readable = readSites?.ToList();
        return query.Where(w =>
            (w.SiteId != null && managed.Contains(w.SiteId.Value))
            || ((w.AssigneeId == me || w.RequesterId == me) && (readable == null || (w.SiteId != null && readable.Contains(w.SiteId.Value)))));
    }

    /// <summary>Why the work order's status doesn't allow this move now, or null (answered with 409).</summary>
    private static string? StatusReason(string action, WorkOrder w) => action switch
    {
        "approve" => w.CannotApproveReason(),
        "assign" => w.CannotAssignReason(),
        "start" => w.CannotStartReason(),
        "hold" => w.CannotHoldReason(),
        "resume" => w.CannotResumeReason(),
        "complete" => w.CannotCompleteReason(),
        "close" => w.CannotCloseReason(),
        "cancel" => w.CannotCancelReason(),
        "reopen" => w.CannotReopenReason(),
        _ => "Unknown action.",
    };

    /// <summary>Why this caller may not make this move, or null (answered with 403).</summary>
    private static string? WhoReason(string action, WorkOrder w, ClientCaller c)
    {
        var site = w.SiteId;
        return action switch
        {
            "approve" when !c.HasAt(Approve, site) => NeedPermission(Approve),
            "assign" when !c.HasAt(AssignPermission, site) => NeedPermission(AssignPermission),
            "start" or "hold" or "resume" or "complete" when !DoesTheWork(c, w) =>
                c.HasAt(CompletePermission, site)
                    ? $"{w.Number} is {(w.AssigneeName is null ? "not assigned to anyone yet" : $"assigned to {w.AssigneeName}")}. Only the assignee, or a planner, can work on it."
                    : NeedPermission(CompletePermission),
            "close" or "reopen" when !c.HasAt(ClosePermission, site) => NeedPermission(ClosePermission),
            "cancel" when !c.HasAt(Approve, site) && !(c.Info.UserId == w.RequesterId && w.Status == WorkOrderStatus.Requested) =>
                $"Only the person who requested {w.Number} (while it's still requested) or someone who approves work can cancel it.",
            _ => null,
        };
    }

    private static string? CannotDo(string action, WorkOrder w, ClientCaller c) => StatusReason(action, w) ?? WhoReason(action, w, c);

    /// <summary>The assignee doing their job, or a planner (assign) stepping in.</summary>
    private static bool DoesTheWork(ClientCaller c, WorkOrder w) =>
        (c.HasAt(CompletePermission, w.SiteId) && c.Info.UserId is { } me && w.AssigneeId == me) || c.HasAt(AssignPermission, w.SiteId);

    private static string NeedPermission(string permission) =>
        $"You need the \"{PermissionNames.Of(permission)}\" permission at this site. Ask your company's Owner or an Admin.";

    private static readonly string[] Moves = ["approve", "assign", "start", "hold", "resume", "complete", "close", "cancel", "reopen"];

    private static IResult NoSuchWorkOrder() => Problems.NotFound("No work order has this id, or you can't see it (it's at another site, or not yours).");

    // ---- reading --------------------------------------------------------------------------------

    internal static async Task<IResult> List(
        string? status, Guid? siteId, Guid? assigneeId, Guid? assetId, bool? overdue, bool? mine, string? search, DateOnly? dueAfter, DateOnly? dueBefore, int? page, int? pageSize,
        ClientCaller caller, WorkOrdersDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var query = Visible(db, caller).AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<WorkOrderStatus>(status.Replace("_", ""), true, out var s))
                return new FieldErrors().Add("status", "Use requested, approved, assigned, in_progress, on_hold, completed, closed or cancelled.").ToResult();
            query = query.Where(w => w.Status == s);
        }

        if (siteId is { } site) query = query.Where(w => w.SiteId == site);
        if (assigneeId is { } a) query = query.Where(w => w.AssigneeId == a);
        if (assetId is { } asset) query = query.Where(w => w.AssetId == asset);
        if (mine == true) query = query.Where(w => w.AssigneeId == caller.Info.UserId);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (dueAfter is { } from && dueBefore is { } to && to <= from)
            return new FieldErrors().Add("dueBefore", "dueBefore must be later than dueAfter (dueBefore is not included), e.g. dueAfter=2026-11-30&dueBefore=2026-12-07.").ToResult();
        if (dueAfter is { } after) query = query.Where(w => w.DueOn != null && w.DueOn >= after);
        if (dueBefore is { } before) query = query.Where(w => w.DueOn != null && w.DueOn < before);
        if (overdue == true) query = query.Where(w => w.DueOn != null && w.DueOn < today && WorkOrder.OpenStatuses.Contains(w.Status));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = $"%{search.Trim()}%";
            query = query.Where(w => EF.Functions.ILike(w.Number, term) || EF.Functions.ILike(w.Title, term));
        }

        var size = Math.Clamp(pageSize ?? 50, 1, 200);
        var number = Math.Max(page ?? 1, 1);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(w => w.CreatedAt).ThenByDescending(w => w.Id).Skip((number - 1) * size).Take(size).ToListAsync(ct);
        var assets = await AssetsAsync(db, rows.Select(r => r.AssetId), ct);
        return TypedResults.Ok(new WorkOrderPage(rows.Select(w => Summary(w, assets, today)).ToList(), total, number, size));
    }

    internal static async Task<IResult> Get(Guid id, ClientCaller caller, WorkOrdersDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var w = await db.WorkOrders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null || !CanSee(caller, w)) return NoSuchWorkOrder();
        return TypedResults.Ok(await ResponseAsync(w, caller, db, clock, ct));
    }

    internal static async Task<IResult> Assignees(Guid? assetId, HttpContext http, ClientCaller caller, WorkOrdersDbContext db, IMessageBus bus,
        IPeopleDirectory people, IAssetLookup assetLookup, TimeProvider clock, CancellationToken ct)
    {
        var (asset, problem) = await AssetCopies.FindAsync(assetId, http, caller, db, bus, assetLookup, clock, ct);
        if (asset is null) return problem!;
        var list = await people.WhoCanAsync(http, CompletePermission, asset.SiteId, ct);
        return TypedResults.Ok(list.OrderBy(p => p.Name).Select(p => new PersonResponse(p.UserId, p.Name)).ToList());
    }

    // ---- raising and editing --------------------------------------------------------------------

    private static Priority? ParsePriority(string? value, Priority fallback) => string.IsNullOrWhiteSpace(value)
        ? fallback
        : Enum.TryParse<Priority>(value.Trim(), true, out var p) && Enum.IsDefined(p) && !int.TryParse(value, out _) ? p : null;

    private static void CheckText(string? title, string? description, FieldErrors errors)
    {
        if (string.IsNullOrWhiteSpace(title)) errors.Add("title", "Title is required, e.g. Pump leaking at the seal.");
        else if (title.Trim().Length > WorkOrder.TitleMax) errors.Add("title", $"Use {WorkOrder.TitleMax} characters or fewer.");
        if (description?.Length > WorkOrder.DescriptionMax) errors.Add("description", $"Use {WorkOrder.DescriptionMax} characters or fewer.");
    }

    internal static List<(string Text, string? Unit)> Checklist(IReadOnlyList<ChecklistItemRequest>? items, FieldErrors errors)
    {
        var list = new List<(string, string?)>();
        for (var i = 0; i < (items?.Count ?? 0); i++)
        {
            var item = items![i];
            if (string.IsNullOrWhiteSpace(item.Text) || item.Text.Trim().Length > 300) errors.Add($"checklist[{i}].text", "Write the step in 1 to 300 characters.");
            if (item.Unit?.Trim().Length > 16) errors.Add($"checklist[{i}].unit", "Use a short unit (16 characters or fewer), e.g. h or bar.");
            list.Add((item.Text ?? "", item.Unit));
        }

        if (list.Count > 100) errors.Add("checklist", "Use 100 checklist steps or fewer.");
        return list;
    }

    internal static async Task<IResult> Raise(
        RaiseWorkOrderRequest request, HttpContext http, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, IMessageBus bus,
        IAssetLookup assetLookup, TimeProvider clock, CancellationToken ct)
    {
        var (asset, problem) = await AssetCopies.FindAsync(request.AssetId, http, caller, db, bus, assetLookup, clock, ct);
        if (asset is null) return problem!;
        if (asset.Retired) return Problems.Conflict($"{asset.Tag} is retired, so no new work can be raised on it.");
        if (!caller.HasAt(Request, asset.SiteId)) return Problems.Forbidden(NeedPermission(Request));

        var errors = new FieldErrors();
        CheckText(request.Title, request.Description, errors);
        var priority = ParsePriority(request.Priority, Priority.Normal);
        if (priority is null) errors.Add("priority", "Choose low, normal, high or urgent.");
        var checklist = Checklist(request.Checklist, errors);
        if (errors.Any) return errors.ToResult();

        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var number = await db.TakeNumberAsync(caller.TenantId, ct);
        await db.VisitClientAsync(caller.TenantId, ct);
        var me = caller.Info.UserId is { } id ? new PersonRef(id, caller.ActorName) : null;
        var w = WorkOrder.Raise(caller.TenantId, number, asset.AssetId, asset.SiteId, request.Title!, request.Description ?? "", priority!.Value,
            request.DueOn, me, caller.ActorName, checklist, null, approved: false, now);
        db.WorkOrders.Add(w);
        await outbox.PublishAsync(caller.Activity(Service, "workorder.requested", "asset", asset.AssetId, $"Raised {w.Number} on {asset.Tag}: {w.Title}.", now));
        await outbox.PublishAsync(StatusEvent(w, "", caller.ActorName, caller.Info.UserId, false, now, asset.Tag));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Created($"/workorders/{w.Id}", await ResponseAsync(w, caller, db, clock, ct));
    }

    internal static async Task<IResult> Edit(
        Guid id, EditWorkOrderRequest request, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null || !CanSee(caller, w)) return NoSuchWorkOrder();
        if (w.CannotEditReason() is { } why) return Problems.Conflict(why);
        if (!Manages(caller, w.SiteId) && !(caller.Info.UserId == w.RequesterId && w.Status == WorkOrderStatus.Requested))
            return Problems.Forbidden($"Only the requester (while {w.Number} is still requested) or someone who manages work at this site can change it.");

        var errors = new FieldErrors();
        CheckText(request.Title, request.Description, errors);
        var priority = ParsePriority(request.Priority, w.Priority);
        if (priority is null) errors.Add("priority", "Choose low, normal, high or urgent.");
        if (errors.Any) return errors.ToResult();

        var now = clock.GetUtcNow();
        w.Edit(request.Title!, request.Description ?? "", priority!.Value, request.DueOn, now);
        await outbox.PublishAsync(caller.Activity(Service, "workorder.updated", "asset", w.AssetId, $"Changed {w.Number}: {w.Title}.", now));
        // Same status, new details: Search re-indexes the title; Notifications and Inventory see nothing to act on.
        await outbox.PublishAsync(await StatusEventAsync(db, w, Snake(w.Status), caller.ActorName, caller.Info.UserId, false, now, ct));
        return await SaveAsync(w, caller, db, outbox, clock, ct);
    }

    // ---- the life cycle -------------------------------------------------------------------------

    private static async Task<IResult> MoveAsync(
        Guid id, string action, Func<WorkOrder, IResult?> validate, Action<WorkOrder, DateTimeOffset> apply, Func<WorkOrder, string> details,
        ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null || !CanSee(caller, w)) return NoSuchWorkOrder();
        if (WhoReason(action, w, caller) is { } who) return Problems.Forbidden(who);
        if (StatusReason(action, w) is { } why) return Problems.Conflict(why);
        if (validate(w) is { } invalid) return invalid;

        var from = w.Status;
        var assigneeBefore = w.AssigneeId;
        var now = clock.GetUtcNow();
        apply(w, now);
        await outbox.PublishAsync(caller.Activity(Service, $"workorder.{action}", "asset", w.AssetId, details(w), now));
        var assigneeChanged = w.AssigneeId != assigneeBefore;
        if (w.Status != from || assigneeChanged)
            await outbox.PublishAsync(await StatusEventAsync(db, w, Snake(from), caller.ActorName, caller.Info.UserId, assigneeChanged, now, ct));
        if (w.Status == WorkOrderStatus.Completed) await PublishCompletedAsync(w, caller, db, outbox, now);
        return await SaveAsync(w, caller, db, outbox, clock, ct);
    }

    private static IResult? NoCheck(WorkOrder _) => null;

    internal static Task<IResult> ApproveAsync(Guid id, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
        MoveAsync(id, "approve", NoCheck, (w, now) => w.Approve(now), w => $"Approved {w.Number}.", caller, db, outbox, clock, ct);

    internal static Task<IResult> StartAsync(Guid id, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
        MoveAsync(id, "start", NoCheck, (w, now) => w.Start(now), w => $"Started {w.Number}.", caller, db, outbox, clock, ct);

    internal static Task<IResult> ResumeAsync(Guid id, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
        MoveAsync(id, "resume", NoCheck, (w, now) => w.Resume(now), w => $"Resumed {w.Number}.", caller, db, outbox, clock, ct);

    internal static Task<IResult> CloseAsync(Guid id, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
        MoveAsync(id, "close", NoCheck, (w, now) => w.Close(now), w => $"Closed {w.Number}.", caller, db, outbox, clock, ct);

    internal static Task<IResult> CompleteAsync(Guid id, CompleteRequest request, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
        MoveAsync(id, "complete",
            _ => request.Note?.Length > WorkOrder.NoteMax ? new FieldErrors().Add("note", $"Use {WorkOrder.NoteMax} characters or fewer.").ToResult() : null,
            (w, now) =>
            {
                if (!string.IsNullOrWhiteSpace(request.Note)) w.AddNote(request.Note, caller.ActorName, now);
                w.Complete(caller.ActorName, now);
            },
            w => $"Completed {w.Number} ({w.LabourMinutes} min of labour).", caller, db, outbox, clock, ct);

    private static Func<WorkOrder, IResult?> NeedsReason(string? reason, string what) => _ =>
        string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500
            ? new FieldErrors().Add("reason", $"Say why {what} (up to 500 characters).").ToResult()
            : null;

    internal static Task<IResult> HoldAsync(Guid id, ReasonRequest request, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
        MoveAsync(id, "hold", NeedsReason(request.Reason, "the work is on hold, e.g. Waiting for a spare seal"), (w, now) => w.Hold(request.Reason!, now),
            w => $"Put {w.Number} on hold: {w.HoldReason}", caller, db, outbox, clock, ct);

    internal static Task<IResult> CancelAsync(Guid id, ReasonRequest request, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
        MoveAsync(id, "cancel", NeedsReason(request.Reason, "it's cancelled"), (w, now) => w.Cancel(request.Reason!, now),
            w => $"Cancelled {w.Number}: {w.CancelReason}", caller, db, outbox, clock, ct);

    internal static Task<IResult> ReopenAsync(Guid id, ReasonRequest request, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
        MoveAsync(id, "reopen", NeedsReason(request.Reason, "it's reopened"), (w, now) =>
            {
                w.AddNote($"Reopened: {request.Reason!.Trim()}", caller.ActorName, now);
                w.Reopen(now);
            },
            w => $"Reopened {w.Number}: {request.Reason}", caller, db, outbox, clock, ct);

    internal static async Task<IResult> AssignAsync(
        Guid id, AssignRequest request, HttpContext http, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox,
        IPeopleDirectory people, TimeProvider clock, CancellationToken ct)
    {
        if (request.AssigneeId is null) return new FieldErrors().Add("assigneeId", "Choose who does the work.").ToResult();
        var w = await db.WorkOrders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null || !CanSee(caller, w)) return NoSuchWorkOrder();
        if (WhoReason("assign", w, caller) is { } who) return Problems.Forbidden(who);
        if (StatusReason("assign", w) is { } why) return Problems.Conflict(why);

        var eligible = await people.WhoCanAsync(http, CompletePermission, w.SiteId, ct);
        var person = eligible.FirstOrDefault(p => p.UserId == request.AssigneeId);
        if (person is null)
            return new FieldErrors().Add("assigneeId", "This person can't be given work here: their roles don't include \"Complete and sign off\" at this asset's site. Choose someone from the list.").ToResult();

        return await MoveAsync(id, "assign", NoCheck, (x, now) => x.Assign(new PersonRef(person.UserId, person.Name), now),
            x => $"Assigned {x.Number} to {person.Name}.", caller, db, outbox, clock, ct);
    }

    // ---- checklist, notes, labour ---------------------------------------------------------------

    private static async Task<(WorkOrder? W, IResult? Problem)> ForWorkAsync(Guid id, ClientCaller caller, WorkOrdersDbContext db, CancellationToken ct)
    {
        var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null || !CanSee(caller, w)) return (null, NoSuchWorkOrder());
        if (w.CannotEditReason() is { } why) return (null, Problems.Conflict(why));
        if (!DoesTheWork(caller, w) && !Manages(caller, w.SiteId))
            return (null, Problems.Forbidden($"Only the person assigned to {w.Number}, or someone who manages work at this site, can do this."));
        return (w, null);
    }

    internal static async Task<IResult> AddChecklistItem(Guid id, ChecklistItemRequest request, ClientCaller caller, WorkOrdersDbContext db,
        IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        var (w, problem) = await ForWorkAsync(id, caller, db, ct);
        if (w is null) return problem!;
        var errors = new FieldErrors();
        var item = Checklist([request], errors);
        if (errors.Any) return errors.ToResult();
        var now = clock.GetUtcNow();
        w.AddChecklistItem(item[0].Text, item[0].Unit, now);
        await outbox.PublishAsync(caller.Activity(Service, "workorder.checklist_added", "asset", w.AssetId, $"Added a step to {w.Number}: {request.Text}", now));
        return await SaveAsync(w, caller, db, outbox, clock, ct);
    }

    internal static async Task<IResult> Tick(Guid id, Guid itemId, TickRequest request, ClientCaller caller, WorkOrdersDbContext db,
        IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        var (w, problem) = await ForWorkAsync(id, caller, db, ct);
        if (w is null) return problem!;
        var item = w.Checklist.FirstOrDefault(c => c.Id == itemId);
        if (item is null) return Problems.NotFound($"{w.Number} has no checklist step with this id. Reload it.");
        if (WorkOrder.CannotTickReason(item, request.Done, request.Reading) is { } why) return new FieldErrors().Add("reading", why).ToResult();
        var now = clock.GetUtcNow();
        w.SetChecklistItem(itemId, request.Done, request.Reading, caller.ActorName, now);
        await outbox.PublishAsync(caller.Activity(Service, "workorder.checklist_ticked", "asset", w.AssetId,
            $"{(request.Done ? "Ticked" : "Unticked")} \"{item.Text}\" on {w.Number}{(request.Done && item.NeedsReading ? $" ({request.Reading} {item.Unit})" : "")}.", now));
        return await SaveAsync(w, caller, db, outbox, clock, ct);
    }

    internal static async Task<IResult> AddNote(Guid id, NoteRequest request, ClientCaller caller, WorkOrdersDbContext db,
        IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null || !CanSee(caller, w)) return NoSuchWorkOrder();
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Trim().Length > WorkOrder.NoteMax)
            return new FieldErrors().Add("text", $"Write the note in 1 to {WorkOrder.NoteMax} characters.").ToResult();
        if (w.Status == WorkOrderStatus.Closed) return Problems.Conflict($"{w.Number} is closed, so no more notes can be added.");
        var now = clock.GetUtcNow();
        w.AddNote(request.Text, caller.ActorName, now);
        await outbox.PublishAsync(caller.Activity(Service, "workorder.note_added", "asset", w.AssetId, $"Note on {w.Number}.", now));
        return await SaveAsync(w, caller, db, outbox, clock, ct);
    }

    internal static async Task<IResult> AddLabour(Guid id, LabourRequest request, ClientCaller caller, WorkOrdersDbContext db,
        IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        var (w, problem) = await ForWorkAsync(id, caller, db, ct);
        if (w is null) return problem!;
        if (request.Minutes is not (> 0 and <= 24 * 60))
            return new FieldErrors().Add("minutes", "Enter the time worked in minutes, from 1 to 1440 (24 hours) per entry.").ToResult();
        if (request.Note?.Length > 300) return new FieldErrors().Add("note", "Use 300 characters or fewer.").ToResult();
        var now = clock.GetUtcNow();
        w.AddLabour(request.Minutes.Value, request.Note, caller.ActorName, now);
        await outbox.PublishAsync(caller.Activity(Service, "workorder.labour_added", "asset", w.AssetId, $"Logged {request.Minutes} min on {w.Number}.", now));
        return await SaveAsync(w, caller, db, outbox, clock, ct);
    }

    // ---- shared ---------------------------------------------------------------------------------

    /// <summary>Completion: the asset gets its service history, and readings feed meter-based PM schedules.</summary>
    private static Task PublishCompletedAsync(WorkOrder w, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, DateTimeOffset now)
    {
        var readings = w.Checklist.Where(c => c.NeedsReading && c.Reading is not null)
            .Select(c => new WorkOrderReading(c.Text, c.Reading!.Value, c.Unit)).ToList();
        foreach (var r in readings) db.Readings.Add(MeterReading.Record(w.TenantId, w.AssetId, r.Unit!, r.Value, w.Number, now));
        return outbox.PublishAsync(new WorkOrderCompleted(caller.TenantId, w.Id, w.Number, w.AssetId, w.Title, now, caller.ActorName, w.LabourMinutes, readings)).AsTask();
    }

    private static async Task<IResult> SaveAsync(WorkOrder w, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Problems.Conflict($"Someone else changed {w.Number} at the same moment. Reload it and try again.");
        }

        return TypedResults.Ok(await ResponseAsync(w, caller, db, clock, ct));
    }

    /// <summary>The status event, with the people Notifications needs.</summary>
    public static WorkOrderStatusChanged StatusEvent(WorkOrder w, string from, string actorName, Guid? actorUserId, bool assigneeChanged, DateTimeOffset now,
        string assetTag = "") =>
        new(w.TenantId, w.Id, w.Number, w.AssetId, from, Snake(w.Status), actorName, now,
            w.Title, w.SiteId, w.RequesterId, w.AssigneeId, w.AssigneeName, actorUserId, assigneeChanged, assetTag);

    /// <summary>The status event with the asset's tag (from Work Orders' copy of the asset).</summary>
    private static async Task<WorkOrderStatusChanged> StatusEventAsync(WorkOrdersDbContext db, WorkOrder w, string from, string actorName, Guid? actorUserId,
        bool assigneeChanged, DateTimeOffset now, CancellationToken ct) =>
        StatusEvent(w, from, actorName, actorUserId, assigneeChanged, now,
            await db.Assets.AsNoTracking().Where(a => a.AssetId == w.AssetId).Select(a => a.Tag).FirstOrDefaultAsync(ct) ?? "");

    public static string Snake(WorkOrderStatus s) => s switch
    {
        WorkOrderStatus.InProgress => "in_progress",
        WorkOrderStatus.OnHold => "on_hold",
        _ => s.ToString().ToLowerInvariant(),
    };

    private static async Task<Dictionary<Guid, AssetCopy>> AssetsAsync(WorkOrdersDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Assets.AsNoTracking().Where(a => list.Contains(a.AssetId)).ToDictionaryAsync(a => a.AssetId, ct);
    }

    private static AssetSummaryRef AssetRef(Guid id, IReadOnlyDictionary<Guid, AssetCopy> assets) =>
        assets.TryGetValue(id, out var a) ? new AssetSummaryRef(a.AssetId, a.Tag, a.Name) : new AssetSummaryRef(id, "", "(asset not loaded)");

    private static WorkOrderSummary Summary(WorkOrder w, IReadOnlyDictionary<Guid, AssetCopy> assets, DateOnly today) => new(
        w.Id, w.Number, w.Title, w.Status, w.Priority, AssetRef(w.AssetId, assets), w.SiteId, w.DueOn, w.IsOverdue(today),
        w.AssigneeId is { } a ? new PersonResponse(a, w.AssigneeName ?? "") : null, w.RequesterName, w.ScheduleId, w.UpdatedAt);

    private static async Task<WorkOrderResponse> ResponseAsync(WorkOrder w, ClientCaller caller, WorkOrdersDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var assets = await AssetsAsync(db, [w.AssetId], ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var canEdit = Manages(caller, w.SiteId) || (caller.Info.UserId == w.RequesterId && w.Status == WorkOrderStatus.Requested);
        return new WorkOrderResponse(
            w.Id, w.Number, w.Title, w.Description, w.Status, w.Priority, AssetRef(w.AssetId, assets), w.SiteId, w.DueOn, w.IsOverdue(today),
            w.RequesterId is { } r ? new PersonResponse(r, w.RequesterName) : null, w.RequesterName,
            w.AssigneeId is { } a ? new PersonResponse(a, w.AssigneeName ?? "") : null, w.ScheduleId,
            w.Checklist, w.Notes, w.Labour, w.LabourMinutes, w.HoldReason, w.CancelReason, w.CreatedAt, w.UpdatedAt, w.CompletedAt, w.CompletedByName, w.ClosedAt,
            w.CannotEditReason() ?? (canEdit ? null : "Only the requester (while it's still requested) or someone who manages work at this site can change it."),
            Moves.Select(m => new ActionOption(m, CannotDo(m, w, caller))).ToList());
    }
}
