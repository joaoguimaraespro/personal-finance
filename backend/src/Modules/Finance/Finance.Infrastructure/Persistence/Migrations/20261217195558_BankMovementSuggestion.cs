using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BankMovementSuggestion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "suggested_category_id",
                schema: "finance",
                table: "bank_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "suggested_counter_account_id",
                schema: "finance",
                table: "bank_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "suggested_type",
                schema: "finance",
                table: "bank_movements",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "suggestion_source",
                schema: "finance",
                table: "bank_movements",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "suggested_category_id",
                schema: "finance",
                table: "bank_movements");

            migrationBuilder.DropColumn(
                name: "suggested_counter_account_id",
                schema: "finance",
                table: "bank_movements");

            migrationBuilder.DropColumn(
                name: "suggested_type",
                schema: "finance",
                table: "bank_movements");

            migrationBuilder.DropColumn(
                name: "suggestion_source",
                schema: "finance",
                table: "bank_movements");
        }
    }
}
