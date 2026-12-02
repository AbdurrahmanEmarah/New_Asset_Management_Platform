using Inventra.BuildingBlocks.Data;
using Inventra.Contracts.Access;
using Inventra.Contracts.Assets;
using Inventra.Contracts.Inventory;
using Inventra.Contracts.WorkOrders;
using Inventra.Search.Data;
using Inventra.Search.Domain;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Search.Messaging;

/// <summary>Keeps the index in step with Assets, Work Orders, Inventory and Access. Every write is an upsert ordered by time.</summary>
public static class IndexHandler
{
    public static async Task Handle(AssetChanged m, SearchDbContext db, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(m.ClientId, ct);
        var subtitle = string.Join(" · ", new[] { m.TypeName, m.Retired ? "Retired" : "", m.Location }.Where(x => x.Length > 0));
        await db.UpsertAsync(new SearchDocument
        {
            Id = m.AssetId, TenantId = m.ClientId, Type = SearchDocument.Asset, Title = Cut($"{m.Tag} {m.Name}", 300), Subtitle = Cut(subtitle, 300),
            Link = $"/assets/{m.AssetId}", Body = Cut(m.ValuesText, 5000), SiteId = m.SiteId, ChangedAt = m.OccurredAt,
        }, ct);
    }

    public static async Task Handle(WorkOrderStatusChanged m, SearchDbContext db, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(m.ClientId, ct);
        var status = m.To.Replace('_', ' ');
        var title = string.IsNullOrEmpty(m.Title)
            ? await db.Documents.Where(d => d.Id == m.WorkOrderId).Select(d => d.Title).FirstOrDefaultAsync(ct) ?? m.Number
            : $"{m.Number} {m.Title}";
        await db.UpsertAsync(new SearchDocument
        {
            Id = m.WorkOrderId, TenantId = m.ClientId, Type = SearchDocument.WorkOrder, Title = Cut(title, 300),
            Subtitle = Cut(m.AssigneeName is { Length: > 0 } a ? $"{char.ToUpperInvariant(status[0])}{status[1..]} · {a}" : $"{char.ToUpperInvariant(status[0])}{status[1..]}", 300),
            Link = $"/work-orders/{m.WorkOrderId}", SiteId = m.SiteId, RequesterId = m.RequesterId, AssigneeId = m.AssigneeId, ChangedAt = m.OccurredAt,
        }, ct);
    }

    public static async Task Handle(PartChanged m, SearchDbContext db, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(m.ClientId, ct);
        var subtitle = string.Join(" · ", new[] { m.Category, m.Unit, m.Active ? "" : "Archived" }.Where(x => x.Length > 0));
        await db.UpsertAsync(new SearchDocument
        {
            Id = m.PartId, TenantId = m.ClientId, Type = SearchDocument.Part, Title = Cut($"{m.Number} {m.Name}", 300), Subtitle = Cut(subtitle, 300),
            Link = $"/inventory/parts/{m.PartId}", ChangedAt = m.OccurredAt,
        }, ct);
    }

    public static Task Handle(SiteCreated m, SearchDbContext db, ITenantContext tenant, CancellationToken ct) => SiteAsync(m.ClientId, m.SiteId, m.Name, m.OccurredAt, db, tenant, ct);

    public static Task Handle(SiteUpdated m, SearchDbContext db, ITenantContext tenant, CancellationToken ct) => SiteAsync(m.ClientId, m.SiteId, m.Name, m.OccurredAt, db, tenant, ct);

    private static async Task SiteAsync(Guid clientId, Guid siteId, string name, DateTimeOffset at, SearchDbContext db, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(clientId, ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO sites (site_id, tenant_id, name, changed_at) VALUES ({siteId}, {clientId}, {name}, {at})
            ON CONFLICT (site_id) DO UPDATE SET name = excluded.name, changed_at = excluded.changed_at
            WHERE sites.changed_at <= excluded.changed_at
            """, ct);
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;
}
