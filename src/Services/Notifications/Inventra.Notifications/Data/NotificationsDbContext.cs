using Inventra.Notifications.Domain;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Notifications.Data;

public sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : DbContext(options)
{
    public const string DedupeIndex = "ix_notifications_tenant_id_dedupe_key";
    public static readonly string[] TenantTables = ["notifications", "notification_reads"];

    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationRead> Reads => Set<NotificationRead>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Notification>(e =>
        {
            e.ToTable("notifications");
            e.HasKey(n => n.Id);
            e.Property(n => n.AudiencePermission).HasMaxLength(64);
            e.Property(n => n.Kind).HasMaxLength(32);
            e.Property(n => n.Title).HasMaxLength(Notification.TitleMax);
            e.Property(n => n.Body).HasMaxLength(Notification.BodyMax);
            e.Property(n => n.Link).HasMaxLength(300);
            e.Property(n => n.DedupeKey).HasMaxLength(200);
            e.HasIndex(n => new { n.TenantId, n.DedupeKey }).IsUnique().HasDatabaseName(DedupeIndex);
            e.HasIndex(n => new { n.TenantId, n.UserId, n.At });
            e.HasIndex(n => new { n.TenantId, n.SiteId, n.At }).HasFilter("user_id IS NULL");
        });

        model.Entity<NotificationRead>(e =>
        {
            e.ToTable("notification_reads");
            e.HasKey(r => new { r.NotificationId, r.UserId });
            e.HasIndex(r => new { r.TenantId, r.UserId });
        });
    }
}
