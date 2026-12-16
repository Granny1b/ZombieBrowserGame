using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Game.Api.Migrations
{
    /// <inheritdoc />
    public partial class Persistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "game_servers",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_game_servers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "item_audit",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    definition_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    related_id = table.Column<Guid>(type: "uuid", nullable: true),
                    from_owner = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    from_id = table.Column<Guid>(type: "uuid", nullable: true),
                    to_owner = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    to_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quantity_before = table.Column<int>(type: "integer", nullable: false),
                    quantity_after = table.Column<int>(type: "integer", nullable: false),
                    durability_before = table.Column<int>(type: "integer", nullable: false),
                    durability_after = table.Column<int>(type: "integer", nullable: false),
                    loaded_ammo_before = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    loaded_ammo_after = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    loaded_rounds_before = table.Column<int>(type: "integer", nullable: false),
                    loaded_rounds_after = table.Column<int>(type: "integer", nullable: false),
                    first = table.Column<bool>(type: "boolean", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    journal_seq = table.Column<long>(type: "bigint", nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_item_audit", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "game_server_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    server_id = table.Column<string>(type: "character varying(32)", nullable: false),
                    map_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    build = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_journal_seq = table.Column<long>(type: "bigint", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    end_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_game_server_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_game_server_runs_game_servers_server_id",
                        column: x => x.server_id,
                        principalTable: "game_servers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "journal_refusals",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    first_seq = table.Column<long>(type: "bigint", nullable: false),
                    error = table.Column<string>(type: "text", nullable: false),
                    payload = table.Column<string>(type: "json", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_journal_refusals", x => x.id);
                    table.ForeignKey(
                        name: "fk_journal_refusals_game_server_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "game_server_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "accounts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    password_hash = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    banned_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    selected_character_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_accounts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "characters",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deaths = table.Column<int>(type: "integer", nullable: false),
                    kit_due = table.Column<bool>(type: "boolean", nullable: false),
                    state_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    map_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    pos_x = table.Column<float>(type: "real", nullable: false),
                    pos_y = table.Column<float>(type: "real", nullable: false),
                    pos_z = table.Column<float>(type: "real", nullable: false),
                    yaw = table.Column<float>(type: "real", nullable: false),
                    health_centi_hp = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_characters", x => x.id);
                    table.UniqueConstraint("ak_characters_id_account_id", x => new { x.id, x.account_id });
                    table.ForeignKey(
                        name: "fk_characters_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "login_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    refresh_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_login_sessions", x => x.id);
                    table.ForeignKey(
                        name: "fk_login_sessions_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "item_instances",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    definition_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    character_id = table.Column<Guid>(type: "uuid", nullable: true),
                    stash_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    world_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    container = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    slot = table.Column<int>(type: "integer", nullable: true),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    durability = table.Column<int>(type: "integer", nullable: false),
                    loaded_ammo_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    loaded_rounds = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_item_instances", x => x.id);
                    table.CheckConstraint("ck_item_instances_amounts", "quantity >= 1 AND durability >= 0 AND loaded_rounds >= 0 AND (slot IS NULL OR slot >= 0) AND (loaded_rounds > 0) = (loaded_ammo_id IS NOT NULL)");
                    table.CheckConstraint("ck_item_instances_container", "container IS NULL OR container = 'backpack' OR (container = 'equipment' AND slot <= 6)");
                    table.CheckConstraint("ck_item_instances_one_owner", "num_nonnulls(character_id, stash_account_id, world_run_id) = 1");
                    table.CheckConstraint("ck_item_instances_place", "(character_id IS NOT NULL) = (container IS NOT NULL) AND (world_run_id IS NULL) = (slot IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_item_instances_accounts_stash_account_id",
                        column: x => x.stash_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_item_instances_characters_character_id",
                        column: x => x.character_id,
                        principalTable: "characters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_item_instances_game_server_runs_world_run_id",
                        column: x => x.world_run_id,
                        principalTable: "game_server_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "join_tickets",
                columns: table => new
                {
                    hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    character_id = table.Column<Guid>(type: "uuid", nullable: false),
                    server_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    session_id = table.Column<Guid>(type: "uuid", nullable: true),
                    resumed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_join_tickets", x => x.hash);
                    table.ForeignKey(
                        name: "fk_join_tickets_characters_character_id_account_id",
                        columns: x => new { x.character_id, x.account_id },
                        principalTable: "characters",
                        principalColumns: new[] { "id", "account_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "world_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    character_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    end_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_world_sessions", x => x.id);
                    table.ForeignKey(
                        name: "fk_world_sessions_characters_character_id_account_id",
                        columns: x => new { x.character_id, x.account_id },
                        principalTable: "characters",
                        principalColumns: new[] { "id", "account_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_world_sessions_game_server_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "game_server_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_accounts_name_key",
                table: "accounts",
                column: "name_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_accounts_selected_character_id",
                table: "accounts",
                column: "selected_character_id");

            migrationBuilder.CreateIndex(
                name: "ix_characters_account_id",
                table: "characters",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_characters_name_key",
                table: "characters",
                column: "name_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_game_server_runs_current",
                table: "game_server_runs",
                column: "server_id",
                unique: true,
                filter: "ended_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_item_audit_first",
                table: "item_audit",
                column: "item_id",
                unique: true,
                filter: "first");

            migrationBuilder.CreateIndex(
                name: "ix_item_audit_item_id_id",
                table: "item_audit",
                columns: new[] { "item_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_item_instances_character_id",
                table: "item_instances",
                column: "character_id");

            migrationBuilder.CreateIndex(
                name: "ix_item_instances_stash_account_id",
                table: "item_instances",
                column: "stash_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_item_instances_world_run_id",
                table: "item_instances",
                column: "world_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_join_tickets_account_id",
                table: "join_tickets",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_join_tickets_character_id_account_id",
                table: "join_tickets",
                columns: new[] { "character_id", "account_id" });

            migrationBuilder.CreateIndex(
                name: "ix_journal_refusals_run_id_first_seq",
                table: "journal_refusals",
                columns: new[] { "run_id", "first_seq" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_login_sessions_account_id",
                table: "login_sessions",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_world_sessions_character_id_account_id",
                table: "world_sessions",
                columns: new[] { "character_id", "account_id" });

            migrationBuilder.CreateIndex(
                name: "ix_world_sessions_open_account",
                table: "world_sessions",
                column: "account_id",
                unique: true,
                filter: "ended_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_world_sessions_run_id",
                table: "world_sessions",
                column: "run_id");

            migrationBuilder.AddForeignKey(
                name: "fk_accounts_characters_selected_character_id",
                table: "accounts",
                column: "selected_character_id",
                principalTable: "characters",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            // Written by hand (EF Core has no model for it, so the snapshot does not know these two): one item per place.
            // Deferred, because a swap of two items is two updates and only the end of the transaction has to be right.
            // Rows with a null in the key never collide, so each constraint only counts the items of its own kind of owner.
            migrationBuilder.Sql("""
                ALTER TABLE item_instances
                    ADD CONSTRAINT uq_item_instances_character_slot UNIQUE (character_id, container, slot) DEFERRABLE INITIALLY DEFERRED,
                    ADD CONSTRAINT uq_item_instances_stash_slot UNIQUE (stash_account_id, slot) DEFERRABLE INITIALLY DEFERRED;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_accounts_characters_selected_character_id",
                table: "accounts");

            migrationBuilder.DropTable(
                name: "item_audit");

            migrationBuilder.DropTable(
                name: "item_instances");

            migrationBuilder.DropTable(
                name: "join_tickets");

            migrationBuilder.DropTable(
                name: "journal_refusals");

            migrationBuilder.DropTable(
                name: "login_sessions");

            migrationBuilder.DropTable(
                name: "world_sessions");

            migrationBuilder.DropTable(
                name: "game_server_runs");

            migrationBuilder.DropTable(
                name: "game_servers");

            migrationBuilder.DropTable(
                name: "characters");

            migrationBuilder.DropTable(
                name: "accounts");
        }
    }
}
