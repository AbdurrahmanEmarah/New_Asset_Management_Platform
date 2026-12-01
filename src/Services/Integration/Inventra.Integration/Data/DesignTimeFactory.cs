using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Inventra.Integration.Data;

/// <summary>Lets "dotnet ef migrations add" run without starting the service.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<IntegrationDbContext>
{
    public IntegrationDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<IntegrationDbContext>()
            .UseNpgsql("Host=localhost;Database=integration_design")
            .UseSnakeCaseNamingConvention()
            .Options);
}
