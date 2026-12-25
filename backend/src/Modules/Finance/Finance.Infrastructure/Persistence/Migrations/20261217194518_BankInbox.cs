using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BankInbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bank_movements",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    identity = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    booked_on = table.Column<DateOnly>(type: "date", nullable: false),
                    value_on = table.Column<DateOnly>(type: "date", nullable: true),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    direction = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    counterparty = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    merchant_key = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    transaction_id = table.Column<Guid>(type: "uuid", nullable: true),
                    linked_automatically = table.Column<bool>(type: "boolean", nullable: false),
                    decided_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_movements", x => x.id);
                    table.ForeignKey(
                        name: "fk_bank_movements_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "finance",
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "category_rules",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    merchant_key = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    nature = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    counter_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    hits = table.Column<int>(type: "integer", nullable: false),
                    last_used_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_category_rules", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "inbox_settings",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    ai_suggestions_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inbox_settings", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bank_movements_account_id_identity",
                schema: "finance",
                table: "bank_movements",
                columns: new[] { "account_id", "identity" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bank_movements_state",
                schema: "finance",
                table: "bank_movements",
                column: "state");

            migrationBuilder.CreateIndex(
                name: "ix_bank_movements_transaction_id",
                schema: "finance",
                table: "bank_movements",
                column: "transaction_id");

            migrationBuilder.CreateIndex(
                name: "ix_category_rules_merchant_key",
                schema: "finance",
                table: "category_rules",
                column: "merchant_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bank_movements",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "category_rules",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "inbox_settings",
                schema: "finance");
        }
    }
}
