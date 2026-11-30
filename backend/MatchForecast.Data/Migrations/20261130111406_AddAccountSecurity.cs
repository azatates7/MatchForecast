using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatchForecast.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountSecurity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "failed_login_count",
                schema: "matchforecast",
                table: "users",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "lockout_end_at",
                schema: "matchforecast",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "two_factor_enabled",
                schema: "matchforecast",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "two_factor_last_used_step",
                schema: "matchforecast",
                table: "users",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "two_factor_recovery_codes",
                schema: "matchforecast",
                table: "users",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "two_factor_secret",
                schema: "matchforecast",
                table: "users",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "failed_login_count",
                schema: "matchforecast",
                table: "users");

            migrationBuilder.DropColumn(
                name: "lockout_end_at",
                schema: "matchforecast",
                table: "users");

            migrationBuilder.DropColumn(
                name: "two_factor_enabled",
                schema: "matchforecast",
                table: "users");

            migrationBuilder.DropColumn(
                name: "two_factor_last_used_step",
                schema: "matchforecast",
                table: "users");

            migrationBuilder.DropColumn(
                name: "two_factor_recovery_codes",
                schema: "matchforecast",
                table: "users");

            migrationBuilder.DropColumn(
                name: "two_factor_secret",
                schema: "matchforecast",
                table: "users");
        }
    }
}
