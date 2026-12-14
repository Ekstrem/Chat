using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Board.Api.Storage.Migrations;

[DbContext(typeof(BoardDbContext))]
[Migration("20261214000000_InitialBoardReadStore")]
public sealed class InitialBoardReadStore : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema("board");
        migrationBuilder.CreateTable("board_sync", schema: "board", columns: table => new
        {
            Product = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
            ActiveGeneration = table.Column<long>(type: "bigint", nullable: true),
            MaxPublishedEpoch = table.Column<long>(type: "bigint", nullable: true),
            LastCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
            LastSuccessfulCheckAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
            LastAttemptResult = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false)
        }, constraints: table => table.PrimaryKey("PK_board_sync", row => row.Product));
        migrationBuilder.CreateTable("board_generation", schema: "board", columns: table => new
        {
            Product = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
            Generation = table.Column<long>(type: "bigint", nullable: false),
            CommitSha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
            RulesVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
            RulesEpoch = table.Column<long>(type: "bigint", nullable: false),
            PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_board_generation", row => new { row.Product, row.Generation }));
        migrationBuilder.CreateTable("board_card", schema: "board", columns: table => new
        {
            Product = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
            Generation = table.Column<long>(type: "bigint", nullable: false),
            CardId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
            Title = table.Column<string>(type: "text", nullable: false),
            Status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
            SourcePath = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
            NextAction = table.Column<string>(type: "text", nullable: true),
            NextRole = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
            BlockReason = table.Column<string>(type: "text", nullable: true),
            UnblockCondition = table.Column<string>(type: "text", nullable: true),
            Diagnostic = table.Column<string>(type: "text", nullable: true)
        }, constraints: table => table.PrimaryKey("PK_board_card", row => new { row.Product, row.Generation, row.CardId }));
        migrationBuilder.CreateIndex("IX_board_card_status", "board_card", new[] { "Product", "Generation", "Status", "CardId" }, schema: "board");
        migrationBuilder.CreateIndex("IX_board_card_next_role", "board_card", new[] { "Product", "Generation", "NextRole", "CardId" }, schema: "board");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("board_card", "board");
        migrationBuilder.DropTable("board_generation", "board");
        migrationBuilder.DropTable("board_sync", "board");
    }
}
