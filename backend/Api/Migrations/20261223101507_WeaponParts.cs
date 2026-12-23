using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Game.Api.Migrations
{
    /// <inheritdoc />
    public partial class WeaponParts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "attachments",
                table: "item_instances",
                type: "character varying(324)",
                maxLength: 324,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "attachments_after",
                table: "item_audit",
                type: "character varying(324)",
                maxLength: 324,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "attachments_before",
                table: "item_audit",
                type: "character varying(324)",
                maxLength: 324,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "attachments",
                table: "item_instances");

            migrationBuilder.DropColumn(
                name: "attachments_after",
                table: "item_audit");

            migrationBuilder.DropColumn(
                name: "attachments_before",
                table: "item_audit");
        }
    }
}
