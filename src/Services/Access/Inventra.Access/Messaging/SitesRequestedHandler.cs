using Inventra.Access.Data;
using Inventra.BuildingBlocks.Data;
using Inventra.Contracts.Access;
using Inventra.Contracts.Assets;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Inventra.Access.Messaging;

/// <summary>
/// The one-off backfill for site sync: Assets or Inventory asks for a client's sites (it has none yet), and Access
/// sends every site of that client again. Works inside one client, so row-level security still applies.
/// </summary>
public static class SitesRequestedHandler
{
    public static Task Handle(SitesRequested message, AccessDbContext db, ITenantContext tenant, IDbContextOutbox<AccessDbContext> outbox, CancellationToken ct) =>
        ResendAsync(message.ClientId, message.RequestedAt, db, tenant, outbox, ct);

    /// <summary>The same backfill for Inventory.</summary>
    public static Task Handle(Contracts.Inventory.InventorySitesRequested message, AccessDbContext db, ITenantContext tenant, IDbContextOutbox<AccessDbContext> outbox, CancellationToken ct) =>
        ResendAsync(message.ClientId, message.RequestedAt, db, tenant, outbox, ct);

    /// <summary>The same for Search's first index of the client (site names on results).</summary>
    public static Task Handle(Contracts.Search.SearchIndexRequested message, AccessDbContext db, ITenantContext tenant, IDbContextOutbox<AccessDbContext> outbox, CancellationToken ct) =>
        ResendAsync(message.ClientId, message.RequestedAt, db, tenant, outbox, ct);

    private static async Task ResendAsync(Guid clientId, DateTimeOffset at, AccessDbContext db, ITenantContext tenant, IDbContextOutbox<AccessDbContext> outbox, CancellationToken ct)
    {
        await tenant.UseAsync(clientId, ct);
        foreach (var site in await db.Sites.AsNoTracking().ToListAsync(ct))
            await outbox.PublishAsync(new SiteUpdated(site.TenantId, site.Id, site.Name, site.Code, site.IsActive, at));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }
}
