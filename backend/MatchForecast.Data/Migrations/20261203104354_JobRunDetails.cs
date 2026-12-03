using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MatchForecast.Data.Migrations
{
    /// <inheritdoc />
    public partial class JobRunDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "job_runs",
                schema: "matchforecast");

            migrationBuilder.CreateTable(
                name: "job_run_details",
                schema: "matchforecast",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    job = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    force = table.Column<bool>(type: "boolean", nullable: false),
                    triggered_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    total = table.Column<int>(type: "integer", nullable: false),
                    generated = table.Column<int>(type: "integer", nullable: false),
                    already_cached = table.Column<int>(type: "integer", nullable: false),
                    failed = table.Column<List<string>>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    fixture_ids = table.Column<List<int>>(type: "integer[]", nullable: false, defaultValueSql: "'{}'::integer[]")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_job_run_details", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_job_run_details_job_started_at",
                schema: "matchforecast",
                table: "job_run_details",
                columns: new[] { "job", "started_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "job_run_details",
                schema: "matchforecast");

            migrationBuilder.CreateTable(
                name: "job_runs",
                schema: "matchforecast",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    already_cached = table.Column<int>(type: "integer", nullable: false),
                    failed = table.Column<List<string>>(type: "text[]", nullable: false),
                    finished_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    fixture_ids = table.Column<List<int>>(type: "integer[]", nullable: false, defaultValueSql: "'{}'::integer[]"),
                    force = table.Column<bool>(type: "boolean", nullable: false),
                    generated = table.Column<int>(type: "integer", nullable: false),
                    job = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    total = table.Column<int>(type: "integer", nullable: false),
                    triggered_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_job_runs", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_job_runs_job_started_at",
                schema: "matchforecast",
                table: "job_runs",
                columns: new[] { "job", "started_at" });
        }
    }
}
