namespace Inventra.Contracts.Assets;

/// <summary>How many assets a client has (retired ones excluded). Tenancy keeps the one with the latest CountedAt.</summary>
public sealed record ClientAssetsCounted(Guid ClientId, int Assets, DateTimeOffset CountedAt);

/// <summary>Assets has no copy of this client's sites yet (a client from before site sync). Access answers with SiteUpdated for each site.</summary>
public sealed record SitesRequested(Guid ClientId, DateTimeOffset RequestedAt);

/// <summary>An asset was added or changed (published by Assets). Work Orders keeps a copy for site scope and PM schedules.</summary>
public sealed record AssetChanged(
    Guid ClientId, Guid AssetId, string Tag, string Name, Guid TypeId, Guid? SiteId, bool Retired, DateTimeOffset OccurredAt);

/// <summary>A service has no copy of this client's assets yet (assets from before it existed). Assets re-sends AssetChanged for each.</summary>
public sealed record AssetsRequested(Guid ClientId, string Service, DateTimeOffset RequestedAt);
