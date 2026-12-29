using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatchForecast.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddLiveMatchNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "full_time_notifications_off",
                schema: "matchforecast",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "goal_notifications_off",
                schema: "matchforecast",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "half_time_notifications_on",
                schema: "matchforecast",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "red_card_notifications_off",
                schema: "matchforecast",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "full_time_notified_at",
                schema: "matchforecast",
                table: "match_favorites",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "half_time_notified_at",
                schema: "matchforecast",
                table: "match_favorites",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "live_away_goals",
                schema: "matchforecast",
                table: "match_favorites",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "live_home_goals",
                schema: "matchforecast",
                table: "match_favorites",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "live_red_cards",
                schema: "matchforecast",
                table: "match_favorites",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "full_time_notifications_off",
                schema: "matchforecast",
                table: "users");

            migrationBuilder.DropColumn(
                name: "goal_notifications_off",
                schema: "matchforecast",
                table: "users");

            migrationBuilder.DropColumn(
                name: "half_time_notifications_on",
                schema: "matchforecast",
                table: "users");

            migrationBuilder.DropColumn(
                name: "red_card_notifications_off",
                schema: "matchforecast",
                table: "users");

            migrationBuilder.DropColumn(
                name: "full_time_notified_at",
                schema: "matchforecast",
                table: "match_favorites");

            migrationBuilder.DropColumn(
                name: "half_time_notified_at",
                schema: "matchforecast",
                table: "match_favorites");

            migrationBuilder.DropColumn(
                name: "live_away_goals",
                schema: "matchforecast",
                table: "match_favorites");

            migrationBuilder.DropColumn(
                name: "live_home_goals",
                schema: "matchforecast",
                table: "match_favorites");

            migrationBuilder.DropColumn(
                name: "live_red_cards",
                schema: "matchforecast",
                table: "match_favorites");
        }
    }
}
