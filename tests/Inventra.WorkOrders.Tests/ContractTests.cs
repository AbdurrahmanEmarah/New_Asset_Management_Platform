using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inventra.WorkOrders.Tests;

public sealed class ContractTests(WorkOrdersApi api)
{
    [Fact]
    public async Task The_contract_matches_and_the_model_has_no_pending_changes()
    {
        await api.AssertContractAsync("workorders");
        await using var scope = api.Services.CreateAsyncScope();
        Assert.False(scope.ServiceProvider.GetRequiredService<Data.WorkOrdersDbContext>().Database.HasPendingModelChanges());
    }
}

public sealed class RowSecurityTests(WorkOrdersApi api)
{
    [Fact]
    public Task Every_client_table_has_a_forced_tenant_policy() =>
        api.AssertRowSecurityAsync(Data.WorkOrdersDbContext.TenantTables, Data.WorkOrdersDbContext.SharedTables);
}
