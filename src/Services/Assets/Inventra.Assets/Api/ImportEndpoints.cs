using System.Globalization;
using System.Text.Json.Nodes;
using Inventra.AssetModel;
using Inventra.Assets.Data;
using Inventra.Assets.Domain;
using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Contracts.Assets;
using Inventra.Contracts.Catalog;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Inventra.Assets.Api;

/// <summary>A row of the preview. Values are the cells as read; Errors are the problems per column (empty: the row is fine).</summary>
public sealed record ImportRowResponse(int Line, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string[]> Errors);

/// <summary>Status: preview or committed. Columns: the file's columns in order; Unknown: columns that match nothing (ignored).</summary>
public sealed record ImportResponse(
    Guid Id, Guid TypeId, string TypeName, string FileName, ImportStatus Status, IReadOnlyList<string> Columns, IReadOnlyList<string> Unknown,
    IReadOnlyList<ImportRowResponse> Rows, int Valid, int Invalid, int Created, string? CannotCommitReason, DateTimeOffset CreatedAt, DateTimeOffset? CommittedAt);

/// <summary>
/// Importing assets of one type from a CSV or XLSX file: upload (checked with the same rules as the form,
/// nothing created), look at the preview, then commit (all rows or none). Needs "Create and edit assets".
/// Columns: Name, Status, Site, Location, Parent tag, then the type's fields by label (or key).
/// </summary>
public static class ImportEndpoints
{
    private const string Write = "assets.write";
    private static readonly string[] Fixed = ["Name", "Status", "Site", "Location", "Parent tag"];

    public static RouteGroupBuilder MapImportEndpoints(this RouteGroupBuilder app)
    {
        app.MapGet("/types/{id:guid}/import-template", Template).WithTags("Import").RequirePermission(Write)
            .Produces(200, contentType: "text/csv").ProducesValidationProblem().ProducesProblem(404)
            .WithSummary("An empty file with the columns an import of this type reads (format=csv|xlsx).");
        var imports = app.MapGroup("/imports").WithTags("Import");
        imports.MapPost("/", Upload).RequirePermission(Write).DisableAntiforgery()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AssetImport.MaxBytes + 1024 * 1024))
            .Accepts<IFormFile>("multipart/form-data").Produces<ImportResponse>(201).ProducesValidationProblem().ProducesProblem(409)
            .WithSummary("Uploads a CSV or XLSX file (form fields: file, typeId) of up to 5,000 rows and checks every row. Nothing is created yet.");
        imports.MapGet("/{id:guid}", Get).RequirePermission(Write).Produces<ImportResponse>().ProducesProblem(404);
        imports.MapPost("/{id:guid}/commit", Commit).RequirePermission(Write).Produces<ImportResponse>().ProducesProblem(404).ProducesProblem(409)
            .WithSummary("Creates every row as an asset, all or none. Refused (409) while any row has errors or the plan limit would be passed.");
        return app;
    }

    private static IResult NoSuchImport() => Problems.NotFound("No import has this id. Upload the file again.");

    internal static async Task<IResult> Template(Guid id, string? format, AssetsDbContext db, CancellationToken ct)
    {
        if (Exports.FormatProblem(format) is { } bad) return new FieldErrors().Add("format", bad).ToResult();
        var type = await db.Types.AsNoTracking().FirstOrDefaultAsync(t => t.TypeId == id, ct);
        if (type is null) return Problems.NotFound("No asset type has this id. Reload the list of types.");
        var columns = Fixed.Concat(type.Fields.OrderBy(f => f.Order).Select(f => f.Label))
            .Select(h => new ExportColumn<object>(h, _ => null)).ToList();
        return Exports.File(format, $"import-{type.TagPrefix.ToLowerInvariant()}", columns, Array.Empty<object>());
    }

    internal static async Task<IResult> Upload(IFormFile? file, [Microsoft.AspNetCore.Mvc.FromForm] Guid? typeId, ClientCaller caller, AssetsDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (typeId is null) errors.Add("typeId", "Choose the asset type the rows are.");
        if (file is null || file.Length == 0) errors.Add("file", "Choose a CSV or XLSX file to upload.");
        else if (file.Length > AssetImport.MaxBytes) errors.Add("file", "The file is larger than 10 MB. Split it into smaller files.");
        if (errors.Any) return errors.ToResult();
        var type = await db.Types.AsNoTracking().FirstOrDefaultAsync(t => t.TypeId == typeId, ct);
        if (type is null) return Problems.Conflict("This asset type isn't available yet. If it was just created, try again in a few seconds; otherwise reload the list of types.");
        if (type.CannotAddAssetReason() is { } archived) return Problems.Conflict(archived);

        await using var stream = file!.OpenReadStream();
        if (ImportFile.Read(stream, file.FileName, out var problem) is not { } read) return errors.Add("file", problem!).ToResult();
        if (read.Columns.Count == 0) return errors.Add("file", "The file is empty. Download the template, fill it in and upload it again.").ToResult();
        if (!read.Columns.Contains("Name", StringComparer.OrdinalIgnoreCase))
            return errors.Add("file", "The file has no \"Name\" column. Download the template for this type to see the columns.").ToResult();
        if (read.Rows.Count > AssetImport.MaxRows)
            return errors.Add("file", $"The file has more than {AssetImport.MaxRows:N0} rows. Split it into smaller files.").ToResult();

        var rows = await CheckAsync(read.Rows.Select((r, i) => (Line: i + 2, Values: r)).Where(r => r.Values.Count > 0).ToList(), type, caller, db, clock, ct);
        var import = AssetImport.Start(caller.TenantId, type.TypeId, file.FileName, read.Columns, rows, caller.ActorName, clock.GetUtcNow());
        db.Imports.Add(import);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/imports/{import.Id}", Response(import, type));
    }

    internal static async Task<IResult> Get(Guid id, AssetsDbContext db, CancellationToken ct)
    {
        var import = await db.Imports.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (import is null) return NoSuchImport();
        var type = await db.Types.AsNoTracking().FirstAsync(t => t.TypeId == import.TypeId, ct);
        return TypedResults.Ok(Response(import, type));
    }

    /// <summary>
    /// Every row checked as the form would: name, status, site (name or code; one the person can add assets at),
    /// parent (an existing tag), and the type's fields (converted from text by kind, then the same rules).
    /// </summary>
    private static async Task<List<ImportRow>> CheckAsync(List<(int Line, Dictionary<string, string> Values)> rows, AssetTypeCopy type, ClientCaller caller,
        AssetsDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var sites = await db.Sites.AsNoTracking().ToListAsync(ct);
        var tags = rows.SelectMany(r => new[] { Cell(r.Values, "Parent tag") }.Concat(type.Fields.Where(f => f.Kind == FieldKind.Asset).Select(f => Cell(r.Values, f.Label, f.Key))))
            .Where(t => t.Length > 0).Select(t => t.ToUpperInvariant()).Distinct().ToList();
        var assets = await db.Assets.AsNoTracking().Where(a => tags.Contains(a.Tag)).Select(a => new { a.Tag, a.Id, a.RetiredAt }).ToDictionaryAsync(a => a.Tag, ct);
        var result = new List<ImportRow>();
        foreach (var (line, values) in rows)
        {
            var errors = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            void Add(string column, string message)
            {
                if (!errors.TryGetValue(column, out var list)) errors[column] = list = [];
                list.Add(message);
            }

            var name = Cell(values, "Name");
            if (name.Length == 0) Add("Name", "Name is required.");
            else if (name.Length > Asset.NameMax) Add("Name", $"Use {Asset.NameMax} characters or fewer.");
            var status = Cell(values, "Status");
            if (status.Length > 0 && type.Statuses.All(s => !s.Key.Equals(status, StringComparison.OrdinalIgnoreCase) && !s.Label.Equals(status, StringComparison.OrdinalIgnoreCase)))
                Add("Status", $"Use one of {type.Name}'s statuses: {string.Join(", ", type.Statuses.OrderBy(s => s.Order).Select(s => s.Label))}.");
            if (Cell(values, "Location").Length > Asset.LocationMax) Add("Location", $"Use {Asset.LocationMax} characters or fewer.");

            var siteText = Cell(values, "Site");
            Guid? siteId = null;
            if (siteText.Length > 0)
            {
                var site = sites.FirstOrDefault(s => s.Name.Equals(siteText, StringComparison.OrdinalIgnoreCase) || s.Code.Equals(siteText, StringComparison.OrdinalIgnoreCase));
                if (site is null) Add("Site", $"No site is called \"{siteText}\". Use a site's name or code.");
                else if (site.CannotPlaceAssetsReason() is { } inactive) Add("Site", inactive);
                else siteId = site.SiteId;
            }

            if (!errors.ContainsKey("Site") && !caller.HasAt(Write, siteId))
                Add("Site", siteId is null ? "Choose a site: your role doesn't cover every site." : "Your role doesn't let you add assets at this site.");

            var parent = Cell(values, "Parent tag").ToUpperInvariant();
            if (parent.Length > 0 && (!assets.TryGetValue(parent, out var p) || p.RetiredAt is not null))
                Add("Parent tag", $"No asset in use has the tag {parent}.");

            var json = new JsonObject();
            var columnOf = new Dictionary<string, string>();
            foreach (var f in type.Fields)
            {
                var column = Column(values, f.Label, f.Key) ?? f.Label;
                columnOf[f.Key] = column;
                var raw = Cell(values, f.Label, f.Key);
                if (raw.Length == 0) continue;
                switch (f.Kind)
                {
                    case FieldKind.Number:
                        json[f.Key] = decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? JsonValue.Create(n) : JsonValue.Create(raw);
                        break;
                    case FieldKind.Choice when f.Rules?.Multiple == true:
                        json[f.Key] = new JsonArray(raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
                        break;
                    case FieldKind.Asset:
                        if (assets.TryGetValue(raw.ToUpperInvariant(), out var linked) && linked.RetiredAt is null) json[f.Key] = linked.Id.ToString();
                        else Add(column, $"No asset in use has the tag {raw.ToUpperInvariant()}.");
                        break;
                    case FieldKind.Person or FieldKind.File:
                        Add(column, $"{f.Label} can't be imported. Leave it empty and set it in the app after importing.");
                        break;
                    default:
                        json[f.Key] = raw;
                        break;
                }
            }

            var fieldErrors = new RuleErrors();
            AssetValues.Check(type.Fields, json, today, fieldErrors);
            foreach (var (key, messages) in fieldErrors.ToDictionary())
            {
                var fieldKey = key.StartsWith("values.", StringComparison.Ordinal) ? key["values.".Length..] : key;
                foreach (var m in messages) Add(columnOf.GetValueOrDefault(fieldKey, fieldKey), m);
            }

            result.Add(new ImportRow(line, values, errors.ToDictionary(e => e.Key, e => e.Value.Distinct().ToArray())));
        }

        return result;
    }

    private static string? Column(Dictionary<string, string> values, params string[] names) =>
        names.Select(n => values.Keys.FirstOrDefault(k => k.Equals(n, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(k => k is not null);

    private static string Cell(Dictionary<string, string> values, params string[] names) =>
        Column(values, names) is { } c ? values[c].Trim() : "";

    internal static async Task<IResult> Commit(Guid id, ClientCaller caller, AssetsDbContext db, IDbContextOutbox<AssetsDbContext> outbox, IMessageBus bus,
        TimeProvider clock, CancellationToken ct)
    {
        var import = await db.Imports.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (import is null) return NoSuchImport();
        var type = await db.Types.AsNoTracking().FirstOrDefaultAsync(t => t.TypeId == import.TypeId, ct);
        if (type is null || type.CannotAddAssetReason() is not null)
            return Problems.Conflict(type?.CannotAddAssetReason() ?? "This asset type is no longer available. Upload the file for another type.");
        if (import.Status == ImportStatus.Preview)
            import.Recheck(await CheckAsync(import.Rows.Select(r => (r.Line, r.Values)).ToList(), type, caller, db, clock, ct));
        if (import.CannotCommitReason() is { } why)
        {
            if (import.Status == ImportStatus.Preview) await db.SaveChangesAsync(ct); // keep the fresh errors for the preview
            return Problems.Conflict(why);
        }

        var now = clock.GetUtcNow();
        var limit = await db.Limits.SingleOrDefaultAsync(ct);
        if (limit is null)
        {
            await bus.PublishAsync(new Contracts.Shared.ClientLimitsRequested(caller.TenantId, AssetEndpoints.Service, now));
            return Problems.Conflict("Your company's plan limits are still being loaded into the asset register. Try again in a few seconds.");
        }

        var count = await db.Assets.CountAsync(a => a.RetiredAt == null, ct);
        if (count + import.Rows.Count > limit.MaxAssets)
            return Problems.Conflict($"Your plan allows {limit.MaxAssets:N0} assets in use and you have {count:N0}, so these {import.Rows.Count:N0} don't fit. " +
                $"Import at most {Math.Max(limit.MaxAssets - count, 0):N0}, retire assets you no longer use, or ask the Platform Owner for a bigger plan.");

        var sites = await db.Sites.AsNoTracking().ToListAsync(ct);
        var tags = import.Rows.SelectMany(r => r.Values.Values).Select(v => v.Trim().ToUpperInvariant()).Distinct().ToList();
        var byTag = await db.Assets.AsNoTracking().Where(a => tags.Contains(a.Tag)).ToDictionaryAsync(a => a.Tag, a => a.Id, ct);
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var first = await db.TakeTagNumberAsync(caller.TenantId, type.TypeId, ct, import.Rows.Count);
        var created = new List<Asset>();
        foreach (var (row, i) in import.Rows.Select((r, i) => (r, i)))
        {
            string Get(params string[] names) => Cell(row.Values, names);
            var siteText = Get("Site");
            var site = sites.FirstOrDefault(s => s.Name.Equals(siteText, StringComparison.OrdinalIgnoreCase) || s.Code.Equals(siteText, StringComparison.OrdinalIgnoreCase));
            var statusText = Get("Status");
            var status = type.Statuses.FirstOrDefault(s => s.Key.Equals(statusText, StringComparison.OrdinalIgnoreCase) || s.Label.Equals(statusText, StringComparison.OrdinalIgnoreCase))?.Key
                ?? type.Statuses.OrderBy(s => s.Order).FirstOrDefault()?.Key ?? "";
            var json = new JsonObject();
            foreach (var f in type.Fields)
            {
                var raw = Get(f.Label, f.Key);
                if (raw.Length == 0) continue;
                json[f.Key] = f.Kind switch
                {
                    FieldKind.Number => JsonValue.Create(decimal.Parse(raw, NumberStyles.Number, CultureInfo.InvariantCulture)),
                    FieldKind.Choice when f.Rules?.Multiple == true => new JsonArray(raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
                    FieldKind.Asset => JsonValue.Create(byTag[raw.ToUpperInvariant()].ToString()),
                    _ => JsonValue.Create(raw),
                };
            }

            var values = AssetValues.Check(type.Fields, json, today, new RuleErrors());
            var parent = Get("Parent tag").ToUpperInvariant();
            var asset = Asset.Register(caller.TenantId, type, type.TagFor(first + i), Get("Name"), status, site?.SiteId, Get("Location"),
                parent.Length > 0 ? byTag[parent] : null, values.Values, now);
            db.Assets.Add(asset);
            created.Add(asset);
            await outbox.PublishAsync(asset.Changed(type.Name, "created"));
        }

        import.Committed(created.Count, now);
        await outbox.PublishAsync(caller.Activity(AssetEndpoints.Service, "asset.imported", "asset_type", type.TypeId,
            $"Imported {created.Count} {type.Name} assets from {import.FileName} ({created[0].Tag} to {created[^1].Tag}).", now));
        await outbox.PublishAsync(new ClientAssetsCounted(caller.TenantId, count + created.Count, now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Ok(Response(import, type));
    }

    private static ImportResponse Response(AssetImport i, AssetTypeCopy type)
    {
        var known = Fixed.Concat(type.Fields.SelectMany(f => new[] { f.Label, f.Key })).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new ImportResponse(i.Id, i.TypeId, type.Name, i.FileName, i.Status, i.Columns, i.Columns.Where(c => !known.Contains(c)).ToList(),
            i.Rows.Select(r => new ImportRowResponse(r.Line, r.Values, r.Errors)).ToList(), i.Rows.Count - i.Invalid, i.Invalid, i.Created,
            i.Status == ImportStatus.Preview ? i.CannotCommitReason() : null, i.CreatedAt, i.CommittedAt);
    }
}
