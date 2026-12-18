using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Game.Api.Migrations
{
    /// <inheritdoc />
    public partial class SurvivalNeeds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "bleeding",
                table: "characters",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "food",
                table: "characters",
                type: "integer",
                nullable: false,
                defaultValue: 1000);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "needs_at",
                table: "characters",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "water",
                table: "characters",
                type: "integer",
                nullable: false,
                defaultValue: 1000);

            migrationBuilder.AddCheckConstraint(
                name: "ck_characters_needs",
                table: "characters",
                sql: "food BETWEEN 0 AND 1000 AND water BETWEEN 0 AND 1000");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_characters_needs",
                table: "characters");

            migrationBuilder.DropColumn(
                name: "bleeding",
                table: "characters");

            migrationBuilder.DropColumn(
                name: "food",
                table: "characters");

            migrationBuilder.DropColumn(
                name: "needs_at",
                table: "characters");

            migrationBuilder.DropColumn(
                name: "water",
                table: "characters");
        }
    }
}
