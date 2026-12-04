using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace MatchForecast.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPopularTeam : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "popular_teams",
                schema: "matchforecast",
                columns: table => new
                {
                    team_id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_popular_teams", x => x.team_id);
                });

            migrationBuilder.InsertData(
                schema: "matchforecast",
                table: "popular_teams",
                columns: new[] { "team_id", "created_at", "created_by", "name" },
                values: new object[,]
                {
                    { 33, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Manchester United" },
                    { 40, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Liverpool" },
                    { 42, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Arsenal" },
                    { 49, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Chelsea" },
                    { 50, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Manchester City" },
                    { 85, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Paris Saint Germain" },
                    { 157, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Bayern München" },
                    { 165, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Borussia Dortmund" },
                    { 489, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "AC Milan" },
                    { 492, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Napoli" },
                    { 496, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Juventus" },
                    { 505, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Inter" },
                    { 529, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Barcelona" },
                    { 530, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Atletico Madrid" },
                    { 541, new DateTime(2026, 12, 4, 9, 0, 0, 0, DateTimeKind.Utc), null, "Real Madrid" }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "popular_teams",
                schema: "matchforecast");
        }
    }
}
