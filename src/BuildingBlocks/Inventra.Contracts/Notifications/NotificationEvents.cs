namespace Inventra.Contracts.Notifications;

// Published by Notifications (exchange "inventra.notifications.events").

/// <summary>
/// Someone got an in-app notification (UserId null: everyone at the site with the audience permission).
/// Nobody listens yet; it's there for push or email later.
/// </summary>
public sealed record NotificationCreated(Guid ClientId, Guid NotificationId, Guid? UserId, string Kind, string Title, DateTimeOffset At);
