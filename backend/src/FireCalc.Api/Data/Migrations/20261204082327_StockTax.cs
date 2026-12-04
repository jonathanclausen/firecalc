using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FireCalc.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class StockTax : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "QuoteType",
                table: "Instruments",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TaxType",
                table: "Accounts",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Normal");

            migrationBuilder.CreateTable(
                name: "InstrumentTaxChoices",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    InstrumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Category = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InstrumentTaxChoices", x => new { x.UserId, x.InstrumentId });
                    table.ForeignKey(
                        name: "FK_InstrumentTaxChoices_Instruments_InstrumentId",
                        column: x => x.InstrumentId,
                        principalTable: "Instruments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_InstrumentTaxChoices_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PositiveListEntries",
                columns: table => new
                {
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Isin = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PositiveListEntries", x => new { x.Year, x.Isin });
                });

            migrationBuilder.CreateTable(
                name: "PositiveListImports",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    FetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Source = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Entries = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PositiveListImports", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TaxSettings",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Married = table.Column<bool>(type: "boolean", nullable: false),
                    CarriedLoss = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    StockSavingsCarriedTax = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    CapitalIncomeRatePct = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaxSettings", x => new { x.UserId, x.Year });
                    table.ForeignKey(
                        name: "FK_TaxSettings_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InstrumentTaxChoices_InstrumentId",
                table: "InstrumentTaxChoices",
                column: "InstrumentId");

            // A good first guess for existing accounts, from their names. It can be changed on the tax page.
            migrationBuilder.Sql("""
                UPDATE "Accounts" SET "TaxType" = 'StockSavings'
                WHERE "Type" = 'Investment' AND ("Name" ILIKE '%aktiespare%' OR "Name" ~* '\mASK\M');
                UPDATE "Accounts" SET "TaxType" = 'Pension'
                WHERE "Type" = 'Investment' AND "TaxType" = 'Normal'
                  AND ("Name" ILIKE '%pension%' OR "Name" ILIKE '%aldersopsparing%' OR "Name" ILIKE '%ratepension%');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InstrumentTaxChoices");

            migrationBuilder.DropTable(
                name: "PositiveListEntries");

            migrationBuilder.DropTable(
                name: "PositiveListImports");

            migrationBuilder.DropTable(
                name: "TaxSettings");

            migrationBuilder.DropColumn(
                name: "QuoteType",
                table: "Instruments");

            migrationBuilder.DropColumn(
                name: "TaxType",
                table: "Accounts");
        }
    }
}
