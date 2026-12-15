using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Game.Api.Migrations
{
    /// <inheritdoc />
    public partial class VersionedContent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "base_version_id",
                table: "content_versions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "content_hash",
                table: "content_versions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "schema_version",
                table: "content_versions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "item_definitions",
                columns: table => new
                {
                    content_version_id = table.Column<int>(type: "integer", nullable: false),
                    definition_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    data = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_item_definitions", x => new { x.content_version_id, x.definition_id });
                    table.ForeignKey(
                        name: "fk_item_definitions_content_versions_content_version_id",
                        column: x => x.content_version_id,
                        principalTable: "content_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_content_versions_base_version_id",
                table: "content_versions",
                column: "base_version_id");

            migrationBuilder.AddForeignKey(
                name: "fk_content_versions_content_versions_base_version_id",
                table: "content_versions",
                column: "base_version_id",
                principalTable: "content_versions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_content_versions_content_versions_base_version_id",
                table: "content_versions");

            migrationBuilder.DropTable(
                name: "item_definitions");

            migrationBuilder.DropIndex(
                name: "ix_content_versions_base_version_id",
                table: "content_versions");

            migrationBuilder.DropColumn(
                name: "base_version_id",
                table: "content_versions");

            migrationBuilder.DropColumn(
                name: "content_hash",
                table: "content_versions");

            migrationBuilder.DropColumn(
                name: "schema_version",
                table: "content_versions");
        }
    }
}
