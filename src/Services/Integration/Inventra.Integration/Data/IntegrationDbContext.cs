using Inventra.Integration.Domain;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Integration.Data;

public sealed class IntegrationDbContext(DbContextOptions<IntegrationDbContext> options) : DbContext(options)
{
    public static readonly string[] TenantTables = ["api_keys", "webhook_subscriptions", "webhook_deliveries"];

    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<WebhookSubscription> Webhooks => Set<WebhookSubscription>();
    public DbSet<WebhookDelivery> Deliveries => Set<WebhookDelivery>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<ApiKey>(e =>
        {
            e.ToTable("api_keys");
            e.HasKey(k => k.Id);
            e.Property(k => k.Name).HasMaxLength(ApiKey.NameMax);
            e.Property(k => k.Hint).HasMaxLength(8);
            e.Property(k => k.SecretHash).HasMaxLength(64);
            e.HasIndex(k => k.SecretHash).IsUnique();
            e.Property(k => k.CreatedByName).HasMaxLength(200);
            e.Property(k => k.RevokedByName).HasMaxLength(200);
            e.Property(k => k.Version).IsRowVersion();
        });

        model.Entity<WebhookSubscription>(e =>
        {
            e.ToTable("webhook_subscriptions");
            e.HasKey(w => w.Id);
            e.Property(w => w.Name).HasMaxLength(WebhookSubscription.NameMax);
            e.Property(w => w.Url).HasMaxLength(500);
            e.Property(w => w.Secret).HasMaxLength(80);
            e.Property(w => w.DisabledReason).HasMaxLength(500);
            e.Property(w => w.CreatedByName).HasMaxLength(200);
            e.Property(w => w.Version).IsRowVersion();
        });

        model.Entity<WebhookDelivery>(e =>
        {
            e.ToTable("webhook_deliveries");
            e.HasKey(d => d.Id);
            e.Property(d => d.Event).HasMaxLength(60);
            e.Property(d => d.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(d => d.LastError).HasMaxLength(500);
            e.HasIndex(d => new { d.TenantId, d.SubscriptionId, d.CreatedAt });
        });
    }
}
