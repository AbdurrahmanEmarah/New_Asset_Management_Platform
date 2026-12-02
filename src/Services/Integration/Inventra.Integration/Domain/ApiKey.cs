using System.Security.Cryptography;
using System.Text;

namespace Inventra.Integration.Domain;

/// <summary>
/// An API key of a client. The secret is shown once, when the key is made or rotated; only its SHA-256
/// hash is stored. The key text is "ik_{clientId:N}_{secret}", so Integration can find the client's row
/// (row-level security) before comparing hashes.
/// </summary>
public sealed class ApiKey
{
    public const int NameMax = 80;

    private ApiKey() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string Name { get; private set; } = "";

    /// <summary>The last 4 characters of the secret, to tell keys apart.</summary>
    public string Hint { get; private set; } = "";
    public string SecretHash { get; private set; } = "";
    public List<string> Scopes { get; private set; } = [];
    public List<Guid> SiteIds { get; private set; } = [];
    public DateTimeOffset? ExpiresAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string CreatedByName { get; private set; } = "";
    public DateTimeOffset? RotatedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public string? RevokedByName { get; private set; }
    public DateTimeOffset? LastUsedAt { get; private set; }
    public uint Version { get; private set; }

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && (ExpiresAt is null || ExpiresAt > now);

    public string Status(DateTimeOffset now) => RevokedAt is not null ? "revoked" : ExpiresAt is { } e && e <= now ? "expired" : "active";

    /// <summary>Makes a key; returns the full key text, which is never stored.</summary>
    public static (ApiKey Key, string Text) Create(Guid tenantId, string name, IEnumerable<string> scopes, IEnumerable<Guid> siteIds, DateTimeOffset? expiresAt,
        string byName, DateTimeOffset now)
    {
        var key = new ApiKey
        {
            Id = Guid.CreateVersion7(now), TenantId = tenantId, Name = name.Trim(), Scopes = scopes.Distinct().Order().ToList(), SiteIds = siteIds.Distinct().ToList(),
            ExpiresAt = expiresAt, CreatedAt = now, CreatedByName = byName,
        };
        return (key, key.NewSecret());
    }

    private string NewSecret()
    {
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        SecretHash = Hash(secret);
        Hint = secret[^4..];
        return $"ik_{TenantId:N}_{secret}";
    }

    public static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    /// <summary>The client and the secret in a presented key, or null when it isn't shaped like one of ours.</summary>
    public static (Guid ClientId, string Secret)? Parse(string text)
    {
        var parts = text.Trim().Split('_', 3);
        if (parts.Length != 3 || parts[0] != "ik" || !Guid.TryParseExact(parts[1], "N", out var client) || parts[2].Length < 20) return null;
        return (client, parts[2]);
    }

    /// <summary>Compares in constant time, so the answer's timing doesn't leak the hash.</summary>
    public bool Matches(string secret) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(secret)), Encoding.ASCII.GetBytes(SecretHash));

    public string? CannotChangeReason(DateTimeOffset now) => RevokedAt is not null ? $"The key \"{Name}\" is revoked. Make a new key instead." : null;

    /// <summary>A new secret; the old one stops working at once.</summary>
    public string Rotate(DateTimeOffset now)
    {
        RotatedAt = now;
        return NewSecret();
    }

    public void Revoke(string byName, DateTimeOffset now) => (RevokedAt, RevokedByName) = (now, byName);

    public bool Used(DateTimeOffset now)
    {
        if (LastUsedAt is { } last && now - last < TimeSpan.FromMinutes(1)) return false;
        LastUsedAt = now;
        return true;
    }
}
