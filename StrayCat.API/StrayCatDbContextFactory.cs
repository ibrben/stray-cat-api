using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using StrayCat.Infrastructure.Data;

namespace StrayCat.API;

// EF tools must not start API workers or execute application seeding to inspect the model.
public sealed class StrayCatDbContextFactory : IDesignTimeDbContextFactory<StrayCatDbContext>
{
    public StrayCatDbContext CreateDbContext(string[] args)
    {
        var directory = Directory.GetCurrentDirectory();
        if (Directory.Exists(Path.Combine(directory, "StrayCat.API"))) directory = Path.Combine(directory, "StrayCat.API");
        var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";
        var configuration = new ConfigurationBuilder().SetBasePath(directory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{environment}.json", optional: true)
            .AddEnvironmentVariables().AddCommandLine(args).Build();
        var connection = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Configure ConnectionStrings__DefaultConnection for EF database commands.");
        return new(new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(connection).Options);
    }
}
