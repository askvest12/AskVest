using AskVest.Modules.Notifications.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Notifications.Persistence;

public class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : DbContext(options)
{
    public const string Schema = "notifications";
    public const string HistoryTable = "__ef_migrations_history";

    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<SupportTicket> SupportTickets => Set<SupportTicket>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Notification>(entity =>
        {
            entity.ToTable("notifications");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Category).HasMaxLength(32).IsRequired();
            entity.Property(item => item.Book).HasMaxLength(16).IsRequired();
            entity.Property(item => item.Type).HasMaxLength(64).IsRequired();
            entity.Property(item => item.Title).HasMaxLength(256).IsRequired();
            entity.Property(item => item.Body).HasMaxLength(2048).IsRequired();
            entity.Property(item => item.ReferenceType).HasMaxLength(64);
            entity.Property(item => item.ReferenceId).HasMaxLength(128);
            entity.Property(item => item.DedupeKey).HasMaxLength(256).IsRequired();
            entity.Property(item => item.CreatedAt).IsRequired();
            entity.Property(item => item.Xmin).IsRowVersion();
            entity.HasIndex(item => new { item.UserId, item.DedupeKey }).IsUnique();
            entity.HasIndex(item => new { item.UserId, item.CreatedAt });
            entity.HasIndex(item => new { item.UserId, item.ReadAt });
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_notifications_category",
                "category IN ('security', 'funding', 'trading', 'gifts', 'system')"));
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_notifications_book", "book IN ('account', 'real', 'practice')"));
        });

        modelBuilder.Entity<NotificationPreference>(entity =>
        {
            entity.ToTable("notification_preferences");
            entity.HasKey(item => new { item.UserId, item.Category });
            entity.Property(item => item.Category).HasMaxLength(32).IsRequired();
            entity.Property(item => item.UpdatedAt).IsRequired();
            entity.Property(item => item.Xmin).IsRowVersion();
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_notification_preferences_category",
                "category IN ('security', 'funding', 'trading', 'gifts', 'system')"));
        });

        modelBuilder.Entity<SupportTicket>(entity =>
        {
            entity.ToTable("support_tickets");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Category).HasMaxLength(32).IsRequired();
            entity.Property(item => item.Message).HasMaxLength(4000).IsRequired();
            entity.Property(item => item.Status).HasMaxLength(32).IsRequired();
            entity.Property(item => item.CreatedAt).IsRequired();
            entity.Property(item => item.UpdatedAt).IsRequired();
            entity.Property(item => item.Xmin).IsRowVersion();
            entity.HasIndex(item => new { item.UserId, item.CreatedAt });
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_support_tickets_category",
                "category IN ('account', 'funding', 'trading', 'technical', 'other')"));
            entity.ToTable(table => table.HasCheckConstraint(
                "ck_support_tickets_status",
                "status IN ('open', 'in_progress', 'resolved', 'closed')"));
        });
    }
}
