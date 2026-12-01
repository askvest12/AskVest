using AskVest.Modules.Portfolio.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Portfolio.Persistence;

public class PortfolioDbContext(DbContextOptions<PortfolioDbContext> options) : DbContext(options)
{
    public const string Schema = "portfolio";
    public const string HistoryTable = "__ef_migrations_history";

    public DbSet<WatchlistItem> WatchlistItems => Set<WatchlistItem>();

    public DbSet<PortfolioSnapshot> PortfolioSnapshots => Set<PortfolioSnapshot>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<WatchlistItem>(entity =>
        {
            entity.ToTable("watchlist_items");
            entity.HasKey(item => new { item.UserId, item.InstrumentId });
            entity.Property(item => item.InstrumentId).HasMaxLength(64).IsRequired();
            entity.Property(item => item.AddedAt).IsRequired();
            entity.HasIndex(item => new { item.UserId, item.AddedAt });
        });

        modelBuilder.Entity<PortfolioSnapshot>(entity =>
        {
            entity.ToTable("portfolio_snapshots");
            entity.HasKey(snapshot => snapshot.Id);
            entity.Property(snapshot => snapshot.Book).HasMaxLength(16).IsRequired();
            entity.Property(snapshot => snapshot.Kind).HasMaxLength(16).IsRequired();
            entity.Property(snapshot => snapshot.TotalValue).HasPrecision(38, 18);
            entity.Property(snapshot => snapshot.CashValue).HasPrecision(38, 18);
            entity.Property(snapshot => snapshot.HoldingsValue).HasPrecision(38, 18);
            entity.HasIndex(snapshot => new { snapshot.UserId, snapshot.Book, snapshot.Kind, snapshot.Slot })
                .IsUnique();
        });
    }
}
