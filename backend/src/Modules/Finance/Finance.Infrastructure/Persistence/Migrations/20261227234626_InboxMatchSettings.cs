using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InboxMatchSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "amount_tolerance_percent",
                schema: "finance",
                table: "inbox_settings",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 10m);

            migrationBuilder.AddColumn<int>(
                name: "match_window_days",
                schema: "finance",
                table: "inbox_settings",
                type: "integer",
                nullable: false,
                defaultValue: 5);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "amount_tolerance_percent",
                schema: "finance",
                table: "inbox_settings");

            migrationBuilder.DropColumn(
                name: "match_window_days",
                schema: "finance",
                table: "inbox_settings");
        }
    }
}
