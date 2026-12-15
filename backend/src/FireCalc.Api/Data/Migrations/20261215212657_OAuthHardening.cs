using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FireCalc.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class OAuthHardening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PreviousRefreshTokenHash",
                table: "OAuthGrants",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OAuthGrants_PreviousRefreshTokenHash",
                table: "OAuthGrants",
                column: "PreviousRefreshTokenHash");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OAuthGrants_PreviousRefreshTokenHash",
                table: "OAuthGrants");

            migrationBuilder.DropColumn(
                name: "PreviousRefreshTokenHash",
                table: "OAuthGrants");
        }
    }
}
