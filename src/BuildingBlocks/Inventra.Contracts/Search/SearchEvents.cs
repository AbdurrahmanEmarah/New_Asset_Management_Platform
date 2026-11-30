namespace Inventra.Contracts.Search;

// Published by Search (exchange "inventra.search.events").

/// <summary>
/// Search has no index for this client yet (its first search). Assets, Work Orders, Inventory and Access
/// each send their current data again (AssetChanged, WorkOrderStatusChanged, PartChanged, SiteUpdated).
/// </summary>
public sealed record SearchIndexRequested(Guid ClientId, DateTimeOffset RequestedAt);
