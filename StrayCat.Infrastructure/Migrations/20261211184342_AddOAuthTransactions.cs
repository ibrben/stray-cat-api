using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StrayCat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOAuthTransactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "oauth_transactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ProviderStateHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ProviderCodeVerifier = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    NonceHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    FrontendState = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    HandoffChallenge = table.Column<string>(type: "character varying(43)", maxLength: 43, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ProviderCallbackConsumedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    HandoffCodeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    HandoffUserId = table.Column<int>(type: "integer", nullable: true),
                    HandoffExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    HandoffConsumedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_oauth_transactions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_oauth_transactions_ExpiresAt",
                table: "oauth_transactions",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_oauth_transactions_HandoffCodeHash",
                table: "oauth_transactions",
                column: "HandoffCodeHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_oauth_transactions_ProviderStateHash",
                table: "oauth_transactions",
                column: "ProviderStateHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "oauth_transactions");
        }
    }
}
