namespace Inventra.Contracts.Inventory;

// Published by Inventory (exchange "inventra.inventory.events").

/// <summary>
/// Free stock (on hand minus reserved) of a part in a store is below its minimum level. Published at
/// most once per part per store per day (OnDate, UTC). Notifications tells the people who manage
/// inventory at the store's site.
/// </summary>
public sealed record StockLow(
    Guid ClientId, Guid StoreId, string StoreName, Guid SiteId, Guid PartId, string PartNumber, string PartName, string Unit,
    decimal Available, decimal MinLevel, decimal ReorderQuantity, DateOnly OnDate, DateTimeOffset OccurredAt);

/// <summary>Inventory has no copy of this client's sites yet (a client from before Inventory existed). Access re-sends them.</summary>
public sealed record InventorySitesRequested(Guid ClientId, DateTimeOffset RequestedAt);

/// <summary>A part was added or changed in the catalogue (Search indexes it).</summary>
public sealed record PartChanged(
    Guid ClientId, Guid PartId, string Number, string Name, string Category, string Unit, bool Active, DateTimeOffset OccurredAt);

/// <summary>A purchase request was drafted, submitted, approved, rejected or received (Status, lower case). For webhooks.</summary>
public sealed record PurchaseRequestChanged(
    Guid ClientId, Guid PurchaseRequestId, string Number, Guid StoreId, string Status, decimal Total, string ByName, DateTimeOffset OccurredAt);
