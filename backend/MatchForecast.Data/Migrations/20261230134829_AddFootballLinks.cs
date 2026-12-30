using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatchForecast.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFootballLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "football_links",
                schema: "matchforecast",
                columns: table => new
                {
                    kind = table.Column<int>(type: "integer", nullable: false),
                    bzzoiro_id = table.Column<int>(type: "integer", nullable: false),
                    api_football_id = table.Column<int>(type: "integer", nullable: true),
                    canonical_id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    away_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    country = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    kickoff = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_football_links", x => new { x.kind, x.bzzoiro_id });
                });

            migrationBuilder.CreateIndex(
                name: "IX_football_links_kind_api_football_id",
                schema: "matchforecast",
                table: "football_links",
                columns: new[] { "kind", "api_football_id" });

            migrationBuilder.CreateIndex(
                name: "IX_football_links_kind_canonical_id",
                schema: "matchforecast",
                table: "football_links",
                columns: new[] { "kind", "canonical_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "football_links",
                schema: "matchforecast");
        }
    }
}
