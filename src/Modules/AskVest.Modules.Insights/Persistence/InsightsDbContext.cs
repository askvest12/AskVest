using AskVest.Modules.Insights.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Insights.Persistence;

public class InsightsDbContext(DbContextOptions<InsightsDbContext> options) : DbContext(options)
{
    public const string Schema = "insights";
    public const string HistoryTable = "__ef_migrations_history";

    public DbSet<Insight> Insights => Set<Insight>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Insight>(entity =>
        {
            entity.ToTable("insights");
            entity.HasKey(insight => insight.Id);
            entity.Property(insight => insight.Kind).HasMaxLength(32).IsRequired();
            entity.Property(insight => insight.Label).HasMaxLength(16).IsRequired();
            entity.Property(insight => insight.Headline).HasMaxLength(512).IsRequired();
            entity.Property(insight => insight.HeadlineKey).HasMaxLength(512).IsRequired();
            entity.Property(insight => insight.Summary).HasMaxLength(4096).IsRequired();
            entity.Property(insight => insight.ImageLink).HasMaxLength(1024);
            entity.Property(insight => insight.SourceName).HasMaxLength(128).IsRequired();
            entity.Property(insight => insight.SourceLink).HasMaxLength(1024);
            entity.Property(insight => insight.SourceRef).HasMaxLength(256).IsRequired();
            entity.Property(insight => insight.Status).HasMaxLength(16).IsRequired();
            entity.Property(insight => insight.PercentMove).HasPrecision(18, 4);
            entity.Property(insight => insight.InstrumentIds).HasColumnType("text[]");
            entity.Property(insight => insight.PublishedAt).IsRequired();
            entity.Property(insight => insight.CreatedAt).IsRequired();
            entity.Property(insight => insight.UpdatedAt).IsRequired();
            entity.Property(insight => insight.Xmin).IsRowVersion();
            entity.HasIndex(insight => insight.SourceRef).IsUnique();
            entity.HasIndex(insight => new { insight.Status, insight.PublishedAt });
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_insights_label", "label IN ('fact', 'interpretation')"));
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_insights_kind",
                "kind IN ('earnings', 'price_move', 'dividend', 'other')"));
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_insights_status", "status IN ('published', 'unpublished')"));
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_insights_fact_source",
                "label <> 'fact' OR source_link IS NOT NULL"));
        });
    }
}
