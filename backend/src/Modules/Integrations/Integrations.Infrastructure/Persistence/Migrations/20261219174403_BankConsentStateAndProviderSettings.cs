using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Integrations.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BankConsentStateAndProviderSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "consent_state_expires_at_utc",
                schema: "integrations",
                table: "bank_connections",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "consent_state_hash",
                schema: "integrations",
                table: "bank_connections",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bank_provider_settings",
                schema: "integrations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    application_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    protected_private_key = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_provider_settings", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bank_connections_consent_state_hash",
                schema: "integrations",
                table: "bank_connections",
                column: "consent_state_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bank_provider_settings_provider",
                schema: "integrations",
                table: "bank_provider_settings",
                column: "provider",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bank_provider_settings",
                schema: "integrations");

            migrationBuilder.DropIndex(
                name: "ix_bank_connections_consent_state_hash",
                schema: "integrations",
                table: "bank_connections");

            migrationBuilder.DropColumn(
                name: "consent_state_expires_at_utc",
                schema: "integrations",
                table: "bank_connections");

            migrationBuilder.DropColumn(
                name: "consent_state_hash",
                schema: "integrations",
                table: "bank_connections");
        }
    }
}
