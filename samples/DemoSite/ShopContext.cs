using DynamicApiIntegration.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace DemoSite;

/// <summary>The "shop" application's own context: its orders, plus the library's configuration, log and outbox tables.</summary>
public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>().Property(o => o.Total).HasConversion<double>();
        modelBuilder.ApplyDynamicApiIntegrationConfigurations(this, tablePrefix: "dai_");
        modelBuilder.ApplyDynamicApiOutboxConfigurations(this, tablePrefix: "dai_");
    }
}

public sealed class Order
{
    public int Id { get; set; }

    public string Customer { get; set; } = string.Empty;

    public decimal Total { get; set; }

    public string Via { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
}
