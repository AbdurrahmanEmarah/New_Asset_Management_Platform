namespace Inventra.Contracts.Documents;

/// <summary>How much file storage a client uses. Tenancy keeps the one with the latest CountedAt.</summary>
public sealed record ClientStorageCounted(Guid ClientId, long Bytes, DateTimeOffset CountedAt);

/// <summary>The client's logo was uploaded (Version ≥ 1) or removed (Version null). Access keeps it for /me.</summary>
public sealed record BrandingLogoChanged(Guid ClientId, int? Version, DateTimeOffset OccurredAt);
