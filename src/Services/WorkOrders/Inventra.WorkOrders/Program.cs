using System.Text.Json;
using System.Text.Json.Serialization;
using Inventra.BuildingBlocks.Auth;
using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Data;
using Inventra.BuildingBlocks.Hosting;
using Inventra.BuildingBlocks.Messaging;
using Inventra.Contracts.WorkOrders;
using Inventra.WorkOrders.Api;
using Inventra.WorkOrders.Data;
using Inventra.WorkOrders.Pm;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddInventraAuthentication();
builder.AddTenantDatabase<WorkOrdersDbContext>("workordersdb");
builder.AddInventraMessaging("workorders", "workordersdb", typeof(Program).Assembly, publishesNamespaceOf: typeof(WorkOrderCompleted), subscribesTo: ["assets", "search"]);
builder.AddClientAccess("workorders");
builder.Services.AddHttpClient<IPeopleDirectory, AccessPeopleDirectory>(c =>
    c.BaseAddress = new Uri(builder.Configuration["Services:Access:Url"] ?? "https+http://access"));
builder.Services.AddHttpClient<IAssetLookup, AssetsServiceLookup>(c =>
    c.BaseAddress = new Uri(builder.Configuration["Services:Assets:Url"] ?? "https+http://assets"));
builder.Services.AddScoped<PmGenerator>();
builder.Services.AddScoped<OverdueScanner>();
builder.Services.AddHostedService<PmGeneratorService>();
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)));

var app = builder.Build();

await app.MigrateIfConfiguredAsync<WorkOrdersDbContext>();
await app.EnsureRowSecurityAppliesAsync<WorkOrdersDbContext>();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();

app.MapOpenApi().AllowAnonymous();
app.MapDefaultEndpoints();
app.MapDeadLetterEndpoints();
app.MapGroup("/").RequireClientAccess().MapWorkOrderEndpoints().MapScheduleEndpoints().MapReportEndpoints();

app.Run();

public partial class Program;
