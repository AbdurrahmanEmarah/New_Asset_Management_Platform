using System.Text.Json;
using System.Text.Json.Serialization;
using Inventra.BuildingBlocks.Auth;
using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Data;
using Inventra.BuildingBlocks.Hosting;
using Inventra.BuildingBlocks.Http;
using Inventra.BuildingBlocks.Messaging;
using Inventra.Contracts.Inventory;
using Inventra.Inventory.Api;
using Inventra.Inventory.Data;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddInventraAuthentication();
builder.AddTenantDatabase<InventoryDbContext>("inventorydb");
builder.AddInventraMessaging("inventory", "inventorydb", typeof(Program).Assembly, publishesNamespaceOf: typeof(StockLow), subscribesTo: ["access", "workorders", "search"]);
builder.AddClientAccess("inventory");
builder.Services.AddHttpClient<IWorkOrderLookup, WorkOrdersServiceLookup>(c =>
    c.BaseAddress = new Uri(builder.Configuration["Services:WorkOrders:Url"] ?? "https+http://workorders"));
builder.Services.AddScoped<Ledger>();
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)));

var app = builder.Build();

await app.MigrateIfConfiguredAsync<InventoryDbContext>();
await app.EnsureRowSecurityAppliesAsync<InventoryDbContext>();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();

app.MapOpenApi().AllowAnonymous();
app.MapDefaultEndpoints();
app.MapDeadLetterEndpoints();
var api = app.MapGroup("/").RequireClientAccess();
// A stock change refused deep inside the ledger (e.g. on hand would go below zero) answers 409 with its sentence.
api.AddEndpointFilter(async (context, next) =>
{
    try
    {
        return await next(context);
    }
    catch (StockRefusedException ex)
    {
        return Problems.Conflict(ex.Message);
    }
});
api.MapCatalogueEndpoints().MapStockEndpoints().MapWorkOrderPartsEndpoints().MapPurchaseEndpoints().MapReportEndpoints();

app.Run();

public partial class Program;
