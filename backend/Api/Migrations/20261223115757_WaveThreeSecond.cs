using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Game.Api.Migrations
{
    /// <inheritdoc />
    public partial class WaveThreeSecond : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "content_version",
                table: "game_server_runs",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "bug_reports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    character_id = table.Column<Guid>(type: "uuid", nullable: true),
                    run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    text = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    map_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    x = table.Column<float>(type: "real", nullable: false),
                    y = table.Column<float>(type: "real", nullable: false),
                    z = table.Column<float>(type: "real", nullable: false),
                    build = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    content_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    device = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    frames_per_second = table.Column<float>(type: "real", nullable: false),
                    log = table.Column<string>(type: "character varying(40000)", maxLength: 40000, nullable: true),
                    picture = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bug_reports", x => x.id);
                    table.ForeignKey(
                        name: "fk_bug_reports_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "character_missions",
                columns: table => new
                {
                    character_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mission_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    step = table.Column<int>(type: "integer", nullable: true),
                    open_again_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_character_missions", x => new { x.character_id, x.mission_id });
                    table.CheckConstraint("ck_character_missions_step", "step >= 0");
                    table.ForeignKey(
                        name: "fk_character_missions_characters_character_id",
                        column: x => x.character_id,
                        principalTable: "characters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_world_sessions_account_id_started_at",
                table: "world_sessions",
                columns: new[] { "account_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_moderation_log_target_account_id_id",
                table: "moderation_log",
                columns: new[] { "target_account_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_item_audit_run_id_id",
                table: "item_audit",
                columns: new[] { "run_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_bug_reports_account_id_at",
                table: "bug_reports",
                columns: new[] { "account_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_bug_reports_at_id",
                table: "bug_reports",
                columns: new[] { "at", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bug_reports");

            migrationBuilder.DropTable(
                name: "character_missions");

            migrationBuilder.DropIndex(
                name: "ix_world_sessions_account_id_started_at",
                table: "world_sessions");

            migrationBuilder.DropIndex(
                name: "ix_moderation_log_target_account_id_id",
                table: "moderation_log");

            migrationBuilder.DropIndex(
                name: "ix_item_audit_run_id_id",
                table: "item_audit");

            migrationBuilder.DropColumn(
                name: "content_version",
                table: "game_server_runs");
        }
    }
}
