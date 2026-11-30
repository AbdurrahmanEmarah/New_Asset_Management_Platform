using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.WorkOrders.Data;
using Inventra.WorkOrders.Domain;
using Microsoft.EntityFrameworkCore;

namespace Inventra.WorkOrders.Api;

public sealed record WorkOrderReportRow(
    Guid Id, string Number, string Title, WorkOrderStatus Status, Priority Priority, bool Planned, Guid AssetId, string AssetTag, string AssetName,
    string AssetType, Guid? SiteId, string SiteName, string RequesterName, string? AssigneeName, DateTimeOffset CreatedAt, DateOnly? DueOn,
    DateTimeOffset? CompletedAt, DateTimeOffset? ClosedAt, int LabourMinutes, double HoursOnHold);

public sealed record WorkOrderReportPage(IReadOnlyList<WorkOrderReportRow> Items, int Total, int Page, int PageSize);

/// <summary>
/// PM compliance for one site and month (by due date). Due excludes cancelled work. OnTime: completed on
/// or before the due date. Late: completed after it. Missed: still open after the due date. Pending: open,
/// not due yet. CompliancePercent = OnTime / (Due − Pending), null when nothing was due yet.
/// </summary>
public sealed record PmComplianceRow(Guid? SiteId, string SiteName, string Month, int Due, int OnTime, int Late, int Missed, int Pending, double? CompliancePercent);

/// <summary>Mean time to repair per asset type: unplanned work orders completed in the period, from raised to completed.</summary>
public sealed record MttrRow(Guid AssetTypeId, string AssetType, int Repairs, double MeanHours, double MaxHours);

/// <summary>Downtime per asset: time its work orders spent on hold within the period.</summary>
public sealed record DowntimeRow(Guid AssetId, string AssetTag, string AssetName, string AssetType, Guid? SiteId, string SiteName, int Holds, double HoursOnHold);

/// <summary>
/// Work order reports: JSON for the dashboard charts, or a file (format=csv|xlsx). They need "View reports"
/// and cover the work orders at sites where the caller can view work orders (all of them, not only their own).
/// Dates are UTC days; the period is from..to inclusive and defaults to the last 12 months.
/// </summary>
public static class ReportEndpoints
{
    private const string Reports = "reports.view";
    private static readonly string[] Viewing = ["workorders.read", "workorders.approve", "workorders.assign", "workorders.close"];

    public static RouteGroupBuilder MapReportEndpoints(this RouteGroupBuilder app)
    {
        var r = app.MapGroup("/reports").WithTags("Reports").RequirePermission(Reports);
        r.MapGet("/work-orders", History).Produces<WorkOrderReportPage>().ProducesValidationProblem().ProducesProblem(409)
            .WithSummary("Work order history raised in the period. Filters: from, to, siteId, status, assetTypeId. format=json (default, paged) | csv | xlsx.");
        r.MapGet("/pm-compliance", PmCompliance).Produces<List<PmComplianceRow>>().ProducesValidationProblem()
            .WithSummary("Planned maintenance due in the period, per site and month: on time, late, missed, pending. format=json|csv|xlsx.");
        r.MapGet("/mttr", Mttr).Produces<List<MttrRow>>().ProducesValidationProblem()
            .WithSummary("Mean time to repair per asset type (unplanned work completed in the period). format=json|csv|xlsx.");
        r.MapGet("/downtime", Downtime).Produces<List<DowntimeRow>>().ProducesValidationProblem()
            .WithSummary("Downtime per asset: hours its work orders were on hold in the period, most first. format=json|csv|xlsx.");
        return app;
    }

    private sealed record Period(DateOnly From, DateOnly To)
    {
        public DateTimeOffset Start => new(From.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        public DateTimeOffset End => new(To.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
    }

    private static Period? Check(DateOnly? from, DateOnly? to, string? format, DateTimeOffset now, FieldErrors errors, bool json = true)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var period = new Period(from ?? today.AddMonths(-12).AddDays(1), to ?? today);
        if (period.To < period.From) errors.Add("to", "The end date must be on or after the start date.");
        else if (period.To.DayNumber - period.From.DayNumber > 3 * 366) errors.Add("from", "Choose a period of up to 3 years.");
        if (format is not null && !(json && format.Equals("json", StringComparison.OrdinalIgnoreCase)) && Exports.FormatProblem(format) is not null)
            errors.Add("format", "Choose json, csv or xlsx.");
        return errors.Any ? null : period;
    }

    private static bool IsFile(string? format) => format is not null && !format.Equals("json", StringComparison.OrdinalIgnoreCase);

    /// <summary>Work orders at the sites where the caller can view work orders.</summary>
    private static IQueryable<WorkOrder> InScope(WorkOrdersDbContext db, ClientCaller caller, Guid? siteId)
    {
        var query = db.WorkOrders.AsNoTracking();
        if (!caller.IsSupport && !caller.IsOwner)
        {
            var sites = Viewing.Where(caller.Has).Select(caller.SitesFor).ToList();
            if (!sites.Any(s => s is null))
            {
                var allowed = sites.SelectMany(s => s!).Distinct().ToList();
                query = query.Where(w => w.SiteId != null && allowed.Contains(w.SiteId.Value));
            }
        }

        return siteId is { } site ? query.Where(w => w.SiteId == site) : query;
    }

    private static string Name(IReadOnlyDictionary<Guid, string> sites, Guid? id) => id is { } s ? sites.GetValueOrDefault(s, "") : "";

    private static IResult Answer<T>(string? format, string name, DateTimeOffset now, IReadOnlyList<ExportColumn<T>> columns, List<T> rows) =>
        IsFile(format) ? Exports.File(format, $"{name}-{now:yyyy-MM-dd}", columns, rows) : TypedResults.Ok(rows);

    // ---- history --------------------------------------------------------------------------------

    private static readonly ExportColumn<WorkOrderReportRow>[] HistoryColumns =
    [
        new("Number", r => r.Number), new("Title", r => r.Title), new("Status", r => WorkOrder.StatusText(r.Status)), new("Priority", r => r.Priority),
        new("Planned", r => r.Planned), new("Asset tag", r => r.AssetTag), new("Asset", r => r.AssetName), new("Asset type", r => r.AssetType),
        new("Site", r => r.SiteName), new("Requested by", r => r.RequesterName), new("Assignee", r => r.AssigneeName),
        new("Raised (UTC)", r => r.CreatedAt), new("Due", r => r.DueOn), new("Completed (UTC)", r => r.CompletedAt), new("Closed (UTC)", r => r.ClosedAt),
        new("Labour (min)", r => r.LabourMinutes), new("Hours on hold", r => Math.Round(r.HoursOnHold, 2)),
    ];

    internal static async Task<IResult> History(DateOnly? from, DateOnly? to, Guid? siteId, string? status, Guid? assetTypeId, string? format, int? page, int? pageSize,
        HttpContext http, ClientCaller caller, WorkOrdersDbContext db, IPeopleDirectory people, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var errors = new FieldErrors();
        if (Check(from, to, format, now, errors) is not { } period) return errors.ToResult();
        var query = InScope(db, caller, siteId).Where(w => w.CreatedAt >= period.Start && w.CreatedAt < period.End);
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<WorkOrderStatus>(status.Replace("_", ""), true, out var s) || int.TryParse(status, out _))
                return new FieldErrors().Add("status", "Use requested, approved, assigned, in_progress, on_hold, completed, closed or cancelled.").ToResult();
            query = query.Where(w => w.Status == s);
        }

        if (assetTypeId is { } type) query = query.Where(w => db.Assets.Any(a => a.AssetId == w.AssetId && a.TypeId == type));
        var total = await query.CountAsync(ct);
        var file = IsFile(format);
        if (file && total > Exports.MaxRows) return Exports.TooBig(total);
        var size = Math.Clamp(pageSize ?? 50, 1, 500);
        var number = Math.Max(page ?? 1, 1);
        var ordered = query.OrderByDescending(w => w.CreatedAt).ThenByDescending(w => w.Id);
        var list = file ? await ordered.ToListAsync(ct) : await ordered.Skip((number - 1) * size).Take(size).ToListAsync(ct);
        var assetIds = list.Select(w => w.AssetId).Distinct().ToList();
        var assets = await db.Assets.AsNoTracking().Where(a => assetIds.Contains(a.AssetId)).ToDictionaryAsync(a => a.AssetId, ct);
        var sites = await people.SiteNamesAsync(http, ct);
        var rows = list.Select(w =>
        {
            var a = assets.GetValueOrDefault(w.AssetId);
            return new WorkOrderReportRow(w.Id, w.Number, w.Title, w.Status, w.Priority, w.ScheduleId is not null, w.AssetId, a?.Tag ?? "", a?.Name ?? "", a?.TypeName ?? "",
                w.SiteId, Name(sites, w.SiteId), w.RequesterName, w.AssigneeName, w.CreatedAt, w.DueOn, w.CompletedAt, w.ClosedAt, w.LabourMinutes, w.HoursOnHold(now));
        }).ToList();
        return file ? Exports.File(format, $"work-orders-{now:yyyy-MM-dd}", HistoryColumns, rows) : TypedResults.Ok(new WorkOrderReportPage(rows, total, number, size));
    }

    // ---- PM compliance --------------------------------------------------------------------------

    private static readonly ExportColumn<PmComplianceRow>[] PmColumns =
    [
        new("Site", r => r.SiteName), new("Month", r => r.Month), new("Due", r => r.Due), new("On time", r => r.OnTime), new("Late", r => r.Late),
        new("Missed", r => r.Missed), new("Pending", r => r.Pending), new("Compliance %", r => r.CompliancePercent is { } p ? Math.Round(p, 1) : null),
    ];

    internal static async Task<IResult> PmCompliance(DateOnly? from, DateOnly? to, Guid? siteId, string? format, HttpContext http, ClientCaller caller,
        WorkOrdersDbContext db, IPeopleDirectory people, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var errors = new FieldErrors();
        if (Check(from, to, format, now, errors) is not { } period) return errors.ToResult();
        var due = await InScope(db, caller, siteId)
            .Where(w => w.ScheduleId != null && w.DueOn != null && w.DueOn >= period.From && w.DueOn <= period.To && w.Status != WorkOrderStatus.Cancelled)
            .Select(w => new { w.SiteId, DueOn = w.DueOn!.Value, w.CompletedAt, w.Status })
            .ToListAsync(ct);
        var sites = await people.SiteNamesAsync(http, ct);
        var rows = due.GroupBy(w => (w.SiteId, Month: w.DueOn.ToString("yyyy-MM"))).Select(g =>
        {
            var onTime = g.Count(w => w.CompletedAt is { } c && DateOnly.FromDateTime(c.UtcDateTime) <= w.DueOn);
            var late = g.Count(w => w.CompletedAt is { } c && DateOnly.FromDateTime(c.UtcDateTime) > w.DueOn);
            var open = g.Where(w => w.CompletedAt is null).ToList();
            var missed = open.Count(w => w.DueOn < today);
            var pending = open.Count - missed;
            var counted = g.Count() - pending;
            return new PmComplianceRow(g.Key.SiteId, Name(sites, g.Key.SiteId), g.Key.Month, g.Count(), onTime, late, missed, pending,
                counted == 0 ? null : 100.0 * onTime / counted);
        }).OrderBy(r => r.SiteName).ThenBy(r => r.Month).ToList();
        return Answer(format, "pm-compliance", now, PmColumns, rows);
    }

    // ---- MTTR -----------------------------------------------------------------------------------

    private static readonly ExportColumn<MttrRow>[] MttrColumns =
    [
        new("Asset type", r => r.AssetType), new("Repairs", r => r.Repairs), new("Mean hours to repair", r => Math.Round(r.MeanHours, 2)),
        new("Longest (hours)", r => Math.Round(r.MaxHours, 2)),
    ];

    internal static async Task<IResult> Mttr(DateOnly? from, DateOnly? to, Guid? siteId, string? format, ClientCaller caller, WorkOrdersDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var errors = new FieldErrors();
        if (Check(from, to, format, now, errors) is not { } period) return errors.ToResult();
        var repairs = await InScope(db, caller, siteId)
            .Where(w => w.ScheduleId == null && w.CompletedAt != null && w.CompletedAt >= period.Start && w.CompletedAt < period.End)
            .Join(db.Assets, w => w.AssetId, a => a.AssetId, (w, a) => new { a.TypeId, a.TypeName, w.CreatedAt, CompletedAt = w.CompletedAt!.Value })
            .ToListAsync(ct);
        var rows = repairs.GroupBy(r => r.TypeId).Select(g =>
        {
            var hours = g.Select(r => (r.CompletedAt - r.CreatedAt).TotalHours).ToList();
            var name = g.Select(r => r.TypeName).FirstOrDefault(n => n.Length > 0) ?? "";
            return new MttrRow(g.Key, name, hours.Count, hours.Average(), hours.Max());
        }).OrderByDescending(r => r.MeanHours).ToList();
        return Answer(format, "mean-time-to-repair", now, MttrColumns, rows);
    }

    // ---- downtime -------------------------------------------------------------------------------

    private static readonly ExportColumn<DowntimeRow>[] DowntimeColumns =
    [
        new("Asset tag", r => r.AssetTag), new("Asset", r => r.AssetName), new("Asset type", r => r.AssetType), new("Site", r => r.SiteName),
        new("Times on hold", r => r.Holds), new("Hours on hold", r => Math.Round(r.HoursOnHold, 2)),
    ];

    /// <summary>The hold intervals of a work order cut to the period: (count of holds that touch it, hours inside it).</summary>
    private static (int Holds, double Hours) HoldsWithin(WorkOrder w, Period p, DateTimeOffset now)
    {
        var holds = 0;
        double hours = 0;
        DateTimeOffset? since = null;
        void Close(DateTimeOffset start, DateTimeOffset end)
        {
            var s = start > p.Start ? start : p.Start;
            var e = end < p.End ? end : p.End;
            if (e > s) { holds++; hours += (e - s).TotalHours; }
        }

        foreach (var step in w.History.OrderBy(h => h.At))
        {
            if (step.To == WorkOrderStatus.OnHold) since ??= step.At;
            else if (since is { } start) { Close(start, step.At); since = null; }
        }

        if (since is { } open) Close(open, now);
        return (holds, hours);
    }

    internal static async Task<IResult> Downtime(DateOnly? from, DateOnly? to, Guid? siteId, string? format, HttpContext http, ClientCaller caller,
        WorkOrdersDbContext db, IPeopleDirectory people, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var errors = new FieldErrors();
        if (Check(from, to, format, now, errors) is not { } period) return errors.ToResult();
        var touched = await InScope(db, caller, siteId).Where(w => w.UpdatedAt >= period.Start && w.CreatedAt < period.End).ToListAsync(ct);
        var perAsset = touched.Select(w => (w.AssetId, w.SiteId, Hold: HoldsWithin(w, period, now))).Where(x => x.Hold.Holds > 0)
            .GroupBy(x => x.AssetId).ToList();
        var ids = perAsset.Select(g => g.Key).ToList();
        var assets = await db.Assets.AsNoTracking().Where(a => ids.Contains(a.AssetId)).ToDictionaryAsync(a => a.AssetId, ct);
        var sites = await people.SiteNamesAsync(http, ct);
        var rows = perAsset.Select(g =>
        {
            var a = assets.GetValueOrDefault(g.Key);
            var site = a?.SiteId ?? g.First().SiteId;
            return new DowntimeRow(g.Key, a?.Tag ?? "", a?.Name ?? "", a?.TypeName ?? "", site, Name(sites, site), g.Sum(x => x.Hold.Holds), g.Sum(x => x.Hold.Hours));
        }).OrderByDescending(r => r.HoursOnHold).ToList();
        return Answer(format, "downtime", now, DowntimeColumns, rows);
    }
}
