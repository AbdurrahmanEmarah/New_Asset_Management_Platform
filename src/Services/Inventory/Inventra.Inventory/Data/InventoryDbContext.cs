using System.Globalization;
using Inventra.BuildingBlocks.Data;
using Inventra.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Inventra.Inventory.Data;

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options)
{
    public const string PartNumberIndex = "ix_parts_tenant_id_normalized_number";
    public const string StoreNameIndex = "ix_stores_tenant_id_site_id_normalized_name";

    public static readonly string[] TenantTables =
    [
        "parts", "stores", "stock_levels", "stock_movements", "part_lines", "work_orders", "purchase_requests", "sites", "client_state",
        "low_stock_notices", "number_counters",
    ];

    public DbSet<Part> Parts => Set<Part>();
    public DbSet<Store> Stores => Set<Store>();
    public DbSet<StockLevel> StockLevels => Set<StockLevel>();
    public DbSet<StockMovement> Movements => Set<StockMovement>();
    public DbSet<PartLine> PartLines => Set<PartLine>();
    public DbSet<WorkOrderCopy> WorkOrders => Set<WorkOrderCopy>();
    public DbSet<PurchaseRequest> PurchaseRequests => Set<PurchaseRequest>();
    public DbSet<SiteCopy> Sites => Set<SiteCopy>();
    public DbSet<ClientState> Clients => Set<ClientState>();
    public DbSet<LowStockNotice> LowStockNotices => Set<LowStockNotice>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Part>(e =>
        {
            e.ToTable("parts");
            e.HasKey(p => p.Id);
            e.Property(p => p.Number).HasMaxLength(Part.NumberMax);
            e.Property(p => p.NormalizedNumber).HasMaxLength(Part.NumberMax);
            e.Property(p => p.Name).HasMaxLength(Part.NameMax);
            e.Property(p => p.Description).HasMaxLength(Part.DescriptionMax);
            e.Property(p => p.Unit).HasMaxLength(Part.UnitMax);
            e.Property(p => p.Category).HasMaxLength(Part.CategoryMax);
            e.Property(p => p.UnitCost).HasPrecision(14, 4);
            e.HasIndex(p => new { p.TenantId, p.NormalizedNumber }).IsUnique().HasDatabaseName(PartNumberIndex);
            e.Property(p => p.Version).IsRowVersion();
        });

        model.Entity<Store>(e =>
        {
            e.ToTable("stores");
            e.HasKey(s => s.Id);
            e.Property(s => s.Name).HasMaxLength(Store.NameMax);
            e.Property(s => s.NormalizedName).HasMaxLength(Store.NameMax);
            e.HasIndex(s => new { s.TenantId, s.SiteId, s.NormalizedName }).IsUnique().HasDatabaseName(StoreNameIndex);
            e.Property(s => s.Version).IsRowVersion();
        });

        model.Entity<StockLevel>(e =>
        {
            e.ToTable("stock_levels");
            e.HasKey(s => new { s.StoreId, s.PartId });
            e.Property(s => s.OnHand).HasPrecision(14, 3);
            e.Property(s => s.Reserved).HasPrecision(14, 3);
            e.Property(s => s.MinLevel).HasPrecision(14, 3);
            e.Property(s => s.ReorderQuantity).HasPrecision(14, 3);
            e.Property(s => s.Bin).HasMaxLength(StockLevel.BinMax);
            e.HasIndex(s => new { s.TenantId, s.PartId });
        });

        model.Entity<StockMovement>(e =>
        {
            e.ToTable("stock_movements");
            e.HasKey(m => m.Id);
            e.Property(m => m.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(m => m.Quantity).HasPrecision(14, 3);
            e.Property(m => m.OnHandAfter).HasPrecision(14, 3);
            e.Property(m => m.UnitCost).HasPrecision(14, 4);
            e.Property(m => m.Reason).HasMaxLength(500);
            e.Property(m => m.WorkOrderNumber).HasMaxLength(20);
            e.Property(m => m.ByName).HasMaxLength(200);
            e.HasIndex(m => new { m.TenantId, m.StoreId, m.PartId, m.At });
            e.HasIndex(m => new { m.TenantId, m.WorkOrderId });
        });

        model.Entity<PartLine>(e =>
        {
            e.ToTable("part_lines");
            e.HasKey(l => l.Id);
            e.Property(l => l.State).HasConversion<string>().HasMaxLength(16);
            e.Property(l => l.Planned).HasPrecision(14, 3);
            e.Property(l => l.Used).HasPrecision(14, 3);
            e.Property(l => l.Issued).HasPrecision(14, 3);
            e.Property(l => l.AddedByName).HasMaxLength(200);
            e.HasIndex(l => new { l.TenantId, l.WorkOrderId });
            e.Property(l => l.Version).IsRowVersion();
        });

        model.Entity<WorkOrderCopy>(e =>
        {
            e.ToTable("work_orders");
            e.HasKey(w => w.WorkOrderId);
            e.Property(w => w.Number).HasMaxLength(20);
            e.Property(w => w.Title).HasMaxLength(200);
            e.Property(w => w.Status).HasMaxLength(16);
            e.Property(w => w.AssetTag).HasMaxLength(20);
        });

        model.Entity<PurchaseRequest>(e =>
        {
            e.ToTable("purchase_requests");
            e.HasKey(p => p.Id);
            e.Property(p => p.Number).HasMaxLength(20);
            e.Property(p => p.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(p => p.Lines).HasJsonConversion();
            e.Property(p => p.Note).HasMaxLength(PurchaseRequest.NoteMax);
            e.Property(p => p.RequestedByName).HasMaxLength(200);
            e.Property(p => p.DecidedByName).HasMaxLength(200);
            e.Property(p => p.RejectReason).HasMaxLength(500);
            e.HasIndex(p => new { p.TenantId, p.Number }).IsUnique();
            e.Property(p => p.Version).IsRowVersion();
        });

        model.Entity<SiteCopy>(e =>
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

        model.Entity<LowStockNotice>(e =>
        {
            e.ToTable("low_stock_notices");
            e.HasKey(n => new { n.StoreId, n.PartId, n.OnDate });
        });

        model.Entity<NumberCounter>(e =>
        {
            e.ToTable("number_counters");
            e.HasKey(c => c.TenantId);
        });
    }

    /// <summary>
    /// The stock level of a part in a store, created at zero if it's the first time, and locked
    /// (SELECT … FOR UPDATE) until the transaction ends, so two movements can't both spend the same stock.
    /// </summary>
    public async Task<StockLevel> LockStockAsync(Guid tenantId, Guid storeId, Guid partId, DateTimeOffset now, CancellationToken ct)
    {
        _ = Database.CurrentTransaction ?? throw new InvalidOperationException("Lock stock inside the transaction that changes it.");
        await Database.ExecuteSqlAsync($"""
            INSERT INTO stock_levels (tenant_id, store_id, part_id, on_hand, reserved, min_level, reorder_quantity, bin, updated_at)
            VALUES ({tenantId}, {storeId}, {partId}, 0, 0, 0, 0, '', {now})
            ON CONFLICT (store_id, part_id) DO NOTHING
            """, ct);
        return await StockLevels.FromSql($"SELECT * FROM stock_levels WHERE store_id = {storeId} AND part_id = {partId} FOR UPDATE").SingleAsync(ct);
    }

    /// <summary>Takes the next purchase request number (PR-000001) inside the transaction that saves it.</summary>
    public async Task<string> TakeNumberAsync(Guid tenantId, CancellationToken ct)
    {
        await using var command = Database.GetDbConnection().CreateCommand();
        command.Transaction = Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("Take a purchase request number inside the transaction that saves it.");
        command.CommandText = """
            INSERT INTO number_counters (tenant_id, next_number) VALUES (@tenant, 2)
            ON CONFLICT (tenant_id) DO UPDATE SET next_number = number_counters.next_number + 1
            RETURNING next_number - 1
            """;
        command.Parameters.Add(new Npgsql.NpgsqlParameter("tenant", tenantId));
        var number = Convert.ToInt32(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        return $"PR-{number:D6}";
    }

    /// <summary>Saves news about a work order in one statement (parallel or late deliveries are safe; older news never wins).</summary>
    public async Task UpsertWorkOrderAsync(Guid tenantId, Guid workOrderId, string number, string title, Guid? siteId, string status, Guid? assigneeId,
        DateTimeOffset at, CancellationToken ct, Guid? assetId = null, string assetTag = "") =>
        await Database.ExecuteSqlAsync($"""
            INSERT INTO work_orders (work_order_id, tenant_id, number, title, site_id, status, assignee_id, asset_id, asset_tag, changed_at)
            VALUES ({workOrderId}, {tenantId}, {number}, {title}, {siteId}, {status}, {assigneeId}, {assetId}, {assetTag}, {at})
            ON CONFLICT (work_order_id) DO UPDATE SET
                number = excluded.number, title = CASE WHEN excluded.title = '' THEN work_orders.title ELSE excluded.title END,
                asset_id = COALESCE(excluded.asset_id, work_orders.asset_id),
                asset_tag = CASE WHEN excluded.asset_tag = '' THEN work_orders.asset_tag ELSE excluded.asset_tag END,
                site_id = excluded.site_id, status = excluded.status, assignee_id = excluded.assignee_id, changed_at = excluded.changed_at
            WHERE work_orders.changed_at <= excluded.changed_at
            """, ct);
}
