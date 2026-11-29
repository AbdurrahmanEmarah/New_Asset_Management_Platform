using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Data;
using Inventra.BuildingBlocks.Http;
using Inventra.Contracts.Access;
using Inventra.WorkOrders.Data;
using Inventra.WorkOrders.Domain;
using Inventra.WorkOrders.Pm;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Inventra.WorkOrders.Api;

/// <summary>
/// PM schedules and meter readings. Schedules need pm.manage at the schedule's site; anyone who can
/// see work orders there can read them.
/// </summary>
public static class ScheduleEndpoints
{
    private const string Service = WorkOrderEndpoints.Service;
    private const string Read = WorkOrderEndpoints.Read;
    private const string Request = WorkOrderEndpoints.Request;
    private const string Plan = "pm.manage";
    private const string Complete = WorkOrderEndpoints.CompletePermission;

    public static RouteGroupBuilder MapScheduleEndpoints(this RouteGroupBuilder app)
    {
        var pm = app.MapGroup("/pm-schedules").WithTags("PM schedules");
        pm.MapGet("/", List).RequirePermission(Read, Plan).Produces<List<ScheduleResponse>>()
            .WithSummary("PM schedules at the caller's sites. Filter by assetId.");
        pm.MapGet("/{id:guid}", Get).RequirePermission(Read, Plan).Produces<ScheduleResponse>().ProducesProblem(404);
        pm.MapPost("/", Create).RequirePermission(Plan).Produces<ScheduleResponse>(201).ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        pm.MapPut("/{id:guid}", Update).RequirePermission(Plan).Produces<ScheduleResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        pm.MapDelete("/{id:guid}", Delete).RequirePermission(Plan).Produces(204).ProducesProblem(404).ProducesProblem(409);
        pm.MapPost("/run", Run).RequirePermission(Plan).Produces<PmRunResponse>()
            .WithSummary("Raises any work orders that are due now, the same as the hourly run. Safe to repeat.");

        var readings = app.MapGroup("/assets/{assetId:guid}/readings").WithTags("Meter readings");
        readings.MapGet("/", ListReadings).RequirePermission(Read, Request).Produces<List<ReadingResponse>>().ProducesProblem(404).ProducesProblem(409);
        readings.MapPost("/", AddReading).RequirePermission(Request, Complete).Produces<ReadingResponse>(201).ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        return app;
    }

    private static string NeedPlan() =>
        $"You need the \"{PermissionNames.Of(Plan)}\" permission at this site to plan maintenance. Ask your company's Owner or an Admin.";

    private static IResult NoSuchSchedule() => Problems.NotFound("No PM schedule has this id, or it's at a site your role doesn't cover.");

    private static bool CanSee(ClientCaller c, PmSchedule s) => c.HasAt(Read, s.SiteId) || c.HasAt(Plan, s.SiteId);

    private static async Task<Dictionary<Guid, int>> OpenCountsAsync(WorkOrdersDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.ToList();
        return await db.WorkOrders.Where(w => w.ScheduleId != null && list.Contains(w.ScheduleId.Value) && WorkOrder.OpenStatuses.Contains(w.Status))
            .GroupBy(w => w.ScheduleId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
    }

    internal static async Task<IResult> List(Guid? assetId, ClientCaller caller, WorkOrdersDbContext db, CancellationToken ct)
    {
        var query = db.Schedules.AsNoTracking();
        if (assetId is { } a) query = query.Where(s => s.AssetId == a);
        var rows = (await query.OrderBy(s => s.Title).ToListAsync(ct)).Where(s => CanSee(caller, s)).ToList();
        var open = await OpenCountsAsync(db, rows.Select(r => r.Id), ct);
        return TypedResults.Ok(rows.Select(s => ScheduleResponse.From(s, open.GetValueOrDefault(s.Id))).ToList());
    }

    internal static async Task<IResult> Get(Guid id, ClientCaller caller, WorkOrdersDbContext db, CancellationToken ct)
    {
        var s = await db.Schedules.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null || !CanSee(caller, s)) return NoSuchSchedule();
        var open = await OpenCountsAsync(db, [s.Id], ct);
        return TypedResults.Ok(ScheduleResponse.From(s, open.GetValueOrDefault(s.Id)));
    }

    private sealed record Checked(string Title, string Description, int Every, string? MeterUnit, int LeadDays, Priority Priority, List<ChecklistTemplateItem> Checklist);

    private static Checked? Check(ScheduleRequest r, IntervalUnit unit, Priority fallbackPriority, FieldErrors errors)
    {
        if (string.IsNullOrWhiteSpace(r.Title)) errors.Add("title", "Title is required, e.g. Quarterly pump service.");
        else if (r.Title.Trim().Length > WorkOrder.TitleMax) errors.Add("title", $"Use {WorkOrder.TitleMax} characters or fewer.");
        if (r.Description?.Length > WorkOrder.DescriptionMax) errors.Add("description", $"Use {WorkOrder.DescriptionMax} characters or fewer.");
        if (r.Every is not (>= 1 and <= PmSchedule.MaxEvery)) errors.Add("every", $"Enter how often, from 1 to {PmSchedule.MaxEvery}, e.g. 3 (months).");
        if (unit == IntervalUnit.Meter && (string.IsNullOrWhiteSpace(r.MeterUnit) || r.MeterUnit.Trim().Length > 16))
            errors.Add("meterUnit", "Enter the meter's unit (16 characters or fewer), e.g. h for run hours or km.");
        if (r.LeadDays is < 0 or > 365) errors.Add("leadDays", "Raise the work order 0 to 365 days before it's due.");
        Priority? priority = fallbackPriority;
        if (!string.IsNullOrWhiteSpace(r.Priority))
            priority = Enum.TryParse<Priority>(r.Priority.Trim(), true, out var p) && Enum.IsDefined(p) && !int.TryParse(r.Priority, out _) ? p : null;
        if (priority is null) errors.Add("priority", "Choose low, normal, high or urgent.");
        var checklist = WorkOrderEndpoints.Checklist(r.Checklist, errors);
        if (errors.Any) return null;
        return new Checked(r.Title!, r.Description ?? "", r.Every!.Value, r.MeterUnit, r.LeadDays ?? 7, priority!.Value,
            checklist.Select(c => new ChecklistTemplateItem(c.Text.Trim(), string.IsNullOrWhiteSpace(c.Unit) ? null : c.Unit.Trim())).ToList());
    }

    internal static async Task<IResult> Create(ScheduleRequest request, HttpContext http, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox,
        IMessageBus bus, IAssetLookup assetLookup, TimeProvider clock, CancellationToken ct)
    {
        var errors = new FieldErrors();
        IntervalUnit unit = IntervalUnit.Months;
        if (string.IsNullOrWhiteSpace(request.Unit) || !Enum.TryParse(request.Unit.Trim(), true, out unit) || !Enum.IsDefined(unit) || int.TryParse(request.Unit, out _))
            errors.Add("unit", "Choose days, weeks, months or meter.");
        if (unit != IntervalUnit.Meter && request.FirstDueOn is null) errors.Add("firstDueOn", "Choose when it's first due (YYYY-MM-DD).");

        Guid? siteId;
        string target;
        if (request.AssetId is not null)
        {
            if (request.AssetTypeId is not null) errors.Add("assetTypeId", "Target one asset, or an asset type at a site, not both.");
            var (asset, problem) = await AssetCopies.FindAsync(request.AssetId, http, caller, db, bus, assetLookup, clock, ct);
            if (asset is null) return problem!;
            if (asset.Retired) return Problems.Conflict($"{asset.Tag} is retired, so it doesn't need planned maintenance.");
            siteId = asset.SiteId;
            target = asset.Tag;
        }
        else
        {
            if (request.AssetTypeId is null) errors.Add("assetId", "Choose the asset, or an asset type and a site.");
            if (request.SiteId is null) errors.Add("siteId", "Choose the site whose assets of this type the schedule covers.");
            siteId = request.SiteId;
            target = "assets of this type at the site";
        }

        var ok = Check(request, unit, Priority.Normal, errors);
        if (ok is null || errors.Any) return errors.ToResult();
        if (!caller.HasAt(Plan, siteId)) return Problems.Forbidden(NeedPlan());

        var now = clock.GetUtcNow();
        var s = PmSchedule.Create(caller.TenantId, ok.Title, ok.Description, request.AssetId, request.AssetId is null ? request.AssetTypeId : null, siteId,
            ok.Every, unit, ok.MeterUnit, ok.LeadDays, ok.Priority, request.AutoApprove ?? false, ok.Checklist, request.FirstDueOn, now);
        db.Schedules.Add(s);
        if (!await db.PmClients.AnyAsync(c => c.ClientId == caller.TenantId, ct)) db.PmClients.Add(new PmClient { ClientId = caller.TenantId });
        await outbox.PublishAsync(caller.Activity(Service, "pm_schedule.created", "pm_schedule", s.Id,
            $"Planned \"{s.Title}\" every {s.Every} {Describe(s)} for {target}.", now));
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            // Two first schedules for the client at once: both add the client to pm_clients. The other one won; retrying is safe.
            return Problems.Conflict("Another schedule was saved at the same moment. Try again.");
        }

        return TypedResults.Created($"/pm-schedules/{s.Id}", ScheduleResponse.From(s, 0));
    }

    private static string Describe(PmSchedule s) => s.Unit == IntervalUnit.Meter ? s.MeterUnit ?? "" : s.Unit.ToString().ToLowerInvariant();

    internal static async Task<IResult> Update(Guid id, ScheduleRequest request, ClientCaller caller, WorkOrdersDbContext db,
        IDbContextOutbox<WorkOrdersDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        var s = await db.Schedules.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null || !CanSee(caller, s)) return NoSuchSchedule();
        if (!caller.HasAt(Plan, s.SiteId)) return Problems.Forbidden(NeedPlan());
        var errors = new FieldErrors();
        if (!s.IsMeter && request.FirstDueOn is null) errors.Add("firstDueOn", "Choose when it's next due (YYYY-MM-DD).");
        var ok = Check(request, s.Unit, s.Priority, errors);
        if (ok is null || errors.Any) return errors.ToResult();

        var now = clock.GetUtcNow();
        s.Update(ok.Title, ok.Description, ok.Every, ok.MeterUnit, ok.LeadDays, ok.Priority, request.AutoApprove ?? s.AutoApprove, ok.Checklist,
            request.FirstDueOn, request.Active ?? s.Active, now);
        await outbox.PublishAsync(caller.Activity(Service, "pm_schedule.updated", "pm_schedule", s.Id,
            $"Changed the schedule \"{s.Title}\" (every {s.Every} {Describe(s)}{(s.Active ? "" : ", paused")}).", now));
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Problems.Conflict("Someone else changed this schedule at the same moment. Reload it and try again.");
        }

        var open = await OpenCountsAsync(db, [s.Id], ct);
        return TypedResults.Ok(ScheduleResponse.From(s, open.GetValueOrDefault(s.Id)));
    }

    internal static async Task<IResult> Delete(Guid id, ClientCaller caller, WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var s = await db.Schedules.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null || !CanSee(caller, s)) return NoSuchSchedule();
        if (!caller.HasAt(Plan, s.SiteId)) return Problems.Forbidden(NeedPlan());
        var open = await OpenCountsAsync(db, [s.Id], ct);
        if (s.CannotDeleteReason(open.GetValueOrDefault(s.Id)) is { } why) return Problems.Conflict(why);
        db.Schedules.Remove(s);
        db.Baselines.RemoveRange(await db.Baselines.Where(b => b.ScheduleId == s.Id).ToListAsync(ct));
        var now = clock.GetUtcNow();
        await outbox.PublishAsync(caller.Activity(Service, "pm_schedule.deleted", "pm_schedule", s.Id, $"Deleted the schedule \"{s.Title}\".", now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.NoContent();
    }

    internal static async Task<IResult> Run(ClientCaller caller, PmGenerator generator, CancellationToken ct) =>
        TypedResults.Ok(await generator.RunAsync(caller.TenantId, ct));

    internal static async Task<IResult> ListReadings(Guid assetId, string? unit, HttpContext http, ClientCaller caller, WorkOrdersDbContext db, IMessageBus bus,
        IAssetLookup assetLookup, TimeProvider clock, CancellationToken ct)
    {
        var (asset, problem) = await AssetCopies.FindAsync(assetId, http, caller, db, bus, assetLookup, clock, ct);
        if (asset is null) return problem!;
        var query = db.Readings.AsNoTracking().Where(r => r.AssetId == assetId);
        if (!string.IsNullOrWhiteSpace(unit)) query = query.Where(r => r.Unit == unit.Trim());
        var rows = await query.OrderByDescending(r => r.At).ThenByDescending(r => r.Id).Take(200).ToListAsync(ct);
        return TypedResults.Ok(rows.Select(ReadingResponse.From).ToList());
    }

    internal static async Task<IResult> AddReading(Guid assetId, ReadingRequest request, HttpContext http, ClientCaller caller, WorkOrdersDbContext db,
        IDbContextOutbox<WorkOrdersDbContext> outbox, IMessageBus bus, IAssetLookup assetLookup, TimeProvider clock, CancellationToken ct)
    {
        var (asset, problem) = await AssetCopies.FindAsync(assetId, http, caller, db, bus, assetLookup, clock, ct);
        if (asset is null) return problem!;
        if (!caller.HasAt(Request, asset.SiteId) && !caller.HasAt(Complete, asset.SiteId))
            return Problems.Forbidden($"You need the \"{PermissionNames.Of(Request)}\" or \"{PermissionNames.Of(Complete)}\" permission at this asset's site to record readings.");
        var errors = new FieldErrors();
        if (string.IsNullOrWhiteSpace(request.Unit) || request.Unit.Trim().Length > 16) errors.Add("unit", "Enter the meter's unit (16 characters or fewer), e.g. h or km.");
        if (request.Value is not { } value || value < 0 || value > 1_000_000_000m) errors.Add("value", "Enter the reading as a number from 0 to 1,000,000,000.");
        if (errors.Any) return errors.ToResult();

        var now = clock.GetUtcNow();
        var reading = MeterReading.Record(caller.TenantId, assetId, request.Unit!, request.Value!.Value, $"Recorded by {caller.ActorName}", now);
        db.Readings.Add(reading);
        await outbox.PublishAsync(caller.Activity(Service, "meter.recorded", "asset", assetId, $"Recorded {reading.Value} {reading.Unit} on {asset.Tag}.", now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Created($"/assets/{assetId}/readings/{reading.Id}", ReadingResponse.From(reading));
    }
}
