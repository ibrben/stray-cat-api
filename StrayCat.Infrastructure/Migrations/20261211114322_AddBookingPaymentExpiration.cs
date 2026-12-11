using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StrayCat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingPaymentExpiration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CancellationReason",
                table: "bookings",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CancelledAt",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpirationNextAttemptAt",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LatePaymentConfirmationId",
                table: "bookings",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LatePaymentReceivedAt",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PaymentDueAt",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_bookings_PaymentDueAt_Id",
                table: "bookings",
                columns: new[] { "PaymentDueAt", "Id" },
                filter: "\"Status\" = 'Waiting for Payment' AND \"PaymentDueAt\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_bookings_PaymentDueAt_Id",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "CancellationReason",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "CancelledAt",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "ExpirationNextAttemptAt",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "LatePaymentConfirmationId",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "LatePaymentReceivedAt",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "PaymentDueAt",
                table: "bookings");
        }
    }
}
