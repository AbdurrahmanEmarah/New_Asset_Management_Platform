namespace Inventra.Contracts.Assets;

/// <summary>How many assets a client has (retired ones excluded). Tenancy keeps the one with the latest CountedAt.</summary>
public sealed record ClientAssetsCounted(Guid ClientId, int Assets, DateTimeOffset CountedAt);

/// <summary>Assets has no copy of this client's sites yet (a client from before site sync). Access answers with SiteUpdated for each site.</summary>
public sealed record SitesRequested(Guid ClientId, DateTimeOffset RequestedAt);

/// <summary>
/// An asset was added or changed (published by Assets). Work Orders keeps a copy for site scope and PM
/// schedules; Search indexes it. TypeName, Location and ValuesText (the field values as plain text) were
/// added in milestone 06 and default for older messages. Change (milestone 07) says what happened:
/// created, updated, moved or retired; empty when Assets sends its data again (a backfill), so
/// webhooks don't fire for it.
/// </summary>
public sealed record AssetChanged(
    Guid ClientId, Guid AssetId, string Tag, string Name, Guid TypeId, Guid? SiteId, bool Retired, DateTimeOffset OccurredAt,
    string TypeName = "", string Location = "", string ValuesText = "", string Change = "");

