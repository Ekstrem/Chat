using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;

#nullable disable

namespace Messages.Storage.Migrations;

/// <summary>Backfill исторических inbox.Product=NULL проектом Chat.</summary>
[Migration("20261201150000_BackfillInboxProduct")]
[DbContext(typeof(ReadDbContext))]
public sealed class BackfillInboxProduct : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql(@"
            UPDATE ""ReadModel"".""inbox""
            SET ""Product"" = 'Chat'
            WHERE ""Product"" IS NULL;");

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Обратное присваивание NULL было бы потерей данных: происхождение уже заполненных
        // значений невозможно отличить от значений, заполненных этой миграцией.
    }
}
