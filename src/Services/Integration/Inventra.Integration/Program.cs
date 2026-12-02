using System.Text.Json;
using System.Text.Json.Serialization;
using Inventra.BuildingBlocks.Auth;
using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Data;
using Inventra.BuildingBlocks.Hosting;
using Inventra.BuildingBlocks.Messaging;
using Inventra.Contracts.Integration;
using Inventra.Integration.Api;
using Inventra.Integration.Data;
using Inventra.Integration.Messaging;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddInventraAuthentication();
builder.AddTenantDatabase<IntegrationDbContext>("integrationdb");
builder.AddInventraMessaging("integration", "integrationdb", typeof(Program).Assembly, publishesNamespaceOf: typeof(WebhookDisabled),
    subscribesTo: ["assets", "workorders", "inventory"]);
builder.AddClientAccess("integration");
// Webhook deliveries: no redirects (a redirect could point inside), 10 seconds per attempt, and none of the
// default retries (Integration retries a delivery itself, later, and a POST retried at once could arrive twice).
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient<IWebhookSender, HttpWebhookSender>(c => c.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)));

var app = builder.Build();

await app.MigrateIfConfiguredAsync<IntegrationDbContext>();
await app.EnsureRowSecurityAppliesAsync<IntegrationDbContext>();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();

app.MapOpenApi().AllowAnonymous();
app.MapDefaultEndpoints();
app.MapDeadLetterEndpoints();
app.MapApiKeyResolve();
app.MapGroup("/").RequireClientAccess().MapApiKeyEndpoints().MapWebhookEndpoints();

app.Run();

public partial class Program;
