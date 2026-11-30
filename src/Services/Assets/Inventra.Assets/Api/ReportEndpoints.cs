using System.Text.Json.Nodes;
using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Assets.Data;
using Inventra.Assets.Domain;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Assets.Api;

/// <summary>
/// The register as a file: the same filters as the list, every field of the types in it as a column.
/// Needs "View assets" (site scope applies) and "View reports".
/// </summary>
public static class ReportEndpoints
{
    public const string Reports = "reports.view";

    public static RouteGroupBuilder MapReportEndpoints(this RouteGroupBuilder app)
    {
        app.MapGet("/assets/export", Export).WithTags("Reports").RequirePermission("assets.read").RequirePermission(Reports)
            .Produces(200, contentType: "text/csv").ProducesValidationProblem().ProducesProblem(409)
            .WithSummary("The asset register as CSV or XLSX (format=csv|xlsx), filtered like GET /assets: typeId, siteId, status, parentId, search, includeRetired. " +
                "Each field of the types in the export is a column. Up to 100,000 assets.");
        return app;
    }

    private sealed record Row(Asset Asset, AssetTypeCopy? Type, string Site, string? Parent, JsonObject Values);

    internal static async Task<IResult> Export(string? format, Guid? typeId, Guid? siteId, string? status, Guid? parentId, string? search, bool? includeRetired,
        ClientCaller caller, AssetsDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (Exports.FormatProblem(format) is { } bad) return new FieldErrors().Add("format", bad).ToResult();
        var sites = caller.SitesFor("assets.read");
        var query = db.Assets.AsNoTracking();
        if (sites is not null)
        {
            var allowed = sites.ToList();
            query = query.Where(a => a.SiteId != null && allowed.Contains(a.SiteId.Value));
        }

        if (typeId is { } t) query = query.Where(a => a.TypeId == t);
        if (siteId is { } s) query = query.Where(a => a.SiteId == s);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(a => a.StatusKey == status);
        if (parentId is { } p) query = query.Where(a => a.ParentId == p);
        if (includeRetired != true) query = query.Where(a => a.RetiredAt == null);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = $"%{search.Trim()}%";
            query = query.Where(a => EF.Functions.ILike(a.Tag, term) || EF.Functions.ILike(a.Name, term));
        }

        var count = await query.CountAsync(ct);
        if (count > Exports.MaxRows) return Exports.TooBig(count);
        var assets = await query.OrderBy(a => a.Tag).ToListAsync(ct);
        var types = await db.Types.AsNoTracking().ToDictionaryAsync(x => x.TypeId, ct);
        var siteNames = await db.Sites.AsNoTracking().ToDictionaryAsync(x => x.SiteId, x => x.Name, ct);
        var parentIds = assets.Where(a => a.ParentId is not null).Select(a => a.ParentId!.Value).Distinct().ToList();
        var parents = await db.Assets.AsNoTracking().Where(a => parentIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag, ct);
        var rows = assets.Select(a => new Row(a, types.GetValueOrDefault(a.TypeId), a.SiteId is { } id ? siteNames.GetValueOrDefault(id, "") : "",
            a.ParentId is { } pid ? parents.GetValueOrDefault(pid) : null, a.ValuesObject())).ToList();

        // One column per field key, in the order of the types and their fields; a key shared by types is one column.
        var fields = rows.Select(r => r.Type).Where(x => x is not null).DistinctBy(x => x!.TypeId).OrderBy(x => x!.Name)
            .SelectMany(x => x!.Fields.OrderBy(f => f.Order)).DistinctBy(f => f.Key).ToList();
        var columns = new List<ExportColumn<Row>>
        {
            new("Tag", r => r.Asset.Tag),
            new("Name", r => r.Asset.Name),
            new("Type", r => r.Type?.Name),
            new("Status", r => r.Type?.Statuses.FirstOrDefault(x => x.Key == r.Asset.StatusKey)?.Label ?? r.Asset.StatusKey),
            new("Site", r => r.Site),
            new("Location", r => r.Asset.Location),
            new("Parent", r => r.Parent),
            new("Last serviced (UTC)", r => r.Asset.LastServicedAt),
            new("Created (UTC)", r => r.Asset.CreatedAt),
            new("Updated (UTC)", r => r.Asset.UpdatedAt),
            new("Retired (UTC)", r => r.Asset.RetiredAt),
        };
        foreach (var f in fields)
            columns.Add(new(fields.Count(x => x.Label == f.Label) > 1 ? $"{f.Label} ({f.Key})" : f.Label, r => Cell(r.Values[f.Key])));
        return Exports.File(format, $"assets-{clock.GetUtcNow():yyyy-MM-dd}", columns, rows);
    }

    /// <summary>A field value as a cell: numbers stay numbers, lists are joined with "; ".</summary>
    private static object? Cell(JsonNode? node) => node switch
    {
        null => null,
        JsonArray a => string.Join("; ", a.Select(x => x?.ToString())),
        JsonValue v when v.TryGetValue<decimal>(out var d) => d,
        JsonValue v when v.TryGetValue<double>(out var f) => (decimal)f,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        _ => node.ToString(),
    };
}
