using System.Text.Json;
using System.Text.Json.Serialization;
using Inventra.BuildingBlocks.Auth;
using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Data;
using Inventra.BuildingBlocks.Hosting;
using Inventra.BuildingBlocks.Messaging;
using Inventra.Contracts.Notifications;
using Inventra.Notifications.Api;
using Inventra.Notifications.Data;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddInventraAuthentication();
builder.AddTenantDatabase<NotificationsDbContext>("notificationsdb");
builder.AddInventraMessaging("notifications", "notificationsdb", typeof(Program).Assembly, publishesNamespaceOf: typeof(NotificationCreated), subscribesTo: ["workorders", "inventory"]);
builder.AddClientAccess("notifications");
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)));

var app = builder.Build();

await app.MigrateIfConfiguredAsync<NotificationsDbContext>();
await app.EnsureRowSecurityAppliesAsync<NotificationsDbContext>();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();

app.MapOpenApi().AllowAnonymous();
app.MapDefaultEndpoints();
app.MapDeadLetterEndpoints();
app.MapGroup("/").RequireClientAccess().MapNotificationEndpoints();

app.Run();

public partial class Program;
