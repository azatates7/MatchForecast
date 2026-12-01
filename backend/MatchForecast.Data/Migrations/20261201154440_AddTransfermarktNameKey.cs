using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatchForecast.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTransfermarktNameKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_transfermarkt_links_kind_api_football_id",
                schema: "matchforecast",
                table: "transfermarkt_links");

            migrationBuilder.AddColumn<string>(
                name: "name_key",
                schema: "matchforecast",
                table: "transfermarkt_links",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_transfermarkt_links_kind_api_football_id",
                schema: "matchforecast",
                table: "transfermarkt_links",
                columns: new[] { "kind", "api_football_id" });

            migrationBuilder.CreateIndex(
                name: "IX_transfermarkt_links_kind_name_key",
                schema: "matchforecast",
                table: "transfermarkt_links",
                columns: new[] { "kind", "name_key" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_transfermarkt_links_kind_api_football_id",
                schema: "matchforecast",
                table: "transfermarkt_links");

            migrationBuilder.DropIndex(
                name: "IX_transfermarkt_links_kind_name_key",
                schema: "matchforecast",
                table: "transfermarkt_links");

            migrationBuilder.DropColumn(
                name: "name_key",
                schema: "matchforecast",
                table: "transfermarkt_links");

            migrationBuilder.CreateIndex(
                name: "IX_transfermarkt_links_kind_api_football_id",
                schema: "matchforecast",
                table: "transfermarkt_links",
                columns: new[] { "kind", "api_football_id" },
                unique: true);
        }
    }
}
