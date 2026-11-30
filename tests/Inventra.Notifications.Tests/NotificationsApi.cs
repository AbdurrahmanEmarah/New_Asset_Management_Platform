using Inventra.Testing;

[assembly: AssemblyFixture(typeof(Inventra.Notifications.Tests.NotificationsApi))]

namespace Inventra.Notifications.Tests;

public sealed class NotificationsApi : ServiceApi<Program>
{
    protected override string Name => "notifications";
    protected override string ConnectionName => "notificationsdb";
}
