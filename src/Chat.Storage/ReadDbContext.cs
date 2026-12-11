using System.Text.Json;
using Chat.InternalContracts;
using Chat.InternalContracts.Agents;
using Chat.InternalContracts.Access;
using Chat.Storage.Agents;
using Microsoft.EntityFrameworkCore;

namespace Chat.Storage;

/// <summary>
/// DbContext Read Store: проекции <c>messages</c>, <c>inbox</c>, <c>last_read</c>.
/// Схемой управляют EF-миграции этой сборки.
/// </summary>
public sealed class ReadDbContext : DbContext
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public ReadDbContext(DbContextOptions<ReadDbContext> options) : base(options) { }

    /// <summary>MV messages.</summary>
    public DbSet<MessageReadModel> Messages => Set<MessageReadModel>();

    /// <summary>MV inbox.</summary>
    public DbSet<InboxRowReadModel> Inbox => Set<InboxRowReadModel>();

    /// <summary>MV last_read.</summary>
    public DbSet<LastReadReadModel> LastRead => Set<LastReadReadModel>();

    /// <summary>Durable integration event log.</summary>
    public DbSet<IntegrationEventEntry> IntegrationEvents => Set<IntegrationEventEntry>();

    /// <summary>MV agents.</summary>
    public DbSet<AgentReadModel> Agents => Set<AgentReadModel>();

    /// <summary>Command-side reservation активных SessionId.</summary>
    public DbSet<AgentSessionReservationRow> AgentSessionReservations => Set<AgentSessionReservationRow>();

    public DbSet<AgentAccessReadModel> AgentAccess => Set<AgentAccessReadModel>();
    public DbSet<DelegationAuditReadModel> DelegationAudit => Set<DelegationAuditReadModel>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var isNpgsql = Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

        // Схема задаётся только для реляционного провайдера: InMemory (тесты) её не поддерживает.
        if (isNpgsql)
        {
            modelBuilder.HasDefaultSchema("ReadModel");
        }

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
                // NpgsqlDataSource.EnableDynamicJson маппит CLR-типы напрямую в jsonb.
                // Value converter здесь скрывал бы CLR-тип и ломал трансляцию Contains → @>.
                entity.Property(model => model.To).HasColumnType("jsonb");
                entity.Property(model => model.Attachments).HasColumnType("jsonb");
                entity.Property(model => model.ExtendedFields).HasColumnType("jsonb");
                entity.Property(model => model.ReadReceipts).HasColumnType("jsonb");
            }
            else
            {
                // EF InMemory не поддерживает jsonb и сложные CLR-типы без value converter.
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
        modelBuilder.Entity<AgentReadModel>(entity =>
        {
            entity.ToTable("agents");
            entity.HasKey(model => model.Id);
            entity.Property(model => model.Product).HasMaxLength(64).IsRequired();
            entity.Property(model => model.Role).HasMaxLength(64).IsRequired();
            entity.Property(model => model.State).HasMaxLength(16).IsRequired();
            entity.HasIndex(model => new { model.Product, model.Role }).IsUnique();
            entity.HasIndex(model => model.SessionId)
                .IsUnique()
                .HasFilter("\"SessionId\" IS NOT NULL AND \"State\" = 'Bound'");
        });

        modelBuilder.Entity<AgentSessionReservationRow>(entity =>
        {
            entity.ToTable("agent_session_reservations");
            entity.HasKey(model => new { model.Product, model.Role });
            entity.Property(model => model.Product).HasMaxLength(64).IsRequired();
            entity.Property(model => model.Role).HasMaxLength(64).IsRequired();
            entity.HasIndex(model => model.SessionId).IsUnique();
        });

        modelBuilder.Entity<AgentAccessReadModel>(entity =>
        {
            entity.ToTable("agent_access");
            entity.HasKey(model => model.Id);
            entity.Property(model => model.Product).HasMaxLength(64).IsRequired();
            entity.Property(model => model.Role).HasMaxLength(64).IsRequired();
            entity.HasIndex(model => new { model.Product, model.Role }).IsUnique();
            if (isNpgsql)
            {
                entity.Property(model => model.WriteTargets).HasColumnType("jsonb");
                entity.Property(model => model.ReadTargets).HasColumnType("jsonb");
                entity.Property(model => model.Delegations).HasColumnType("jsonb");
                entity.Property(model => model.Managers).HasColumnType("jsonb");
            }
            else
            {
                entity.Property(model => model.WriteTargets).HasConversion(
                    value => JsonSerializer.Serialize(value, JsonOptions),
                    value => JsonSerializer.Deserialize<List<AccessTargetReadModel>>(value, JsonOptions) ?? new());
                entity.Property(model => model.ReadTargets).HasConversion(
                    value => JsonSerializer.Serialize(value, JsonOptions),
                    value => JsonSerializer.Deserialize<List<AccessTargetReadModel>>(value, JsonOptions) ?? new());
                entity.Property(model => model.Delegations).HasConversion(
                    value => JsonSerializer.Serialize(value, JsonOptions),
                    value => JsonSerializer.Deserialize<List<DelegationReadModel>>(value, JsonOptions) ?? new());
                entity.Property(model => model.Managers).HasConversion(
                    value => JsonSerializer.Serialize(value, JsonOptions),
                    value => JsonSerializer.Deserialize<List<string>>(value, JsonOptions) ?? new());
            }
        });

        modelBuilder.Entity<DelegationAuditReadModel>(entity =>
        {
            entity.ToTable("delegation_audit");
            entity.HasKey(model => model.Id);
            entity.HasIndex(model => model.At);
            if (isNpgsql)
            {
                entity.Property(model => model.Delegation).HasColumnType("jsonb");
            }
            else
            {
                entity.Property(model => model.Delegation).HasConversion(
                    value => JsonSerializer.Serialize(value, JsonOptions),
                    value => JsonSerializer.Deserialize<DelegationAuditEntry>(value, JsonOptions) ?? new());
            }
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
