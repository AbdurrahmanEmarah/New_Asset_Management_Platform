using System.Text.RegularExpressions;
using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Contracts.Search;
using Inventra.Search.Data;
using Inventra.Search.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine;

namespace Inventra.Search.Api;

/// <summary>Type: asset, work_order or part. Link is the app path to open it.</summary>
public sealed record SearchResult(string Type, Guid Id, string Title, string Subtitle, string Link, string? SiteName);

/// <summary>Indexing is true while the company's first index is being built (results may be incomplete for a few seconds).</summary>
public sealed record SearchResponse(IReadOnlyList<SearchResult> Items, bool Indexing);

/// <summary>
/// One search box over assets, work orders and parts. Every word must match the start of a word in
/// the result (prefix matching, accents ignored). Each result type keeps its own rules: assets need
/// "View assets" at their site; work orders follow the work order rule (planners see their sites,
/// everyone else their own); parts need "View parts and stock".
/// </summary>
public static partial class SearchEndpoints
{
    public static RouteGroupBuilder MapSearchEndpoints(this RouteGroupBuilder app)
    {
        app.MapGet("/search", Search).WithTags("Search").Produces<SearchResponse>().ProducesValidationProblem()
            .WithSummary("Searches assets (tag, name, type, location, field values), work orders (number, title) and parts (number, name, category). " +
                "q: at least 2 characters. types: comma-separated asset, work_order, part (default all). limit: 1 to 50 (default 20).");
        return app;
    }

    private sealed record Row(string Type, Guid Id, string Title, string Subtitle, string Link, string? SiteName);

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Words();

    /// <summary>Every word as a prefix ("pump 12" finds "Pump-0012…"); nothing but letters and digits reaches to_tsquery.</summary>
    internal static string? Query(string q)
    {
        var words = Words().Matches(q).Select(m => m.Value.ToLowerInvariant()).Distinct().Take(8).ToList();
        return words.Count == 0 ? null : string.Join(" & ", words.Select(w => w + ":*"));
    }

    internal static async Task<IResult> Search(string? q, string? types, int? limit, ClientCaller caller, SearchDbContext db, IMessageBus bus,
        TimeProvider clock, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2) errors.Add("q", "Type at least 2 characters to search.");
        else if (q.Length > 200) errors.Add("q", "Use 200 characters or fewer.");
        var wanted = (types ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => t.ToLowerInvariant()).ToList();
        if (wanted.Count == 0) wanted = [.. SearchDocument.Types];
        if (wanted.Any(t => !SearchDocument.Types.Contains(t))) errors.Add("types", "Use asset, work_order and/or part, separated by commas.");
        if (errors.Any) return errors.ToResult();
        if (Query(q!) is not { } query) return TypedResults.Ok(new SearchResponse([], false));

        // The first search of a company asks the other services for everything once.
        var indexing = false;
        var state = await db.Clients.SingleOrDefaultAsync(ct);
        var now = clock.GetUtcNow();
        if (state is null)
        {
            db.Clients.Add(new ClientState { TenantId = caller.TenantId, IndexRequestedAt = now });
            try
            {
                await db.SaveChangesAsync(ct);
                await bus.PublishAsync(new SearchIndexRequested(caller.TenantId, now));
            }
            catch (DbUpdateException)
            {
                // Two first searches at once: the other one asked.
            }

            indexing = true;
        }
        else indexing = now - state.IndexRequestedAt < TimeSpan.FromSeconds(30);

        // What this caller may see, per type (null site list = every site).
        bool Has(string p) => caller.Has(p);
        Guid[] Sites(params string[] ps) => ps.Where(Has).SelectMany(p => caller.SitesFor(p)?.AsEnumerable() ?? []).Distinct().ToArray();
        bool All(params string[] ps) => ps.Any(p => Has(p) && caller.SitesFor(p) is null);

        var assetOk = wanted.Contains(SearchDocument.Asset) && Has("assets.read");
        var assetAll = All("assets.read");
        var assetSites = Sites("assets.read");
        string[] manage = ["workorders.approve", "workorders.assign", "workorders.close"];
        var woOk = wanted.Contains(SearchDocument.WorkOrder) && (manage.Any(Has) || Has("workorders.read") || Has("workorders.request"));
        var woManageAll = caller.IsSupport || All(manage);
        var woManageSites = Sites(manage);
        var woReadAll = All("workorders.read", "workorders.request");
        var woReadSites = Sites("workorders.read", "workorders.request");
        var me = caller.Info.UserId ?? Guid.Empty;
        var partOk = wanted.Contains(SearchDocument.Part) && Has("inventory.read");
        var take = Math.Clamp(limit ?? 20, 1, 50);

        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT d.type, d.id, d.title, d.subtitle, d.link, s.name AS site_name
            FROM search_documents d
            LEFT JOIN sites s ON s.site_id = d.site_id
            WHERE d.tsv @@ to_tsquery('simple', unaccent({query}))
              AND (
                (d.type = 'asset' AND {assetOk} AND ({assetAll} OR d.site_id = ANY({assetSites})))
                OR (d.type = 'work_order' AND {woOk} AND (
                    {woManageAll} OR d.site_id = ANY({woManageSites})
                    OR ((d.requester_id = {me} OR d.assignee_id = {me}) AND ({woReadAll} OR d.site_id = ANY({woReadSites})))))
                OR (d.type = 'part' AND {partOk}))
            ORDER BY ts_rank(d.tsv, to_tsquery('simple', unaccent({query}))) DESC, d.title
            LIMIT {take}
            """).ToListAsync(ct);
        return TypedResults.Ok(new SearchResponse(rows.Select(r => new SearchResult(r.Type, r.Id, r.Title, r.Subtitle, r.Link, r.SiteName)).ToList(), indexing));
    }
}
