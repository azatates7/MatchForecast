using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatchForecast.Data.Migrations
{
    /// <summary>
    /// Maç bilgilerini elle düzeltme kaldırıldı: tablosu ve yetkisi silinir. Geri alma tabloyu boş oluşturur, silinen kayıtlar ve rol atamaları geri gelmez.
    /// </summary>
    public partial class RemoveMatchOverrides : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "match_overrides",
                schema: "matchforecast");

            // Yetkinin kod tanımı kaldırıldı; rol atamaları da birlikte silinir (cascade).
            migrationBuilder.Sql("delete from matchforecast.permissions where key = 'matches.manage';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "match_overrides",
                schema: "matchforecast",
                columns: table => new
                {
                    fixture_id = table.Column<int>(type: "integer", nullable: false),
                    broadcast = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    kickoff = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    league = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    match_label = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_match_overrides", x => x.fixture_id);
                });
        }
    }
}
