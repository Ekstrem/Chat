using DigiTFactory.Libraries.CommandRepository.Postgres;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccessControl.Storage.Migrations;

/// <summary>
/// Глобальная идемпотентность команд: один CorrelationToken соответствует одному событию.
/// </summary>
[DbContext(typeof(EventStoreDbContext))]
[Migration("20261201120000_DomainEventsCorrelationTokenUnique")]
public partial class DomainEventsCorrelationTokenUnique : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP INDEX IF EXISTS \"Commands\".\"IX_DomainEvents_CorrelationToken\";");
        migrationBuilder.Sql("CREATE UNIQUE INDEX \"IX_DomainEvents_CorrelationToken\" ON \"Commands\".\"DomainEvents\" (\"CorrelationToken\");");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP INDEX IF EXISTS \"Commands\".\"IX_DomainEvents_CorrelationToken\";");
        migrationBuilder.Sql("CREATE INDEX \"IX_DomainEvents_CorrelationToken\" ON \"Commands\".\"DomainEvents\" (\"CorrelationToken\");");
    }
}
