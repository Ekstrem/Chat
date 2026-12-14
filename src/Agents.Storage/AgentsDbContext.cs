using Agents.InternalContracts;
using Microsoft.EntityFrameworkCore;

namespace Agents.Storage;

/// <summary>Read Store микросервиса Agents: MV agents + command-side reservation.</summary>
public sealed class AgentsDbContext : DbContext
{
    public AgentsDbContext(DbContextOptions<AgentsDbContext> options) : base(options) { }

    public DbSet<AgentReadModel> Agents => Set<AgentReadModel>();
    public DbSet<AgentSessionReservationRow> AgentSessionReservations => Set<AgentSessionReservationRow>();
    public DbSet<RegistryEventEntry> RegistryEvents => Set<RegistryEventEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("ReadModel");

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

        modelBuilder.Entity<RegistryEventEntry>(entity =>
        {
            entity.ToTable("registry_events");
            entity.HasKey(model => model.Id);
            entity.Property(model => model.Sequence).UseIdentityByDefaultColumn();
            entity.HasIndex(model => model.Sequence).IsUnique();
            entity.Property(model => model.Payload).HasColumnType("jsonb");
        });
    }
}
