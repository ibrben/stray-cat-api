using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StrayCat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSelectableTripDates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ScheduleMode",
                table: "trips",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "SelectedEndDate",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SelectedStartDate",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TripDateId",
                table: "bookings",
                type: "integer",
                nullable: true);

            // Historical bookings did not select a date. Only infer it when exactly one
            // date exists; leave ambiguous multi-date history unassigned for manual review.
            migrationBuilder.Sql("""
                UPDATE bookings AS b
                SET "TripDateId" = d."Id", "SelectedStartDate" = d."StartDate", "SelectedEndDate" = d."EndDate"
                FROM trip_dates AS d
                WHERE d."TripId" = b."TripId"
                  AND (SELECT COUNT(*) FROM trip_dates AS all_dates WHERE all_dates."TripId" = b."TripId") = 1;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_bookings_TripDateId",
                table: "bookings",
                column: "TripDateId");

            migrationBuilder.AddForeignKey(
                name: "FK_bookings_trip_dates_TripDateId",
                table: "bookings",
                column: "TripDateId",
                principalTable: "trip_dates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_bookings_trip_dates_TripDateId",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "IX_bookings_TripDateId",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "ScheduleMode",
                table: "trips");

            migrationBuilder.DropColumn(
                name: "SelectedEndDate",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "SelectedStartDate",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "TripDateId",
                table: "bookings");
        }
    }
}
