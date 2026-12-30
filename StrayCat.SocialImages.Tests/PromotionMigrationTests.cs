using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using StrayCat.Infrastructure.Data;
using Xunit;

[Collection("Trip scheduling database")]
public class PromotionMigrationTests
{
    [Fact]
    public async Task Upgrade_preserves_historical_charges_and_populates_trip_methods_and_can_rollback_before_use()
    {
        var original = Environment.GetEnvironmentVariable("OG_TEST_CONNECTION") ?? throw new Exception("Use isolated PostgreSQL tests.");
        Assert.Contains("straycat_og_tests", original);
        var schema = "promotion_migration_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(original) { SearchPath = schema }.ConnectionString;
            await using var db = new StrayCatDbContext(new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(connection).Options);
            var migrator = db.GetService<IMigrator>();
            const string previous = "20261211184342_AddOAuthTransactions";
            await migrator.MigrateAsync(previous);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO organizers ("Id", "Name", "Email", "PasswordHash", "AvatarInitial", "IsVerified", "IsActive", "InviteTokenUsed", "AcceptCash")
                VALUES (1, 'Owner', 'owner@example.test', '', '', false, true, false, true);
                INSERT INTO trips ("Id", "Title", "Description", "Category", "Location", "Duration", "Price", "Currency", "MaxGuests", "Type", "ImageUrl", "IsActive", "IsPublished", "OrganizerId")
                VALUES (1, 'Legacy', '', 0, '', '', 1000, 'THB', 10, 0, '', true, true, 1);
                INSERT INTO bookings ("Id", "TripId", "ReferenceCode", "CustomerName", "CustomerPhoneNo", "CustomerEmail", "GuestCount", "Notes", "TotalPrice", "ServiceFee", "GrandTotal", "Status", "PaymentMethod")
                VALUES (1, 1, 'ABC1234', 'Guest', '', 'guest@example.test', 1, '', 1000, 0, 987.65, 'Confirmed', 'Beam');
                """);
            await migrator.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
            var old = await db.Bookings.AsNoTracking().SingleAsync();
            Assert.Equal(987.65m, old.GrandTotal);
            Assert.Equal(1000, old.TotalPrice);
            Assert.Equal(0, old.DiscountAmount);
            Assert.Null(old.PromotionId); Assert.Null(old.UnitPrice); Assert.Null(old.CheckoutPaymentMethodCode);
            Assert.Equal(5, await db.PaymentMethods.CountAsync());
            Assert.Equal(5, await db.TripPaymentMethods.CountAsync());
            await migrator.MigrateAsync(previous);
            Assert.Equal(987.65m, await db.Database.SqlQueryRaw<decimal>("SELECT \"GrandTotal\" AS \"Value\" FROM bookings").SingleAsync());
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", admin); await drop.ExecuteNonQueryAsync();
        }
    }
}
