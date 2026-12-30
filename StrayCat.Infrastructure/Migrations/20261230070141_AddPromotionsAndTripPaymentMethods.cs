using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace StrayCat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPromotionsAndTripPaymentMethods : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_bookings_trips_TripId",
                table: "bookings");

            migrationBuilder.AddColumn<string>(
                name: "CheckoutPaymentMethodCode",
                table: "bookings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CurrencyCode",
                table: "bookings",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DiscountAmount",
                table: "bookings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "PromotionDiscountType",
                table: "bookings",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PromotionDiscountValue",
                table: "bookings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PromotionId",
                table: "bookings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PromotionMaximumDiscountAmount",
                table: "bookings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PromotionMinimumSubtotal",
                table: "bookings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PromotionName",
                table: "bookings",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "UnitPrice",
                table: "bookings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "payment_methods",
                columns: table => new
                {
                    Code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IsOnline = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payment_methods", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "promotions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OrganizerId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    DiscountType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DiscountValue = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    CurrencyCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    MinimumSubtotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    MaximumDiscountAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    StartsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_promotions", x => x.Id);
                    table.CheckConstraint("CK_promotions_currency", "\"CurrencyCode\" = 'THB'");
                    table.CheckConstraint("CK_promotions_discount", "\"DiscountValue\" > 0 AND (\"DiscountType\" = 'FixedAmount' OR (\"DiscountType\" = 'Percentage' AND \"DiscountValue\" <= 100))");
                    table.CheckConstraint("CK_promotions_limits", "\"MinimumSubtotal\" >= 0 AND (\"MaximumDiscountAmount\" IS NULL OR (\"DiscountType\" = 'Percentage' AND \"MaximumDiscountAmount\" > 0))");
                    table.CheckConstraint("CK_promotions_window", "\"EndsAt\" IS NULL OR \"EndsAt\" > \"StartsAt\"");
                    table.ForeignKey(
                        name: "FK_promotions_organizers_OrganizerId",
                        column: x => x.OrganizerId,
                        principalTable: "organizers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "trip_payment_methods",
                columns: table => new
                {
                    TripId = table.Column<int>(type: "integer", nullable: false),
                    PaymentMethodCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trip_payment_methods", x => new { x.TripId, x.PaymentMethodCode });
                    table.ForeignKey(
                        name: "FK_trip_payment_methods_payment_methods_PaymentMethodCode",
                        column: x => x.PaymentMethodCode,
                        principalTable: "payment_methods",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_trip_payment_methods_trips_TripId",
                        column: x => x.TripId,
                        principalTable: "trips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "promotion_payment_methods",
                columns: table => new
                {
                    PromotionId = table.Column<int>(type: "integer", nullable: false),
                    PaymentMethodCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_promotion_payment_methods", x => new { x.PromotionId, x.PaymentMethodCode });
                    table.ForeignKey(
                        name: "FK_promotion_payment_methods_payment_methods_PaymentMethodCode",
                        column: x => x.PaymentMethodCode,
                        principalTable: "payment_methods",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_promotion_payment_methods_promotions_PromotionId",
                        column: x => x.PromotionId,
                        principalTable: "promotions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "trip_promotions",
                columns: table => new
                {
                    TripId = table.Column<int>(type: "integer", nullable: false),
                    PromotionId = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trip_promotions", x => new { x.TripId, x.PromotionId });
                    table.ForeignKey(
                        name: "FK_trip_promotions_promotions_PromotionId",
                        column: x => x.PromotionId,
                        principalTable: "promotions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_trip_promotions_trips_TripId",
                        column: x => x.TripId,
                        principalTable: "trips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "payment_methods",
                columns: new[] { "Code", "IsOnline", "Name" },
                values: new object[,]
                {
                    { "Card", true, "Card" },
                    { "Cash", false, "Cash" },
                    { "EWallets", true, "E-wallets" },
                    { "MobileBanking", true, "Bank payment (mobile banking)" },
                    { "QrPromptPay", true, "PromptPay QR" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_bookings_CheckoutPaymentMethodCode",
                table: "bookings",
                column: "CheckoutPaymentMethodCode");

            // Retain existing global online checkout behavior. The live global allowlist
            // still controls availability; these rows only establish the trip allowlist.
            migrationBuilder.Sql("""
                INSERT INTO trip_payment_methods ("TripId", "PaymentMethodCode")
                SELECT t."Id", m."Code" FROM trips t CROSS JOIN payment_methods m WHERE m."IsOnline";
                INSERT INTO trip_payment_methods ("TripId", "PaymentMethodCode")
                SELECT t."Id", 'Cash' FROM trips t JOIN organizers o ON o."Id" = t."OrganizerId" WHERE o."AcceptCash";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_bookings_PromotionId",
                table: "bookings",
                column: "PromotionId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_bookings_promotion",
                table: "bookings",
                sql: "(\"PromotionId\" IS NULL AND \"DiscountAmount\" = 0 AND \"PromotionName\" IS NULL AND \"PromotionDiscountType\" IS NULL AND \"PromotionDiscountValue\" IS NULL AND \"PromotionMinimumSubtotal\" IS NULL AND \"PromotionMaximumDiscountAmount\" IS NULL) OR (\"PromotionId\" IS NOT NULL AND \"PromotionName\" IS NOT NULL AND \"PromotionDiscountType\" IS NOT NULL AND \"PromotionDiscountValue\" IS NOT NULL AND \"PromotionMinimumSubtotal\" IS NOT NULL AND \"UnitPrice\" IS NOT NULL AND \"CurrencyCode\" IS NOT NULL AND \"CurrencyCode\" = 'THB' AND \"CheckoutPaymentMethodCode\" IS NOT NULL AND \"DiscountAmount\" > 0 AND \"DiscountAmount\" <= \"TotalPrice\" AND \"GrandTotal\" > 0 AND \"TotalPrice\" = \"UnitPrice\" * \"GuestCount\" AND \"GrandTotal\" = \"TotalPrice\" - \"DiscountAmount\" + \"ServiceFee\")");

            migrationBuilder.CreateIndex(
                name: "IX_promotion_payment_methods_PaymentMethodCode",
                table: "promotion_payment_methods",
                column: "PaymentMethodCode");

            migrationBuilder.CreateIndex(
                name: "IX_promotions_OrganizerId_IsActive",
                table: "promotions",
                columns: new[] { "OrganizerId", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_trip_payment_methods_PaymentMethodCode",
                table: "trip_payment_methods",
                column: "PaymentMethodCode");

            migrationBuilder.CreateIndex(
                name: "IX_trip_promotions_PromotionId",
                table: "trip_promotions",
                column: "PromotionId");

            migrationBuilder.AddForeignKey(
                name: "FK_bookings_payment_methods_CheckoutPaymentMethodCode",
                table: "bookings",
                column: "CheckoutPaymentMethodCode",
                principalTable: "payment_methods",
                principalColumn: "Code",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_bookings_promotions_PromotionId",
                table: "bookings",
                column: "PromotionId",
                principalTable: "promotions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_bookings_trips_TripId",
                table: "bookings",
                column: "TripId",
                principalTable: "trips",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM bookings WHERE "PromotionId" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot remove promotion schema while promotion bookings exist; retain their price and discount audit.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_bookings_payment_methods_CheckoutPaymentMethodCode",
                table: "bookings");

            migrationBuilder.DropForeignKey(
                name: "FK_bookings_promotions_PromotionId",
                table: "bookings");

            migrationBuilder.DropForeignKey(
                name: "FK_bookings_trips_TripId",
                table: "bookings");

            migrationBuilder.DropTable(
                name: "promotion_payment_methods");

            migrationBuilder.DropTable(
                name: "trip_payment_methods");

            migrationBuilder.DropTable(
                name: "trip_promotions");

            migrationBuilder.DropTable(
                name: "payment_methods");

            migrationBuilder.DropTable(
                name: "promotions");

            migrationBuilder.DropIndex(
                name: "IX_bookings_CheckoutPaymentMethodCode",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "IX_bookings_PromotionId",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_bookings_promotion",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "CheckoutPaymentMethodCode",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "CurrencyCode",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "DiscountAmount",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "PromotionDiscountType",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "PromotionDiscountValue",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "PromotionId",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "PromotionMaximumDiscountAmount",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "PromotionMinimumSubtotal",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "PromotionName",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "UnitPrice",
                table: "bookings");

            migrationBuilder.AddForeignKey(
                name: "FK_bookings_trips_TripId",
                table: "bookings",
                column: "TripId",
                principalTable: "trips",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
