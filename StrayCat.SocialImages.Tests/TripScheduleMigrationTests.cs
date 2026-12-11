using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using StrayCat.Infrastructure.Data;
using StrayCat.Infrastructure.Migrations;
using Xunit;

[Collection("Trip scheduling database")]
public class TripScheduleMigrationTests
{
    [Fact]
    public async Task Migration_defaults_existing_events_to_fixed_and_only_backfills_unambiguous_dates()
    {
        var connection = Environment.GetEnvironmentVariable("OG_TEST_CONNECTION") ?? throw new Exception("Use isolated test runner");
        Assert.Contains("straycat_og_tests", connection);
        var schema = "migration_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(connection); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var scoped = new NpgsqlConnectionStringBuilder(connection) { SearchPath = schema }.ConnectionString;
            await using var db = new StrayCatDbContext(new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(scoped).Options);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE trips ("Id" integer PRIMARY KEY);
                CREATE TABLE trip_dates ("Id" integer PRIMARY KEY, "TripId" integer NOT NULL, "StartDate" timestamptz, "EndDate" timestamptz);
                CREATE TABLE bookings ("Id" integer PRIMARY KEY, "TripId" integer NOT NULL);
                INSERT INTO trips VALUES (1),(2),(3);
                INSERT INTO bookings VALUES (1,1),(2,2),(3,3);
                INSERT INTO trip_dates VALUES (10,1,'2030-01-01Z','2030-01-02Z'),(20,2,'2030-01-01Z','2030-01-02Z'),(21,2,'2030-02-01Z','2030-02-02Z');
                """);
            var migration = new AddSelectableTripDates();
            var generator = db.GetService<IMigrationsSqlGenerator>();
            foreach (var command in generator.Generate(migration.UpOperations, db.Model))
                await db.Database.ExecuteSqlRawAsync(command.CommandText);
            Assert.Equal(3, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM trips WHERE \"ScheduleMode\" = 0").SingleAsync());
            Assert.Equal(10, await db.Database.SqlQueryRaw<int>("SELECT \"TripDateId\" AS \"Value\" FROM bookings WHERE \"Id\" = 1").SingleAsync());
            Assert.Equal(2, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM bookings WHERE \"TripDateId\" IS NULL").SingleAsync());
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM bookings WHERE \"SelectedStartDate\" IS NOT NULL AND \"SelectedEndDate\" IS NOT NULL").SingleAsync());
            foreach (var command in generator.Generate(migration.DownOperations, db.Model))
                await db.Database.ExecuteSqlRawAsync(command.CommandText);
            Assert.Equal(3, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM bookings").SingleAsync());
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", admin); await drop.ExecuteNonQueryAsync();
        }
    }
}
