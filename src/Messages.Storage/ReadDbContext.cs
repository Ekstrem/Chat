using System.Text.Json;
using Messages.InternalContracts;
using Microsoft.EntityFrameworkCore;

namespace Messages.Storage;

/// <summary>Read Store микросервиса Messages: messages, inbox, last_read, integration_events.</summary>
public sealed class ReadDbContext : DbContext
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public ReadDbContext(DbContextOptions<ReadDbContext> options) : base(options) { }

    public DbSet<MessageReadModel> Messages => Set<MessageReadModel>();
    public DbSet<InboxRowReadModel> Inbox => Set<InboxRowReadModel>();
    public DbSet<LastReadReadModel> LastRead => Set<LastReadReadModel>();
    public DbSet<IntegrationEventEntry> IntegrationEvents => Set<IntegrationEventEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var isNpgsql = Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
        if (isNpgsql) modelBuilder.HasDefaultSchema("ReadModel");

        modelBuilder.Entity<MessageReadModel>(entity =>
        {
            entity.ToTable("messages");
            entity.HasKey(model => model.Id);
            entity.Property(model => model.Product).HasMaxLength(64).IsRequired();
            entity.Property(model => model.Role).HasMaxLength(64).IsRequired();
            entity.Property(model => model.Text).IsRequired();
            entity.Property(model => model.CreatedAt).HasMaxLength(40);
            entity.Property(model => model.UpdatedAt).HasMaxLength(40);
            entity.HasIndex(model => model.Timestamp);

            if (isNpgsql)
            {
                entity.Property(model => model.To).HasColumnType("jsonb");
                entity.Property(model => model.Attachments).HasColumnType("jsonb");
                entity.Property(model => model.ExtendedFields).HasColumnType("jsonb");
                entity.Property(model => model.ReadReceipts).HasColumnType("jsonb");
            }
            else
            {
                entity.Property(model => model.To)
                    .HasConversion(
                        value => JsonSerializer.Serialize(value, JsonOptions),
                        value => JsonSerializer.Deserialize<List<AddresseeView>>(value, JsonOptions) ?? new List<AddresseeView>());
                entity.Property(model => model.Attachments)
                    .HasConversion(
                        value => JsonSerializer.Serialize(value, JsonOptions),
                        value => JsonSerializer.Deserialize<List<Guid>>(value, JsonOptions) ?? new List<Guid>());
                entity.Property(model => model.ExtendedFields)
                    .HasConversion(
                        value => JsonSerializer.Serialize(value, JsonOptions),
                        value => JsonSerializer.Deserialize<Dictionary<string, string>>(value, JsonOptions)
                                 ?? new Dictionary<string, string>());
                entity.Property(model => model.ReadReceipts)
                    .HasConversion(
                        value => JsonSerializer.Serialize(value, JsonOptions),
                        value => JsonSerializer.Deserialize<List<ReadReceiptView>>(value, JsonOptions)
                                 ?? new List<ReadReceiptView>());
            }
        });

        modelBuilder.Entity<InboxRowReadModel>(entity =>
        {
            entity.ToTable("inbox");
            entity.HasKey(model => model.Id);
            entity.Property(model => model.Role).HasMaxLength(64).IsRequired();
            entity.Property(model => model.Product).HasMaxLength(64);
            entity.Property(model => model.SourceProduct).HasMaxLength(64);
            entity.Property(model => model.Version).IsRequired();
            entity.Property(model => model.From).HasMaxLength(64).IsRequired();
            entity.Property(model => model.Text).IsRequired();
            entity.HasIndex(model => new { model.Role, model.Timestamp });
            entity.HasIndex(model => model.Product);
        });

        modelBuilder.Entity<LastReadReadModel>(entity =>
        {
            entity.ToTable("last_read");
            entity.HasKey(model => model.Id);
            entity.Property(model => model.Product).HasMaxLength(64).IsRequired();
            entity.Property(model => model.Role).HasMaxLength(64).IsRequired();
            entity.HasIndex(model => model.Role);
            entity.HasIndex(model => new { model.Product, model.Role }).IsUnique();
        });

        modelBuilder.Entity<IntegrationEventEntry>(entity =>
        {
            entity.ToTable("integration_events");
            entity.HasKey(model => model.Id);
            entity.Property(model => model.Sequence).UseIdentityByDefaultColumn();
            entity.HasIndex(model => model.Sequence).IsUnique();
            if (isNpgsql)
            {
                entity.Property(model => model.Payload).HasColumnType("jsonb");
            }
            else
            {
                entity.Property(model => model.Payload)
                    .HasConversion(
                        value => JsonSerializer.Serialize(value, JsonOptions),
                        value => JsonSerializer.Deserialize<AddressedIntegrationEvent>(value, JsonOptions)
                                 ?? new AddressedIntegrationEvent());
            }
        });
    }
}
