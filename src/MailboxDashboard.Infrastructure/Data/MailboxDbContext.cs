using System.Text.Json;
using MailboxDashboard.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MailboxDashboard.Infrastructure.Data;

public sealed class MailboxDbContext(DbContextOptions<MailboxDbContext> options) : DbContext(options)
{
    public DbSet<MailboxRecord> Mailboxes => Set<MailboxRecord>();
    public DbSet<MailboxSample> MailboxSamples => Set<MailboxSample>();
    public DbSet<MailboxPermission> MailboxPermissions => Set<MailboxPermission>();
    public DbSet<RetentionPolicyCatalogEntry> RetentionPolicies => Set<RetentionPolicyCatalogEntry>();
    public DbSet<RetentionPolicyChange> RetentionPolicyChanges => Set<RetentionPolicyChange>();
    public DbSet<LicenseAssignmentChange> LicenseAssignmentChanges => Set<LicenseAssignmentChange>();
    public DbSet<CollectionRun> CollectionRuns => Set<CollectionRun>();
    public DbSet<CollectionStep> CollectionSteps => Set<CollectionStep>();
    public DbSet<AlertStateRecord> AlertStates => Set<AlertStateRecord>();
    public DbSet<ScopeEntity> Scopes => Set<ScopeEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<MailboxRecord>(e =>
        {
            e.ToTable("mailboxes");
            e.HasKey(x => x.ExchangeGuid);
            e.Property(x => x.PrimarySmtpAddress).HasMaxLength(320).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(320).IsRequired();
            e.Property(x => x.Alias).HasMaxLength(160);
            e.Property(x => x.RecipientTypeDetails).HasMaxLength(120);
            e.Property(x => x.DataSource).HasMaxLength(64).IsRequired();
            e.Property(x => x.RetentionPolicy).HasMaxLength(256);
            e.Property(x => x.LicenseType).HasMaxLength(128);
            e.HasIndex(x => x.PrimarySmtpAddress);
            e.HasIndex(x => x.UsagePercent);

            e.HasMany(x => x.Samples)
                .WithOne(s => s.Mailbox)
                .HasForeignKey(s => s.ExchangeGuid)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasMany(x => x.Permissions)
                .WithOne(p => p.Mailbox)
                .HasForeignKey(p => p.ExchangeGuid)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasMany(x => x.RetentionPolicyHistory)
                .WithOne(r => r.Mailbox)
                .HasForeignKey(r => r.ExchangeGuid)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasMany(x => x.LicenseAssignmentHistory)
                .WithOne(l => l.Mailbox)
                .HasForeignKey(l => l.ExchangeGuid)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MailboxSample>(e =>
        {
            e.ToTable("mailbox_samples");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ExchangeGuid, x.TimestampUtc }).IsUnique();
            e.HasIndex(x => x.TimestampUtc);
        });

        modelBuilder.Entity<MailboxPermission>(e =>
        {
            e.ToTable("mailbox_permissions");
            e.HasKey(x => x.Id);
            e.Property(x => x.DelegateUser).HasMaxLength(320).IsRequired();
            e.Property(x => x.PermissionKind).HasConversion<string>().HasMaxLength(32);
            e.HasIndex(x => x.ExchangeGuid);
            e.HasIndex(x => x.DelegateUser);
        });

        modelBuilder.Entity<RetentionPolicyCatalogEntry>(e =>
        {
            e.ToTable("retention_policies");
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).HasMaxLength(256);
        });

        modelBuilder.Entity<RetentionPolicyChange>(e =>
        {
            e.ToTable("retention_policy_changes");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ExchangeGuid, x.TimestampUtc });
        });

        modelBuilder.Entity<LicenseAssignmentChange>(e =>
        {
            e.ToTable("license_assignment_changes");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ExchangeGuid, x.TimestampUtc });
        });

        modelBuilder.Entity<CollectionRun>(e =>
        {
            e.ToTable("collection_runs");
            e.HasKey(x => x.RunId);
            e.Property(x => x.Collector).HasConversion<string>().HasMaxLength(48);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.NotificationDeliveryStatus).HasConversion<string>().HasMaxLength(32);
            e.HasIndex(x => x.StartedUtc);

            e.HasMany(x => x.Steps)
                .WithOne(s => s.Run)
                .HasForeignKey(s => s.RunId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CollectionStep>(e =>
        {
            e.ToTable("collection_steps");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(160).IsRequired();
            e.Property(x => x.Status).HasMaxLength(24).IsRequired();
        });

        modelBuilder.Entity<AlertStateRecord>(e =>
        {
            e.ToTable("alert_states");
            e.HasKey(x => x.ExchangeGuid);
            e.Property(x => x.LastSeverity).HasConversion<string>().HasMaxLength(32);
        });

        modelBuilder.Entity<ScopeEntity>(e =>
        {
            e.ToTable("scopes");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(160).IsRequired();
            e.Property(x => x.Description).HasMaxLength(512);
            e.Property(x => x.RulesJson).IsRequired();
        });

        // SQLite does not support ORDER BY on DateTimeOffset natively; store as UTC ticks on SQLite.
        if (Database.IsSqlite())
        {
            var dtoConverter = new ValueConverter<DateTimeOffset, long>(
                v => v.UtcTicks,
                v => new DateTimeOffset(v, TimeSpan.Zero));

            var nullableDtoConverter = new ValueConverter<DateTimeOffset?, long?>(
                v => v.HasValue ? v.Value.UtcTicks : null,
                v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null);

            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(DateTimeOffset))
                        property.SetValueConverter(dtoConverter);
                    else if (property.ClrType == typeof(DateTimeOffset?))
                        property.SetValueConverter(nullableDtoConverter);
                }
            }
        }
    }
}

public sealed class ScopeEntity
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
    public string RulesJson { get; set; } = "{}";

    public ScopeDefinition ToDefinition() => new()
    {
        Id = Id,
        Name = Name,
        Description = Description,
        IsBuiltIn = IsBuiltIn,
        Rules = JsonSerializer.Deserialize<ScopeRules>(RulesJson) ?? new ScopeRules()
    };

    public static ScopeEntity FromDefinition(ScopeDefinition definition) => new()
    {
        Id = definition.Id,
        Name = definition.Name,
        Description = definition.Description,
        IsBuiltIn = definition.IsBuiltIn,
        RulesJson = JsonSerializer.Serialize(definition.Rules)
    };
}
