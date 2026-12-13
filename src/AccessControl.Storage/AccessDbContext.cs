using AccessControl.InternalContracts;
using Microsoft.EntityFrameworkCore;

namespace AccessControl.Storage;

/// <summary>Read Store микросервиса AccessControl: agent_access + delegation_audit.</summary>
public sealed class AccessDbContext : DbContext
{
    public AccessDbContext(DbContextOptions<AccessDbContext> options) : base(options) { }

    public DbSet<AgentAccessReadModel> AgentAccess => Set<AgentAccessReadModel>();
    public DbSet<DelegationAuditReadModel> DelegationAudit => Set<DelegationAuditReadModel>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("ReadModel");

        modelBuilder.Entity<AgentAccessReadModel>(entity =>
        {
            entity.ToTable("agent_access");
            entity.HasKey(model => model.Id);
            entity.Property(model => model.Product).HasMaxLength(64).IsRequired();
            entity.Property(model => model.Role).HasMaxLength(64).IsRequired();
            entity.HasIndex(model => new { model.Product, model.Role }).IsUnique();
            entity.Property(model => model.WriteTargets).HasColumnType("jsonb");
            entity.Property(model => model.ReadTargets).HasColumnType("jsonb");
            entity.Property(model => model.Delegations).HasColumnType("jsonb");
            entity.Property(model => model.Managers).HasColumnType("jsonb");
        });

        modelBuilder.Entity<DelegationAuditReadModel>(entity =>
        {
            entity.ToTable("delegation_audit");
            entity.HasKey(model => model.Id);
            entity.Property(model => model.Delegation).HasColumnType("jsonb");
            entity.HasIndex(model => model.At);
        });
    }
}
