using System.Text.Json;
using System.Text.Json.Serialization;
using Inventra.BuildingBlocks.Auth;
using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Data;
using Inventra.BuildingBlocks.Hosting;
using Inventra.BuildingBlocks.Messaging;
using Inventra.Contracts.Search;
using Inventra.Search.Api;
using Inventra.Search.Data;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddInventraAuthentication();
builder.AddTenantDatabase<SearchDbContext>("searchdb");
builder.AddInventraMessaging("search", "searchdb", typeof(Program).Assembly, publishesNamespaceOf: typeof(SearchIndexRequested),
    subscribesTo: ["access", "assets", "workorders", "inventory"]);
builder.AddClientAccess("search");
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)));

var app = builder.Build();

await app.MigrateIfConfiguredAsync<SearchDbContext>();
await app.EnsureRowSecurityAppliesAsync<SearchDbContext>();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();

app.MapOpenApi().AllowAnonymous();
app.MapDefaultEndpoints();
app.MapDeadLetterEndpoints();
app.MapGroup("/").RequireClientAccess().MapSearchEndpoints();

app.Run();

public partial class Program;
