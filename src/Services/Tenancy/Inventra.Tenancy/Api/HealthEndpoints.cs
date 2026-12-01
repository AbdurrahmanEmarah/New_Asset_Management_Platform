using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Inventra.BuildingBlocks.Auth;
using Inventra.BuildingBlocks.Http;
using Inventra.BuildingBlocks.Messaging;
using Inventra.Tenancy.Data;
using Inventra.Tenancy.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Inventra.Tenancy.Api;

/// <summary>
/// Status: healthy, degraded, unhealthy (the service answered but a check failed) or unreachable (no answer within 5 s).
/// DeadLetters: failed messages waiting for a decision; null when they couldn't be counted.
/// </summary>
public sealed record ServiceHealth(string Service, string Status, string? Detail, int? DeadLetters, long ResponseMs);

/// <summary>Status: the worst of the services' statuses.</summary>
public sealed record PlatformHealth(DateTimeOffset CheckedAt, string Status, int DeadLetters, IReadOnlyList<ServiceHealth> Services);

/// <summary>What one service answered: its status code and, when it failed, the problem's sentence.</summary>
public sealed record ServiceAnswer<T>(HttpStatusCode Status, T? Value, string? Problem);

/// <summary>Talks to the other services for the health page. Swapped for a fake in tests.</summary>
public interface IPlatformServices
{
    IReadOnlyList<string> Names { get; }
    Task<ServiceHealth> CheckAsync(string service, string? authorization, CancellationToken ct);
    Task<ServiceAnswer<DeadLetterList>> DeadLettersAsync(string service, int limit, string? authorization, CancellationToken ct);
    Task<ServiceAnswer<DeadLetterChanged>> ReplayAsync(string service, Guid id, string? authorization, CancellationToken ct);
    Task<ServiceAnswer<DeadLetterChanged>> DiscardAsync(string service, Guid id, string? authorization, CancellationToken ct);
}

/// <summary>
/// Over HTTP with service discovery (https+http://{service}), passing on the caller's own token, so each
/// service checks the caller is platform owner or support itself. Tenancy itself is answered in-process.
/// </summary>
internal sealed class HttpPlatformServices(HttpClient http, IConfiguration config) : IPlatformServices
{
    public static readonly string[] Defaults = ["access", "catalog", "assets", "documents", "workorders", "notifications", "inventory", "search", "integration"];

    public IReadOnlyList<string> Names { get; } = config.GetSection("Platform:Services").Get<string[]>() is { Length: > 0 } names ? names : Defaults;

    public async Task<ServiceHealth> CheckAsync(string service, string? authorization, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        string status;
        string? detail = null;
        try
        {
            using var response = await http.GetAsync($"https+http://{service}/health", ct);
            var text = (await response.Content.ReadAsStringAsync(ct)).Trim();
            status = text.ToLowerInvariant() switch
            {
                "healthy" => "healthy",
                "degraded" => "degraded",
                _ => "unhealthy",
            };
            if (status != "healthy") detail = $"Its health check answered {(int)response.StatusCode} {text}. Look at the service's logs for the failing check.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return new ServiceHealth(service, "unreachable",
                $"No answer ({Short(ex)}). Check that the service is running and its database is reachable.", null, watch.ElapsedMilliseconds);
        }

        var elapsed = watch.ElapsedMilliseconds;
        var count = await SendAsync<DeadLetterCount>(HttpMethod.Get, service, $"{DeadLetterEndpoints.Path}/count", authorization, ct);
        return new ServiceHealth(service, status, detail, count.Value?.Total, elapsed);
    }

    public Task<ServiceAnswer<DeadLetterList>> DeadLettersAsync(string service, int limit, string? authorization, CancellationToken ct) =>
        SendAsync<DeadLetterList>(HttpMethod.Get, service, $"{DeadLetterEndpoints.Path}?limit={limit}", authorization, ct);

    public Task<ServiceAnswer<DeadLetterChanged>> ReplayAsync(string service, Guid id, string? authorization, CancellationToken ct) =>
        SendAsync<DeadLetterChanged>(HttpMethod.Post, service, $"{DeadLetterEndpoints.Path}/{id}/replay", authorization, ct);

    public Task<ServiceAnswer<DeadLetterChanged>> DiscardAsync(string service, Guid id, string? authorization, CancellationToken ct) =>
        SendAsync<DeadLetterChanged>(HttpMethod.Delete, service, $"{DeadLetterEndpoints.Path}/{id}", authorization, ct);

    private async Task<ServiceAnswer<T>> SendAsync<T>(HttpMethod method, string service, string path, string? authorization, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, $"https+http://{service}{path}");
        if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return new ServiceAnswer<T>(response.StatusCode, await response.Content.ReadFromJsonAsync<T>(ct), null);
            var problem = response.Content.Headers.ContentType?.MediaType?.Contains("json") == true
                ? (await response.Content.ReadFromJsonAsync<ProblemDetails>(ct))?.Detail
                : null;
            return new ServiceAnswer<T>(response.StatusCode, default, problem ?? $"The {service} service answered {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return new ServiceAnswer<T>(HttpStatusCode.BadGateway, default,
                $"The {service} service didn't answer ({Short(ex)}). Check its status on the Health page and try again.");
        }
    }

    private static string Short(Exception ex) => ex is TaskCanceledException ? "timed out after 5 seconds" : ex.Message.TrimEnd('.');
}

/// <summary>
/// The platform console's Health page: every service's health and failed messages (dead letters), with replay and
/// discard. Platform owner and support only (PlatformPolicies.Operate); replays and discards go in the platform audit.
/// </summary>
public static class HealthEndpoints
{
    public const string Self = "tenancy";

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/platform").WithTags("Platform health").RequireAuthorization(PlatformPolicies.Operate);
        group.MapGet("/health", Summary).Produces<PlatformHealth>().WithSummary("Every service's health and its count of failed messages, checked now.");
        group.MapGet("/services/{service}/dead-letters", List).Produces<DeadLetterList>().ProducesProblem(404).ProducesProblem(502)
            .WithSummary("A service's failed messages, newest first (up to limit, default 100).");
        group.MapPost("/services/{service}/dead-letters/{id:guid}/replay", Replay).Produces<DeadLetterChanged>().ProducesProblem(404).ProducesProblem(409).ProducesProblem(502)
            .WithSummary("Puts the message back on its queue; it's handled again within a few seconds.");
        group.MapDelete("/services/{service}/dead-letters/{id:guid}", Discard).Produces<DeadLetterChanged>().ProducesProblem(404).ProducesProblem(502)
            .WithSummary("Throws the message away for good.");
        return app;
    }

    private static string? Authorization(HttpContext http) => http.Request.Headers.Authorization.FirstOrDefault();

    private static IResult? Unknown(string service, IPlatformServices services) =>
        service == Self || services.Names.Contains(service) ? null
            : Problems.NotFound($"There's no service called \"{service}\". Use one of: {string.Join(", ", services.Names.Prepend(Self))}.");

    private static IResult Failed<T>(ServiceAnswer<T> answer) => answer.Status switch
    {
        HttpStatusCode.NotFound => Problems.NotFound(answer.Problem!),
        HttpStatusCode.Conflict => Problems.Conflict(answer.Problem!),
        _ => TypedResults.Problem(statusCode: 502, title: "The service couldn't do this.", detail: answer.Problem),
    };

    internal static async Task<IResult> Summary(HttpContext http, IPlatformServices services, HealthCheckService checks, DeadLetterStore deadLetters, TimeProvider clock,
        CancellationToken ct)
    {
        var self = SelfAsync(checks, deadLetters, ct);
        var others = services.Names.Select(name => services.CheckAsync(name, Authorization(http), ct));
        var all = await Task.WhenAll(others.Prepend(self));
        string[] order = ["healthy", "degraded", "unhealthy", "unreachable"];
        var worst = all.Select(s => Array.IndexOf(order, s.Status)).DefaultIfEmpty(0).Max();
        return TypedResults.Ok(new PlatformHealth(clock.GetUtcNow(), order[Math.Max(worst, 0)], all.Sum(s => s.DeadLetters ?? 0), all));
    }

    private static async Task<ServiceHealth> SelfAsync(HealthCheckService checks, DeadLetterStore deadLetters, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var report = await checks.CheckHealthAsync(ct);
        var elapsed = watch.ElapsedMilliseconds;
        var failing = report.Entries.Where(e => e.Value.Status != HealthStatus.Healthy).Select(e => e.Key).ToList();
        int? count;
        try
        {
            count = await deadLetters.CountAsync(ct);
        }
        catch (Npgsql.NpgsqlException)
        {
            count = null;
        }

        return new ServiceHealth(Self, report.Status.ToString().ToLowerInvariant(),
            failing.Count == 0 ? null : $"Failing checks: {string.Join(", ", failing)}.", count, elapsed);
    }

    internal static async Task<IResult> List(string service, int? limit, HttpContext http, IPlatformServices services, DeadLetterStore deadLetters, CancellationToken ct)
    {
        if (Unknown(service, services) is { } unknown) return unknown;
        var take = Math.Clamp(limit ?? 100, 1, 500);
        if (service == Self) return TypedResults.Ok(await deadLetters.ListAsync(take, ct));
        var answer = await services.DeadLettersAsync(service, take, Authorization(http), ct);
        return answer.Value is { } list ? TypedResults.Ok(list) : Failed(answer);
    }

    internal static Task<IResult> Replay(string service, Guid id, HttpContext http, IPlatformServices services, DeadLetterStore deadLetters, TenancyDbContext db,
        ICurrentUser user, TimeProvider clock, CancellationToken ct) =>
        ChangeAsync(service, id, replay: true, http, services, deadLetters, db, user, clock, ct);

    internal static Task<IResult> Discard(string service, Guid id, HttpContext http, IPlatformServices services, DeadLetterStore deadLetters, TenancyDbContext db,
        ICurrentUser user, TimeProvider clock, CancellationToken ct) =>
        ChangeAsync(service, id, replay: false, http, services, deadLetters, db, user, clock, ct);

    private static async Task<IResult> ChangeAsync(string service, Guid id, bool replay, HttpContext http, IPlatformServices services, DeadLetterStore deadLetters,
        TenancyDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        if (Unknown(service, services) is { } unknown) return unknown;
        ServiceAnswer<DeadLetterChanged> answer;
        if (service == Self)
        {
            var type = replay ? await deadLetters.ReplayAsync(id, ct) : await deadLetters.DiscardAsync(id, ct);
            answer = type switch
            {
                null => new(HttpStatusCode.NotFound, null, "This failed message isn't there any more: it was replayed or discarded. Reload the list."),
                "" => new(HttpStatusCode.Conflict, null, "This message is already waiting to be tried again. Reload the list in a few seconds."),
                _ => new(HttpStatusCode.OK, new DeadLetterChanged(id, type), null),
            };
        }
        else
        {
            answer = replay ? await services.ReplayAsync(service, id, Authorization(http), ct) : await services.DiscardAsync(service, id, Authorization(http), ct);
        }

        if (answer.Value is not { } changed) return Failed(answer);
        db.AuditEntries.Add(PlatformAuditEntry.For(user.Id, user.Name, replay ? AuditActions.DeadLetterReplayed : AuditActions.DeadLetterDiscarded, null,
            $"{(replay ? "Replayed" : "Discarded")} the failed {changed.MessageType} message {id} in {service}.", clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(changed);
    }
}
