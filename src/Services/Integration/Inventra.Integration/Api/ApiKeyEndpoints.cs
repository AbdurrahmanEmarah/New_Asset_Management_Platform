using Inventra.BuildingBlocks.Auth;
using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Data;
using Inventra.BuildingBlocks.Http;
using Inventra.Contracts.Access;
using Inventra.Integration.Data;
using Inventra.Integration.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Inventra.Integration.Api;

/// <summary>Scopes: permissions the key acts with. SiteIds: the sites it may touch (empty: every site). ExpiresAt: optional.</summary>
public sealed record ApiKeyRequest(string? Name, IReadOnlyList<string>? Scopes, IReadOnlyList<Guid>? SiteIds, DateTimeOffset? ExpiresAt);

/// <summary>Status: active, expired or revoked. Hint: the secret's last 4 characters.</summary>
public sealed record ApiKeyResponse(
    Guid Id, string Name, string Hint, IReadOnlyList<string> Scopes, IReadOnlyList<Guid> SiteIds, DateTimeOffset? ExpiresAt, string Status,
    DateTimeOffset CreatedAt, string CreatedByName, DateTimeOffset? RotatedAt, DateTimeOffset? RevokedAt, string? RevokedByName, DateTimeOffset? LastUsedAt);

/// <summary>A new or rotated key. Key is the full secret, shown only this once: store it now.</summary>
public sealed record ApiKeySecretResponse(ApiKeyResponse ApiKey, string Key);

public sealed record ResolveRequest(string? Key);

public sealed record ScopeOption(string Key, string Label);

/// <summary>
/// API keys for a client's own integrations. Needs "Integrations and API keys". A key acts with its
/// scopes (a subset of permissions) at its sites; it can't manage people, roles, settings or keys.
/// </summary>
public static class ApiKeyEndpoints
{
    public const string Manage = "integrations.manage";

    /// <summary>Permissions a key may carry: everything except running the company itself.</summary>
    public static readonly string[] Excluded = ["users.manage", "roles.manage", "settings.manage", "integrations.manage", "audit.view"];

    public static IEnumerable<string> Allowed => PermissionNames.Labels.Keys.Except(Excluded).Order();

    public static RouteGroupBuilder MapApiKeyEndpoints(this RouteGroupBuilder app)
    {
        var keys = app.MapGroup("/api-keys").WithTags("API keys").RequirePermission(Manage);
        keys.MapGet("/", List).Produces<List<ApiKeyResponse>>();
        keys.MapGet("/scopes", (Func<IResult>)(() => TypedResults.Ok(Allowed.Select(k => new ScopeOption(k, PermissionNames.Of(k))).ToList())))
            .Produces<List<ScopeOption>>().WithSummary("The permissions a key can be given.");
        keys.MapPost("/", Create).Produces<ApiKeySecretResponse>(201).ProducesValidationProblem()
            .WithSummary("Makes a key. The answer holds the secret; it's shown only this once.");
        keys.MapPost("/{id:guid}/rotate", Rotate).Produces<ApiKeySecretResponse>().ProducesProblem(404).ProducesProblem(409)
            .WithSummary("Gives the key a new secret (shown once); the old one stops working within 30 seconds.");
        keys.MapPost("/{id:guid}/revoke", Revoke).Produces<ApiKeyResponse>().ProducesProblem(404).ProducesProblem(409)
            .WithSummary("Turns the key off for good; it stops working within 30 seconds.");
        return app;
    }

    /// <summary>For the services' sign-in (not behind the client gate): what a presented key may do, or 404.</summary>
    public static IEndpointRouteBuilder MapApiKeyResolve(this IEndpointRouteBuilder app)
    {
        app.MapPost("/internal/api-keys/resolve", Resolve).AllowAnonymous().WithTags("Internal").Produces<ApiKeyInfo>().ProducesProblem(404)
            .WithSummary("Used by every service to check an \"Authorization: ApiKey …\" header. 404 when the key is unknown, revoked or expired.");
        return app;
    }

    private static IResult NoSuchKey() => Problems.NotFound("No API key has this id. Reload the list.");

    private static ApiKeyResponse Response(ApiKey k, DateTimeOffset now) => new(k.Id, k.Name, k.Hint, k.Scopes, k.SiteIds, k.ExpiresAt, k.Status(now),
        k.CreatedAt, k.CreatedByName, k.RotatedAt, k.RevokedAt, k.RevokedByName, k.LastUsedAt);

    internal static async Task<IResult> List(IntegrationDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var keys = await db.ApiKeys.AsNoTracking().OrderBy(k => k.RevokedAt != null).ThenBy(k => k.Name).ToListAsync(ct);
        return TypedResults.Ok(keys.Select(k => Response(k, now)).ToList());
    }

    internal static async Task<IResult> Create(ApiKeyRequest request, ClientCaller caller, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var errors = new FieldErrors();
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > ApiKey.NameMax)
            errors.Add("name", $"Name the key (up to {ApiKey.NameMax} characters) after what uses it, e.g. ERP sync.");
        var scopes = request.Scopes ?? [];
        if (scopes.Count == 0) errors.Add("scopes", "Choose at least one permission the key needs, e.g. View assets.");
        var allowed = Allowed.ToHashSet();
        foreach (var s in scopes.Where(s => !allowed.Contains(s)))
            errors.Add("scopes", Excluded.Contains(s)
                ? $"A key can't have \"{PermissionNames.Of(s)}\": people, roles, settings and keys are managed by people in the web app."
                : $"\"{s}\" isn't a permission. Choose from the list.");
        foreach (var s in scopes.Where(s => allowed.Contains(s) && !caller.Has(s)))
            errors.Add("scopes", $"You can't give a key \"{PermissionNames.Of(s)}\", because you don't have it yourself.");
        foreach (var site in request.SiteIds ?? [])
            if (scopes.Any(s => allowed.Contains(s) && !caller.HasAt(s, site)))
                errors.Add("siteIds", "Choose only sites where you yourself hold every permission you give the key.");
        if ((request.SiteIds ?? []).Count == 0 && scopes.Any(s => allowed.Contains(s) && caller.Has(s) && caller.SitesFor(s) is not null))
            errors.Add("siteIds", "Choose the sites the key may touch: your own role doesn't cover every site.");
        if (request.ExpiresAt is { } exp && (exp <= now || exp > now.AddYears(3))) errors.Add("expiresAt", "Choose an expiry date in the future, at most 3 years ahead.");
        if (errors.Any) return errors.ToResult();

        var (key, text) = ApiKey.Create(caller.TenantId, request.Name!, scopes, request.SiteIds ?? [], request.ExpiresAt, caller.ActorName, now);
        db.ApiKeys.Add(key);
        await outbox.PublishAsync(caller.Activity("integration", "api_key.created", "api_key", key.Id,
            $"Made the API key \"{key.Name}\" (…{key.Hint}) with {string.Join(", ", key.Scopes)}{(key.SiteIds.Count > 0 ? $" at {key.SiteIds.Count} site(s)" : "")}.", now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Created($"/api-keys/{key.Id}", new ApiKeySecretResponse(Response(key, now), text));
    }

    internal static async Task<IResult> Rotate(Guid id, ClientCaller caller, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox, TimeProvider clock,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Id == id, ct);
        if (key is null) return NoSuchKey();
        if (key.CannotChangeReason(now) is { } why) return Problems.Conflict(why);
        var text = key.Rotate(now);
        await outbox.PublishAsync(caller.Activity("integration", "api_key.rotated", "api_key", key.Id, $"Gave the API key \"{key.Name}\" a new secret (…{key.Hint}).", now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Ok(new ApiKeySecretResponse(Response(key, now), text));
    }

    internal static async Task<IResult> Revoke(Guid id, ClientCaller caller, IntegrationDbContext db, IDbContextOutbox<IntegrationDbContext> outbox, TimeProvider clock,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Id == id, ct);
        if (key is null) return NoSuchKey();
        if (key.CannotChangeReason(now) is { } why) return Problems.Conflict(why);
        key.Revoke(caller.ActorName, now);
        await outbox.PublishAsync(caller.Activity("integration", "api_key.revoked", "api_key", key.Id, $"Revoked the API key \"{key.Name}\" (…{key.Hint}).", now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return TypedResults.Ok(Response(key, now));
    }

    internal static async Task<IResult> Resolve(ResolveRequest request, IntegrationDbContext db, ITenantContext tenant, TimeProvider clock, CancellationToken ct)
    {
        IResult Unknown() => Problems.NotFound("This API key isn't valid: it's unknown, revoked or expired.");
        if (request.Key is null || ApiKey.Parse(request.Key) is not { } parsed) return Unknown();
        await tenant.UseAsync(parsed.ClientId, ct);
        var hash = ApiKey.Hash(parsed.Secret);
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.SecretHash == hash, ct);
        var now = clock.GetUtcNow();
        if (key is null || !key.Matches(parsed.Secret) || !key.IsActive(now)) return Unknown();
        if (key.Used(now))
        {
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another request noted the use at the same moment.
            }
        }

        return TypedResults.Ok(new ApiKeyInfo(key.Id, key.TenantId, key.Name, key.Scopes, key.SiteIds));
    }
}
