using AskVest.Modules.Gifts.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Gifts.Persistence;

public class GiftsDbContext(DbContextOptions<GiftsDbContext> options) : DbContext(options)
{
    public const string Schema = "gifts";
    public const string HistoryTable = "__ef_migrations_history";

    public DbSet<Gift> Gifts => Set<Gift>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Gift>(entity =>
        {
            entity.ToTable("gifts");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.RecipientEmail).HasMaxLength(320).IsRequired();
            entity.Property(item => item.Kind).HasMaxLength(16).IsRequired();
            entity.Property(item => item.AssetCode).HasMaxLength(64).IsRequired();
            entity.Property(item => item.InstrumentId).HasMaxLength(64);
            entity.Property(item => item.Amount).IsRequired();
            entity.Property(item => item.Message).HasMaxLength(500);
            entity.Property(item => item.Status).HasMaxLength(16).IsRequired();
            entity.Property(item => item.ClaimCodeHash).HasMaxLength(64).IsRequired();
            entity.Property(item => item.IdempotencyKey).HasMaxLength(128).IsRequired();
            entity.Property(item => item.CreatedAt).IsRequired();
            entity.Property(item => item.Xmin).IsRowVersion();
            entity.HasIndex(item => new { item.SenderUserId, item.IdempotencyKey }).IsUnique();
            entity.HasIndex(item => item.ClaimCodeHash);
            entity.HasIndex(item => new { item.SenderUserId, item.CreatedAt });
            entity.HasIndex(item => new { item.RecipientUserId, item.CreatedAt });
            entity.HasIndex(item => new { item.Status, item.ExpiresAt });
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_gifts_kind", "kind IN ('cash', 'token')"));
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_gifts_status",
                "status IN ('pending', 'claimed', 'expired', 'cancelled')"));
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_gifts_amount", "amount > 0"));
        });
    }
}
