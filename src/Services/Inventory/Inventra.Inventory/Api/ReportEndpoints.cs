using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Inventory.Data;
using Inventra.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using static Inventra.Inventory.Api.Rules;

namespace Inventra.Inventory.Api;

/// <summary>Stock value of one store: what's on hand × each part's unit cost from the catalogue.</summary>
public sealed record StoreValuation(Guid StoreId, string StoreName, Guid SiteId, string SiteName, int Parts, decimal Value);

/// <summary>One part in one store, valued (the lines of a valuation file).</summary>
public sealed record ValuationLine(string StoreName, string SiteName, string PartNumber, string PartName, string Category, string Unit, decimal OnHand,
    decimal Reserved, decimal UnitCost, decimal Value);

/// <summary>
/// Parts used on work orders in the period: issues minus returns linked to a work order. Key is the
/// work order, the asset or the part, depending on groupBy.
/// </summary>
public sealed record PartsUsageRow(Guid Key, string Label, string? AssetTag, int WorkOrders, int Lines, decimal Quantity, decimal Value);

/// <summary>
/// Inventory reports. They need "View reports" and cover the stores at the caller's sites. JSON for the
/// charts, or a file (format=csv|xlsx). Dates are UTC days, from..to inclusive, default the last 12 months.
/// </summary>
public static class ReportEndpoints
{
    public static RouteGroupBuilder MapReportEndpoints(this RouteGroupBuilder app)
    {
        var r = app.MapGroup("/reports").WithTags("Reports").RequirePermission("reports.view").RequirePermission(Read, Manage);
        r.MapGet("/stock-valuation", Valuation).Produces<List<StoreValuation>>().ProducesValidationProblem().ProducesProblem(409)
            .WithSummary("Stock value per store (on hand × catalogue unit cost). JSON: one row per store. csv/xlsx: one line per part per store. Filters: siteId, storeId.");
        r.MapGet("/parts-usage", PartsUsage).Produces<List<PartsUsageRow>>().ProducesValidationProblem()
            .WithSummary("Parts used on work orders in the period (issued minus returned), by groupBy=work_order (default), asset or part. Filters: from, to, siteId. format=json|csv|xlsx.");
        app.MapGet("/movements/export", ExportMovements).WithTags("Reports").RequirePermission("reports.view").RequirePermission(Read, Manage)
            .Produces(200, contentType: "text/csv").ProducesValidationProblem().ProducesProblem(409)
            .WithSummary("The stock ledger as CSV or XLSX (format=csv|xlsx). Filters: storeId, partId, workOrderId, kind, from, to. Up to 100,000 movements.");
        return app;
    }

    private static (DateTimeOffset Start, DateTimeOffset End)? Period(DateOnly? from, DateOnly? to, DateTimeOffset now, FieldErrors errors)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var f = from ?? today.AddMonths(-12).AddDays(1);
        var t = to ?? today;
        if (t < f) { errors.Add("to", "The end date must be on or after the start date."); return null; }
        return (new DateTimeOffset(f.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), new DateTimeOffset(t.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
    }

    private static string? FormatProblem(string? format, bool json = true) =>
        format is null || (json && format.Equals("json", StringComparison.OrdinalIgnoreCase)) || Exports.FormatProblem(format) is null
            ? null
            : json ? "Choose json, csv or xlsx." : "Choose csv or xlsx.";

    private static bool IsFile(string? format) => format is not null && !format.Equals("json", StringComparison.OrdinalIgnoreCase);

    // ---- valuation ------------------------------------------------------------------------------

    private static readonly ExportColumn<ValuationLine>[] ValuationColumns =
    [
        new("Store", l => l.StoreName), new("Site", l => l.SiteName), new("Part number", l => l.PartNumber), new("Part", l => l.PartName),
        new("Category", l => l.Category), new("Unit", l => l.Unit), new("On hand", l => l.OnHand), new("Reserved", l => l.Reserved),
        new("Unit cost", l => l.UnitCost), new("Value", l => l.Value),
    ];

    internal static async Task<IResult> Valuation(Guid? siteId, Guid? storeId, string? format, ClientCaller caller, InventoryDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        if (FormatProblem(format) is { } bad) return new FieldErrors().Add("format", bad).ToResult();
        var stores = VisibleStores(db, caller).AsNoTracking();
        if (siteId is { } site) stores = stores.Where(s => s.SiteId == site);
        if (storeId is { } store) stores = stores.Where(s => s.Id == store);
        var storeList = await stores.ToDictionaryAsync(s => s.Id, ct);
        var ids = storeList.Keys.ToList();
        var sites = await db.Sites.AsNoTracking().ToDictionaryAsync(s => s.SiteId, s => s.Name, ct);
        var levels = await db.StockLevels.AsNoTracking().Where(l => ids.Contains(l.StoreId) && (l.OnHand != 0 || l.Reserved != 0))
            .Join(db.Parts, l => l.PartId, p => p.Id, (l, p) => new { Level = l, Part = p }).ToListAsync(ct);
        var lines = levels.Select(x =>
        {
            var s = storeList[x.Level.StoreId];
            return new ValuationLine(s.Name, sites.GetValueOrDefault(s.SiteId, ""), x.Part.Number, x.Part.Name, x.Part.Category, x.Part.Unit,
                x.Level.OnHand, x.Level.Reserved, x.Part.UnitCost, decimal.Round(x.Level.OnHand * x.Part.UnitCost, 2));
        }).OrderBy(l => l.StoreName).ThenBy(l => l.PartNumber).ToList();
        if (IsFile(format))
        {
            if (lines.Count > Exports.MaxRows) return Exports.TooBig(lines.Count);
            return Exports.File(format, $"stock-valuation-{clock.GetUtcNow():yyyy-MM-dd}", ValuationColumns, lines);
        }

        var byStore = levels.GroupBy(x => x.Level.StoreId).ToDictionary(g => g.Key, g => g.ToList());
        return TypedResults.Ok(storeList.Values.OrderBy(s => s.Name).Select(s =>
        {
            var mine = byStore.GetValueOrDefault(s.Id) ?? [];
            return new StoreValuation(s.Id, s.Name, s.SiteId, sites.GetValueOrDefault(s.SiteId, ""), mine.Count(x => x.Level.OnHand != 0),
                decimal.Round(mine.Sum(x => x.Level.OnHand * x.Part.UnitCost), 2));
        }).ToList());
    }

    // ---- parts usage ----------------------------------------------------------------------------

    private static readonly ExportColumn<PartsUsageRow>[] UsageColumns =
    [
        new("Item", r => r.Label), new("Asset", r => r.AssetTag), new("Work orders", r => r.WorkOrders), new("Lines", r => r.Lines),
        new("Quantity", r => r.Quantity), new("Value", r => r.Value),
    ];

    internal static async Task<IResult> PartsUsage(DateOnly? from, DateOnly? to, Guid? siteId, string? groupBy, string? format, ClientCaller caller,
        InventoryDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (FormatProblem(format) is { } bad) errors.Add("format", bad);
        var by = string.IsNullOrWhiteSpace(groupBy) ? "work_order" : groupBy.Trim().ToLowerInvariant();
        if (by is not ("work_order" or "asset" or "part")) errors.Add("groupBy", "Group by work_order, asset or part.");
        var now = clock.GetUtcNow();
        if (Period(from, to, now, errors) is not { } period || errors.Any) return errors.ToResult();

        var stores = VisibleStores(db, caller).AsNoTracking();
        if (siteId is { } site) stores = stores.Where(s => s.SiteId == site);
        var storeIds = await stores.Select(s => s.Id).ToListAsync(ct);
        var moves = await db.Movements.AsNoTracking()
            .Where(m => m.WorkOrderId != null && storeIds.Contains(m.StoreId) && (m.Kind == MovementKind.Issue || m.Kind == MovementKind.Return)
                && m.At >= period.Start && m.At < period.End)
            .Join(db.Parts, m => m.PartId, p => p.Id, (m, p) => new { Move = m, Part = p })
            .ToListAsync(ct);
        var woIds = moves.Select(m => m.Move.WorkOrderId!.Value).Distinct().ToList();
        var workOrders = await db.WorkOrders.AsNoTracking().Where(w => woIds.Contains(w.WorkOrderId)).ToDictionaryAsync(w => w.WorkOrderId, ct);
        // Used = −(issues + returns): issues are negative movements, returns positive.
        var used = moves.Select(m => (m.Move, m.Part, Wo: workOrders.GetValueOrDefault(m.Move.WorkOrderId!.Value), Qty: -m.Move.Quantity)).ToList();
        var rows = (by switch
        {
            "part" => used.GroupBy(u => u.Part.Id).Select(g => new PartsUsageRow(g.Key, $"{g.First().Part.Number} {g.First().Part.Name}", null,
                g.Select(u => u.Move.WorkOrderId).Distinct().Count(), g.Count(), g.Sum(u => u.Qty), decimal.Round(g.Sum(u => u.Qty * u.Part.UnitCost), 2))),
            "asset" => used.Where(u => u.Wo?.AssetId is not null).GroupBy(u => u.Wo!.AssetId!.Value).Select(g => new PartsUsageRow(g.Key,
                g.First().Wo!.AssetTag, g.First().Wo!.AssetTag, g.Select(u => u.Move.WorkOrderId).Distinct().Count(), g.Count(), g.Sum(u => u.Qty),
                decimal.Round(g.Sum(u => u.Qty * u.Part.UnitCost), 2))),
            _ => used.GroupBy(u => u.Move.WorkOrderId!.Value).Select(g => new PartsUsageRow(g.Key,
                g.First().Wo is { } w ? $"{w.Number} {w.Title}" : g.First().Move.WorkOrderNumber ?? "", g.First().Wo?.AssetTag, 1, g.Count(),
                g.Sum(u => u.Qty), decimal.Round(g.Sum(u => u.Qty * u.Part.UnitCost), 2))),
        }).OrderByDescending(r => r.Value).ThenBy(r => r.Label).ToList();
        return IsFile(format) ? Exports.File(format, $"parts-usage-{now:yyyy-MM-dd}", UsageColumns, rows) : TypedResults.Ok(rows);
    }

    // ---- movements export -----------------------------------------------------------------------

    private static readonly ExportColumn<MovementResponse>[] MovementColumns =
    [
        new("At (UTC)", m => m.At), new("Kind", m => m.Kind switch { MovementKind.TransferOut => "transfer out", MovementKind.TransferIn => "transfer in", var k => k.ToString().ToLowerInvariant() }),
        new("Store", m => m.Store.Name), new("Part number", m => m.Part.Number), new("Part", m => m.Part.Name), new("Unit", m => m.Part.Unit),
        new("Quantity", m => m.Quantity), new("On hand after", m => m.OnHandAfter), new("Unit cost", m => m.UnitCost), new("Work order", m => m.WorkOrderNumber),
        new("Reason", m => m.Reason), new("By", m => m.ByName),
    ];

    internal static async Task<IResult> ExportMovements(string? format, Guid? storeId, Guid? partId, Guid? workOrderId, string? kind, DateOnly? from, DateOnly? to,
        ClientCaller caller, InventoryDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (FormatProblem(format, json: false) is { } bad) errors.Add("format", bad);
        var now = clock.GetUtcNow();
        if (Period(from, to, now, errors) is not { } period || errors.Any) return errors.ToResult();
        var stores = await VisibleStores(db, caller).AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        var ids = stores.Keys.ToList();
        var query = db.Movements.AsNoTracking().Where(m => ids.Contains(m.StoreId) && m.At >= period.Start && m.At < period.End);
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

        var count = await query.CountAsync(ct);
        if (count > Exports.MaxRows) return Exports.TooBig(count);
        var rows = await query.OrderByDescending(m => m.At).ThenByDescending(m => m.Id).ToListAsync(ct);
        var partIds = rows.Select(r => r.PartId).Distinct().ToList();
        var parts = await db.Parts.AsNoTracking().Where(x => partIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        return Exports.File(format, $"stock-movements-{now:yyyy-MM-dd}", MovementColumns, rows.Select(m => Movement(m, parts[m.PartId], stores[m.StoreId])).ToList());
    }
}
