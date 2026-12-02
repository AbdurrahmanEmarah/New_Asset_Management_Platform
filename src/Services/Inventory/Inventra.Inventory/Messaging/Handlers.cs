using Inventra.BuildingBlocks.Data;
using Inventra.Contracts.Access;
using Inventra.Contracts.Shared;
using Inventra.Contracts.WorkOrders;
using Inventra.Inventory.Api;
using Inventra.Inventory.Data;
using Inventra.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Inventra.Inventory.Messaging;

/// <summary>Keeps Inventory's copy of the client's sites in step with Access.</summary>
public static class SiteSyncHandler
{
    public static Task Handle(SiteCreated m, InventoryDbContext db, ITenantContext tenant, CancellationToken ct) =>
        ApplyAsync(m.ClientId, m.SiteId, m.Name, m.IsActive, m.OccurredAt, db, tenant, ct);

    public static Task Handle(SiteUpdated m, InventoryDbContext db, ITenantContext tenant, CancellationToken ct) =>
        ApplyAsync(m.ClientId, m.SiteId, m.Name, m.IsActive, m.OccurredAt, db, tenant, ct);

    private static async Task ApplyAsync(Guid clientId, Guid siteId, string name, bool active, DateTimeOffset at, InventoryDbContext db, ITenantContext tenant, CancellationToken ct)
    {
        await tenant.UseAsync(clientId, ct);
        var site = await db.Sites.FirstOrDefaultAsync(s => s.SiteId == siteId, ct);
        if (site is null) db.Sites.Add(site = SiteCopy.Create(clientId, siteId));
        if (!site.TryApply(name, active, at)) return;
        await db.SaveChangesAsync(ct); // a parallel first delivery of the same site fails here and is retried by Wolverine, then applies or is ignored as older
    }
}

/// <summary>
/// Follows work orders: keeps the copy used to check who may plan parts, gives reservations back when a
/// work order is cancelled, and takes the parts from the stores when it's completed. Each line is
/// handled once (its state moves on), so redelivered events change nothing.
/// </summary>
public static class WorkOrderEventsHandler
{
    public const string ActorName = "Inventory";

    public static async Task Handle(WorkOrderStatusChanged m, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, ITenantContext tenant,
        Ledger ledger, CancellationToken ct)
    {
        await tenant.UseAsync(m.ClientId, ct);
        await db.UpsertWorkOrderAsync(m.ClientId, m.WorkOrderId, m.Number, m.Title, m.SiteId, m.To, m.AssigneeId, m.OccurredAt, ct, m.AssetId, m.AssetTag);
        if (m.To != "cancelled") return;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var lines = await db.PartLines.FromSql($"SELECT *, xmin FROM part_lines WHERE work_order_id = {m.WorkOrderId} AND state = 'Planned' FOR UPDATE").ToListAsync(ct);
        if (lines.Count == 0) return;
        var (parts, stores) = await LookupsAsync(db, lines, ct);
        foreach (var line in lines)
        {
            await ledger.ReserveAsync(parts[line.PartId], stores[line.StoreId], -line.Planned, ct);
            line.MarkReleased(ledger.Now);
        }

        await outbox.PublishAsync(Activity(m.ClientId, "workorder_part.released", m.WorkOrderId,
            $"{m.Number} was cancelled, so its reserved parts were released: {Describe(lines, parts, stores, l => l.Planned)}.", ledger.Now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }

    public static async Task Handle(WorkOrderCompleted m, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox, ITenantContext tenant,
        Ledger ledger, ILogger<Ledger> log, CancellationToken ct)
    {
        await tenant.UseAsync(m.ClientId, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var lines = await db.PartLines.FromSql($"SELECT *, xmin FROM part_lines WHERE work_order_id = {m.WorkOrderId} AND state = 'Planned' FOR UPDATE").ToListAsync(ct);
        if (lines.Count == 0) return;
        var (parts, stores) = await LookupsAsync(db, lines, ct);
        var shortages = new List<string>();
        foreach (var line in lines)
        {
            var part = parts[line.PartId];
            var store = stores[line.StoreId];
            await ledger.ReserveAsync(part, store, -line.Planned, ct);
            var level = await db.LockStockAsync(m.ClientId, store.Id, part.Id, ledger.Now, ct);
            // The reservation held the stock, so this only falls short if someone adjusted it away meanwhile.
            // Never go below zero: issue what's there and say so in the audit log.
            var issue = Math.Min(line.ToIssue, Math.Max(level.OnHand, 0));
            if (issue < line.ToIssue)
            {
                shortages.Add($"{line.ToIssue - issue:0.###} {part.Unit} of {part.Number} short in {store.Name}");
                log.LogWarning("Work order {Number}: only {Issued} of {Wanted} {Unit} of {Part} could be issued from {Store}.", m.Number, issue, line.ToIssue, part.Unit, part.Number, store.Name);
            }

            if (issue > 0)
                await ledger.MoveAsync(part, store, MovementKind.Issue, -issue, $"Work order {m.Number}", m.CompletedByName, ct,
                    workOrderId: m.WorkOrderId, workOrderNumber: m.Number);
            line.MarkIssued(issue, ledger.Now);
        }

        await outbox.PublishAsync(Activity(m.ClientId, "workorder_part.issued", m.WorkOrderId,
            $"{m.Number} was completed, so its parts were issued: {Describe(lines, parts, stores, l => l.Issued)}."
            + (shortages.Count > 0 ? $" Not enough stock for: {string.Join("; ", shortages)}. Check the stock count." : ""), ledger.Now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }

    private static async Task<(Dictionary<Guid, Part> Parts, Dictionary<Guid, Store> Stores)> LookupsAsync(InventoryDbContext db, List<PartLine> lines, CancellationToken ct)
    {
        var partIds = lines.Select(l => l.PartId).Distinct().ToList();
        var storeIds = lines.Select(l => l.StoreId).Distinct().ToList();
        return (await db.Parts.AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct),
            await db.Stores.AsNoTracking().Where(s => storeIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct));
    }

    private static string Describe(List<PartLine> lines, Dictionary<Guid, Part> parts, Dictionary<Guid, Store> stores, Func<PartLine, decimal> quantity) =>
        string.Join(", ", lines.Select(l => $"{quantity(l):0.###} {parts[l.PartId].Unit} {parts[l.PartId].Number} ({stores[l.StoreId].Name})"));

    private static ClientActivityRecorded Activity(Guid clientId, string action, Guid workOrderId, string details, DateTimeOffset now) =>
        new(clientId, "inventory", "inventory", ActorName, "system", action, "work_order", workOrderId, details.Length > 2000 ? details[..2000] : details, null, now);
}

/// <summary>Search's first index of the client: every part again.</summary>
public static class SearchIndexRequestedHandler
{
    public static async Task Handle(Contracts.Search.SearchIndexRequested m, InventoryDbContext db, ITenantContext tenant, IDbContextOutbox<InventoryDbContext> outbox, CancellationToken ct)
    {
        await tenant.UseAsync(m.ClientId, ct);
        foreach (var p in await db.Parts.AsNoTracking().ToListAsync(ct)) await outbox.PublishAsync(CatalogueEndpoints.Changed(p, p.UpdatedAt));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }
}
