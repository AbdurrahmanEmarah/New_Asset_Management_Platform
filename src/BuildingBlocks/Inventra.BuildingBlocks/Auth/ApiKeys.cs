using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Inventra.BuildingBlocks.Auth;

/// <summary>What an API key may do: its client, its scopes (permissions) and its sites (empty: all).</summary>
public sealed record ApiKeyInfo(Guid KeyId, Guid ClientId, string Name, IReadOnlyList<string> Scopes, IReadOnlyList<Guid> SiteIds);

/// <summary>Turns a presented API key into what it may do, or null when it isn't valid (unknown, revoked or expired).</summary>
public interface IApiKeyResolver
{
    Task<ApiKeyInfo?> ResolveAsync(string key, CancellationToken ct);
}

/// <summary>
/// Asks Integration (POST /internal/api-keys/resolve). Answers are cached for 30 seconds per key (10 for
/// refusals), so a burst of calls costs one lookup; a revoked key stops working within that window.
/// Throws <see cref="HttpRequestException"/> when Integration can't answer, so nothing is let in by mistake.
/// </summary>
internal sealed class IntegrationApiKeyResolver(HttpClient http, IMemoryCache cache) : IApiKeyResolver
{
    private sealed record Answer(ApiKeyInfo? Info);

    public async Task<ApiKeyInfo?> ResolveAsync(string key, CancellationToken ct)
    {
        var cacheKey = "apikey:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        if (cache.TryGetValue<Answer>(cacheKey, out var cached) && cached is not null) return cached.Info;
        using var response = await http.PostAsJsonAsync("/internal/api-keys/resolve", new { key }, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            cache.Set(cacheKey, new Answer(null), TimeSpan.FromSeconds(10));
            return null;
        }

        response.EnsureSuccessStatusCode();
        var info = await response.Content.ReadFromJsonAsync<ApiKeyInfo>(ct);
        cache.Set(cacheKey, new Answer(info), TimeSpan.FromSeconds(30));
        return info;
    }
}

/// <summary>
/// "Authorization: ApiKey &lt;key&gt;". A valid key signs in as the client's integration: tenant realm,
/// the client's id, and the key's scopes and sites as claims. Client services turn those into the
/// caller (permissions and site scope) without asking Access; audit entries show actor kind "api_key".
/// </summary>
public sealed class ApiKeyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IApiKeyResolver resolver)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Prefix = "ApiKey ";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();
        var key = header[Prefix.Length..].Trim();
        ApiKeyInfo? info;
        try
        {
            info = await resolver.ResolveAsync(key, Context.RequestAborted);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Logger.LogError(ex, "Integration couldn't be reached to check an API key");
            return AuthenticateResult.Fail("API keys can't be checked just now. Try again in a minute.");
        }

        if (info is null) return AuthenticateResult.Fail("This API key isn't valid: it's unknown, revoked or expired. Ask your company's Admin for a new key.");
        var identity = new ClaimsIdentity(ApiKeyClaims.AuthenticationType, InventraClaims.Name, InventraClaims.Roles);
        identity.AddClaim(new Claim(InventraClaims.Subject, $"apikey:{info.KeyId}"));
        identity.AddClaim(new Claim(InventraClaims.Name, $"API key {info.Name}"));
        identity.AddClaim(new Claim(InventraClaims.TenantId, info.ClientId.ToString()));
        identity.AddClaim(new Claim(ApiKeyClaims.KeyId, info.KeyId.ToString()));
        foreach (var scope in info.Scopes) identity.AddClaim(new Claim(ApiKeyClaims.Scope, scope));
        foreach (var site in info.SiteIds) identity.AddClaim(new Claim(ApiKeyClaims.Site, site.ToString()));
        AuthenticationExtensions.StampRealm(identity, InventraClaims.TenantRealm);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}

public static class ApiKeyClaims
{
    public const string AuthenticationType = "ApiKey";
    public const string KeyId = "inventra:api_key";
    public const string Scope = "inventra:scope";
    public const string Site = "inventra:site";

    /// <summary>The key, when the caller signed in with one.</summary>
    public static ApiKeyInfo? Of(ClaimsPrincipal user)
    {
        if (user.FindFirst(KeyId)?.Value is not { } id || !Guid.TryParse(id, out var keyId)) return null;
        if (!Guid.TryParse(user.FindFirst(InventraClaims.TenantId)?.Value, out var client)) return null;
        var name = user.FindFirst(InventraClaims.Name)?.Value ?? "";
        return new ApiKeyInfo(keyId, client, name.StartsWith("API key ", StringComparison.Ordinal) ? name["API key ".Length..] : name,
            user.FindAll(Scope).Select(c => c.Value).ToList(), user.FindAll(Site).Select(c => Guid.Parse(c.Value)).ToList());
    }
}
