using Inventra.Search.Domain;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Search.Data;

public sealed class SearchDbContext(DbContextOptions<SearchDbContext> options) : DbContext(options)
{
    public static readonly string[] TenantTables = ["search_documents", "sites", "client_state"];

    public DbSet<SearchDocument> Documents => Set<SearchDocument>();
    public DbSet<SiteName> Sites => Set<SiteName>();
    public DbSet<ClientState> Clients => Set<ClientState>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<SearchDocument>(e =>
        {
            e.ToTable("search_documents");
            e.HasKey(d => d.Id);
            e.Property(d => d.Type).HasMaxLength(16);
            e.Property(d => d.Title).HasMaxLength(300);
            e.Property(d => d.Subtitle).HasMaxLength(300);
            e.Property(d => d.Link).HasMaxLength(300);
            e.Property(d => d.Body).HasMaxLength(5000);
            e.HasIndex(d => d.Tsv).HasMethod("GIN");
            e.HasIndex(d => new { d.TenantId, d.Type });
        });

        model.Entity<SiteName>(e =>
        {
            e.ToTable("sites");
            e.HasKey(s => s.SiteId);
            e.Property(s => s.Name).HasMaxLength(120);
        });

        model.Entity<ClientState>(e =>
        {
            e.ToTable("client_state");
            e.HasKey(c => c.TenantId);
        });
    }

    /// <summary>
    /// Saves a document in one statement (parallel or repeated deliveries are safe; older news never
    /// overwrites newer) and computes its search vector: title weighted A, the rest B, accents removed.
    /// Hyphens, underscores and slashes become spaces first, so "PMP-000012" is the words "pmp" and
    /// "000012" (PostgreSQL would otherwise read "-000012" as a negative number).
    /// </summary>
    public Task<int> UpsertAsync(SearchDocument d, CancellationToken ct) => Database.ExecuteSqlAsync($"""
        INSERT INTO search_documents (id, tenant_id, type, title, subtitle, link, body, site_id, requester_id, assignee_id, changed_at, tsv)
        VALUES ({d.Id}, {d.TenantId}, {d.Type}, {d.Title}, {d.Subtitle}, {d.Link}, {d.Body}, {d.SiteId}, {d.RequesterId}, {d.AssigneeId}, {d.ChangedAt},
            setweight(to_tsvector('simple', unaccent(regexp_replace({d.Title}, '[-_/]', ' ', 'g'))), 'A')
            || setweight(to_tsvector('simple', unaccent(regexp_replace({d.Subtitle} || ' ' || {d.Body}, '[-_/]', ' ', 'g'))), 'B'))
        ON CONFLICT (id) DO UPDATE SET
            type = excluded.type, title = excluded.title, subtitle = excluded.subtitle, link = excluded.link, body = excluded.body,
            site_id = excluded.site_id, requester_id = excluded.requester_id, assignee_id = excluded.assignee_id,
            changed_at = excluded.changed_at, tsv = excluded.tsv
        WHERE search_documents.changed_at <= excluded.changed_at
        """, ct);
}
