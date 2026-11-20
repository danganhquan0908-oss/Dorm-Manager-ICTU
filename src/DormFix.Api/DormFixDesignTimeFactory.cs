using DormFix.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

/// <summary>Provides SQL Server provider settings for EF Core migration tooling without booting the API.</summary>
public sealed class DormFixDesignTimeFactory : IDesignTimeDbContextFactory<DormFixDbContext>
{
    public DormFixDbContext CreateDbContext(string[] args)
    {
        var directory = Directory.GetCurrentDirectory();
        while (!File.Exists(Path.Combine(directory, "src", "DormFix.Api", "appsettings.json"))
               && Directory.GetParent(directory) is { } parent)
            directory = parent.FullName;

        var apiSettingsPath = Path.Combine(directory, "src", "DormFix.Api");
        var configuration = new ConfigurationBuilder()
            .SetBasePath(apiSettingsPath)
            .AddJsonFile("appsettings.json", optional: false)
            .AddJsonFile("appsettings.Development.json", optional: true)
            .AddEnvironmentVariables()
            .Build();
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? "Server=localhost;Database=DormFix;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true";
        var options = new DbContextOptionsBuilder<DormFixDbContext>()
            .UseSqlServer(connectionString)
            .Options;
        return new DormFixDbContext(options);
    }
}
