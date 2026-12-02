namespace Inventra.Contracts.Integration;

// Published by Integration (exchange "inventra.integration.events").

/// <summary>A webhook subscription was turned off after repeated failed deliveries. Nobody listens yet (for notifications later).</summary>
public sealed record WebhookDisabled(Guid ClientId, Guid SubscriptionId, string Url, string Reason, DateTimeOffset OccurredAt);
