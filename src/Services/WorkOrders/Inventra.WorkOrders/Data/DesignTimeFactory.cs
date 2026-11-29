using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Inventra.WorkOrders.Data;

/// <summary>Lets "dotnet ef migrations add" run without starting the service.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<WorkOrdersDbContext>
{
    public WorkOrdersDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<WorkOrdersDbContext>()
            .UseNpgsql("Host=localhost;Database=workorders_design")
            .UseSnakeCaseNamingConvention()
            .Options);
}
