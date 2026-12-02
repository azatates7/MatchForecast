using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MatchForecast.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddForecastRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "forecast_requests",
                schema: "matchforecast",
                columns: table => new
                {
                    unique_number = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    unique_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    initiated_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    fixture_id = table.Column<int>(type: "integer", nullable: false),
                    match_start_date = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    match_result_score = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_forecast_requests", x => x.unique_number);
                });

            migrationBuilder.CreateIndex(
                name: "IX_forecast_requests_fixture_id",
                schema: "matchforecast",
                table: "forecast_requests",
                column: "fixture_id");

            migrationBuilder.CreateIndex(
                name: "IX_forecast_requests_requested_at",
                schema: "matchforecast",
                table: "forecast_requests",
                column: "requested_at");

            migrationBuilder.CreateIndex(
                name: "IX_forecast_requests_unique_id",
                schema: "matchforecast",
                table: "forecast_requests",
                column: "unique_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "forecast_requests",
                schema: "matchforecast");
        }
    }
}
