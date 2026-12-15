using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FireCalc.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class InstrumentOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Instruments_Isin",
                table: "Instruments");

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerUserId",
                table: "Instruments",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Instruments_Isin",
                table: "Instruments",
                column: "Isin",
                unique: true,
                filter: "\"OwnerUserId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Instruments_OwnerUserId_Isin",
                table: "Instruments",
                columns: new[] { "OwnerUserId", "Isin" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Instruments_Users_OwnerUserId",
                table: "Instruments",
                column: "OwnerUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Instruments_Users_OwnerUserId",
                table: "Instruments");

            migrationBuilder.DropIndex(
                name: "IX_Instruments_Isin",
                table: "Instruments");

            migrationBuilder.DropIndex(
                name: "IX_Instruments_OwnerUserId_Isin",
                table: "Instruments");

            migrationBuilder.DropColumn(
                name: "OwnerUserId",
                table: "Instruments");

            migrationBuilder.CreateIndex(
                name: "IX_Instruments_Isin",
                table: "Instruments",
                column: "Isin",
                unique: true);
        }
    }
}
