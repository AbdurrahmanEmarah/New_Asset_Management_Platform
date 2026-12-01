using System.Threading.RateLimiting;
using Inventra.BuildingBlocks.Auth;
using Inventra.BuildingBlocks.Hosting;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddInventraAuthentication();

builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    .AddServiceDiscoveryDestinationResolver();

// Every route requires a valid token; each service then checks permissions itself.
builder.Services.AddAuthorizationBuilder().AddPolicy("signed-in", p => p.RequireAuthenticatedUser());

var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(origins)
    .AllowAnyHeader()
    .AllowAnyMethod()
    .WithExposedHeaders("Location", "Content-Disposition", "Retry-After")));

// API keys are limited per key (ApiKeys:RequestsPerMinute, default 600); people signed in to the apps aren't.
var perMinute = builder.Configuration.GetValue("ApiKeys:RequestsPerMinute", 600);
builder.Services.AddRateLimiter(o =>
{
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
        http.User.FindFirst(ApiKeyClaims.KeyId)?.Value is { } key
            ? RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
            : RateLimitPartition.GetNoLimiter(""));
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (context, ct) =>
    {
        context.HttpContext.Response.Headers.RetryAfter = "60";
        await TypedResults.Problem(statusCode: 429, title: "Too many requests.",
            detail: $"This API key made more than {perMinute} requests in a minute. Wait a minute and try again, or spread the calls out.")
            .ExecuteAsync(context.HttpContext);
    };
});

var app = builder.Build();

app.UseCors();

// Failed messages are handled through Tenancy (/api/tenancy/platform/services/{service}/dead-letters), which
// writes the platform audit; the services' own /platform/dead-letters endpoints aren't routed from outside.
app.Use(async (http, next) =>
{
    var segments = http.Request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];
    if (segments.Length >= 4 && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)
        && segments[2].Equals("platform", StringComparison.OrdinalIgnoreCase) && segments[3].Equals("dead-letters", StringComparison.OrdinalIgnoreCase))
    {
        await TypedResults.Problem(statusCode: 404, title: "Not found.",
            detail: "Failed messages are handled on the platform console's Health page (/api/tenancy/platform/services/{service}/dead-letters).")
            .ExecuteAsync(http);
        return;
    }

    await next(http);
});
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapDefaultEndpoints();
app.MapReverseProxy();

app.Run();

public partial class Program;
