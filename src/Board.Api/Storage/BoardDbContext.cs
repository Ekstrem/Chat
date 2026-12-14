using Microsoft.EntityFrameworkCore;

namespace Board.Api.Storage;

/// <summary>Собственный PostgreSQL Read Store Board; ни одной таблицы Chat.</summary>
public sealed class BoardDbContext : DbContext
{
    public BoardDbContext(DbContextOptions<BoardDbContext> options) : base(options) { }

    public DbSet<BoardSync> Sync => Set<BoardSync>();
    public DbSet<BoardGeneration> Generations => Set<BoardGeneration>();
    public DbSet<BoardCard> Cards => Set<BoardCard>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("board");
        modelBuilder.Entity<BoardSync>(entity =>
        {
            entity.ToTable("board_sync");
            entity.HasKey(row => row.Product);
            entity.Property(row => row.Product).HasMaxLength(64);
            entity.Property(row => row.LastAttemptResult).HasMaxLength(1000);
        });
        modelBuilder.Entity<BoardGeneration>(entity =>
        {
            entity.ToTable("board_generation");
            entity.HasKey(row => new { row.Product, row.Generation });
            entity.Property(row => row.Product).HasMaxLength(64);
            entity.Property(row => row.CommitSha).HasMaxLength(64);
            entity.Property(row => row.RulesVersion).HasMaxLength(64);
        });
        modelBuilder.Entity<BoardCard>(entity =>
        {
            entity.ToTable("board_card");
            entity.HasKey(row => new { row.Product, row.Generation, row.CardId });
            entity.Property(row => row.Product).HasMaxLength(64);
            entity.Property(row => row.CardId).HasMaxLength(128);
            entity.Property(row => row.Status).HasMaxLength(64);
            entity.Property(row => row.SourcePath).HasMaxLength(1024);
            entity.Property(row => row.NextRole).HasMaxLength(64);
            entity.HasIndex(row => new { row.Product, row.Generation, row.Status, row.CardId });
            entity.HasIndex(row => new { row.Product, row.Generation, row.NextRole, row.CardId });
        });
    }
}
