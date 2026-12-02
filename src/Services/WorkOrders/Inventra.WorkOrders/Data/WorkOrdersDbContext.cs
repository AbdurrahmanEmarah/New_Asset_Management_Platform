using System.Globalization;
using Inventra.BuildingBlocks.Data;
using Inventra.WorkOrders.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Inventra.WorkOrders.Data;

/// <summary>Work Orders' database. Every client table has tenant_id and a forced row-level security policy.</summary>
public sealed class WorkOrdersDbContext(DbContextOptions<WorkOrdersDbContext> options) : DbContext(options)
{
    public const string OpenPerScheduleIndex = "ix_work_orders_open_per_schedule_asset";

    public static readonly string[] TenantTables =
        ["work_orders", "assets", "client_state", "pm_schedules", "meter_readings", "meter_baselines", "number_counters", "overdue_notices"];
    public static readonly string[] SharedTables = ["pm_clients"];

    public DbSet<WorkOrder> WorkOrders => Set<WorkOrder>();
    public DbSet<AssetCopy> Assets => Set<AssetCopy>();
    public DbSet<ClientState> Clients => Set<ClientState>();
    public DbSet<PmSchedule> Schedules => Set<PmSchedule>();
    public DbSet<MeterReading> Readings => Set<MeterReading>();
    public DbSet<MeterBaseline> Baselines => Set<MeterBaseline>();
    public DbSet<PmClient> PmClients => Set<PmClient>();
    public DbSet<OverdueNotice> OverdueNotices => Set<OverdueNotice>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<WorkOrder>(e =>
        {
            e.ToTable("work_orders");
            e.HasKey(w => w.Id);
            e.Property(w => w.Number).HasMaxLength(16);
            e.Property(w => w.Title).HasMaxLength(WorkOrder.TitleMax);
            e.Property(w => w.Description).HasMaxLength(WorkOrder.DescriptionMax);
            e.Property(w => w.Priority).HasConversion<string>().HasMaxLength(16);
            e.Property(w => w.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(w => w.RequesterName).HasMaxLength(200);
            e.Property(w => w.AssigneeName).HasMaxLength(200);
            e.Property(w => w.HoldReason).HasMaxLength(500);
            e.Property(w => w.CancelReason).HasMaxLength(500);
            e.Property(w => w.CompletedByName).HasMaxLength(200);
            e.Property(w => w.Checklist).HasJsonConversion();
            e.Property(w => w.Notes).HasJsonConversion();
            e.Property(w => w.Labour).HasJsonConversion();
            e.Property(w => w.History).HasJsonConversion();
            e.Ignore(w => w.LabourMinutes);
            e.Ignore(w => w.IsOpen);
            e.HasIndex(w => new { w.TenantId, w.Number }).IsUnique();
            e.HasIndex(w => new { w.TenantId, w.Status });
            e.HasIndex(w => new { w.TenantId, w.AssetId });
            e.HasIndex(w => new { w.TenantId, w.AssigneeId });
            // The database itself refuses a second open work order from one schedule for one asset.
            e.HasIndex(w => new { w.ScheduleId, w.AssetId }).IsUnique().HasDatabaseName(OpenPerScheduleIndex)
                .HasFilter("schedule_id IS NOT NULL AND status IN ('Requested','Approved','Assigned','InProgress','OnHold')");
            e.Property<uint>("RowVersion").IsRowVersion();
        });

        model.Entity<AssetCopy>(e =>
        {
            e.ToTable("assets");
            e.HasKey(a => a.AssetId);
            e.Property(a => a.Tag).HasMaxLength(20);
            e.Property(a => a.Name).HasMaxLength(160);
            e.Property(a => a.TypeName).HasMaxLength(120);
            e.HasIndex(a => new { a.TenantId, a.TypeId, a.SiteId });
        });

        model.Entity<ClientState>(e =>
        {
            e.ToTable("client_state");
            e.HasKey(c => c.TenantId);
        });

        model.Entity<PmSchedule>(e =>
        {
            e.ToTable("pm_schedules");
            e.HasKey(s => s.Id);
            e.Property(s => s.Title).HasMaxLength(WorkOrder.TitleMax);
            e.Property(s => s.Description).HasMaxLength(WorkOrder.DescriptionMax);
            e.Property(s => s.Unit).HasConversion<string>().HasMaxLength(16);
            e.Property(s => s.MeterUnit).HasMaxLength(16);
            e.Property(s => s.Priority).HasConversion<string>().HasMaxLength(16);
            e.Property(s => s.Checklist).HasJsonConversion();
            e.Ignore(s => s.IsMeter);
            e.HasIndex(s => s.TenantId);
            e.Property<uint>("RowVersion").IsRowVersion();
        });

        model.Entity<MeterReading>(e =>
        {
            e.ToTable("meter_readings");
            e.HasKey(r => r.Id);
            e.Property(r => r.Unit).HasMaxLength(16);
            e.Property(r => r.Source).HasMaxLength(64);
            e.HasIndex(r => new { r.TenantId, r.AssetId, r.Unit, r.At });
        });

        model.Entity<MeterBaseline>(e =>
        {
            e.ToTable("meter_baselines");
            e.HasKey(b => new { b.ScheduleId, b.AssetId });
        });

        model.Entity<PmClient>(e =>
        {
            e.ToTable("pm_clients");
            e.HasKey(c => c.ClientId);
        });

        model.Entity<OverdueNotice>(e =>
        {
            e.ToTable("overdue_notices");
            e.HasKey(n => new { n.WorkOrderId, n.OnDate });
        });

        model.Entity<NumberCounter>(e =>
        {
            e.ToTable("number_counters");
            e.HasKey(c => c.TenantId);
        });
    }

    /// <summary>
    /// Saves news about an asset in one statement, so two deliveries at once can't both insert. Older
    /// news (an earlier changedAt) never overwrites newer. True when this news was applied.
    /// </summary>
    public async Task<bool> UpsertAssetAsync(Guid tenantId, Guid assetId, string tag, string name, Guid typeId, Guid? siteId, bool retired,
        DateTimeOffset at, CancellationToken ct, string typeName = "") =>
        await Database.ExecuteSqlAsync($"""
            INSERT INTO assets (asset_id, tenant_id, tag, name, type_id, type_name, site_id, retired, changed_at)
            VALUES ({assetId}, {tenantId}, {tag}, {name}, {typeId}, {typeName}, {siteId}, {retired}, {at})
            ON CONFLICT (asset_id) DO UPDATE SET
                tag = excluded.tag, name = excluded.name, type_id = excluded.type_id,
                type_name = CASE WHEN excluded.type_name = '' THEN assets.type_name ELSE excluded.type_name END, site_id = excluded.site_id,
                retired = excluded.retired, changed_at = excluded.changed_at
            WHERE assets.changed_at <= excluded.changed_at
            """, ct) == 1;

    /// <summary>Puts the client on the background run's list (PM generation and overdue notices), once.</summary>
    public Task VisitClientAsync(Guid tenantId, CancellationToken ct) =>
        Database.ExecuteSqlAsync($"INSERT INTO pm_clients (client_id) VALUES ({tenantId}) ON CONFLICT DO NOTHING", ct);

    /// <summary>
    /// Takes the next work order number for the client atomically, inside the transaction that saves the
    /// work order (the counter row stays locked until it ends), so parallel requests never share a number.
    /// </summary>
    public async Task<string> TakeNumberAsync(Guid tenantId, CancellationToken ct)
    {
        await using var command = Database.GetDbConnection().CreateCommand();
        command.Transaction = Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("Take a work order number inside the transaction that saves the work order.");
        command.CommandText = """
            INSERT INTO number_counters (tenant_id, next_number) VALUES (@tenant, 2)
            ON CONFLICT (tenant_id) DO UPDATE SET next_number = number_counters.next_number + 1
            RETURNING next_number - 1
            """;
        command.Parameters.Add(new Npgsql.NpgsqlParameter("tenant", tenantId));
        var number = Convert.ToInt32(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        return $"WO-{number:D6}";
    }
}

/// <summary>Work Orders told everyone this work order was overdue on this day (so it does that once a day).</summary>
public sealed class OverdueNotice
{
    public Guid TenantId { get; set; }
    public Guid WorkOrderId { get; set; }
    public DateOnly OnDate { get; set; }
}

/// <summary>The next work order number of a client (see TakeNumberAsync).</summary>
public sealed class NumberCounter
{
    public Guid TenantId { get; set; }
    public int NextNumber { get; set; }
}
