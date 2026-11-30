using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inventra.Inventory.Tests;

public sealed class ContractTests(InventoryApi api)
{
    [Fact]
    public async Task The_contract_matches_and_the_model_has_no_pending_changes()
    {
        await api.AssertContractAsync("inventory");
        await using var scope = api.Services.CreateAsyncScope();
        Assert.False(scope.ServiceProvider.GetRequiredService<Data.InventoryDbContext>().Database.HasPendingModelChanges());
    }

    [Fact]
    public Task Every_table_has_a_forced_tenant_policy() => api.AssertRowSecurityAsync(Data.InventoryDbContext.TenantTables);
}
