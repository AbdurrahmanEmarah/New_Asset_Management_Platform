using System.Net;
using System.Net.Http.Json;
using Inventra.Contracts.Inventory;
using Inventra.Contracts.WorkOrders;
using Inventra.Notifications.Api;
using Inventra.Notifications.Data;
using Inventra.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Inventra.Testing.ServiceApi<Program>;

namespace Inventra.Notifications.Tests;

public sealed class PushTests(NotificationsApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Token() => $"ExponentPushToken[{Guid.NewGuid():N}]";

    private static Guid Id(TestUser user) => TestCallerDirectory.UserIdOf(user);

    private async Task<DeviceResponse> RegisterAsync(TestUser user, string token, string platform = "android") =>
        await Read<DeviceResponse>(await api.Client(user).PostAsJsonAsync("/devices", new DeviceRequest(token, platform), Ct));

    private async Task<int> DevicesAsync(Guid client, string token)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<Inventra.BuildingBlocks.Data.ITenantContext>().UseAsync(client, Ct);
        return await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Devices.CountAsync(d => d.Token == token, Ct);
    }

    [Fact]
    public async Task Devices_are_registered_per_person_and_follow_the_person_who_signed_in()
    {
        var client = Guid.NewGuid();
        var tess = TestUser.Member(client, "Tess Technician", "workorders.read");
        var tom = TestUser.Member(client, "Tom Technician", "workorders.read");
        var token = Token();

        var errors = await FieldErrors(await api.Client(tess).PostAsJsonAsync("/devices", new DeviceRequest("abc", "windows"), Ct));
        Assert.StartsWith("Send the Expo push token", errors["token"][0]);
        Assert.Equal("Use ios or android.", errors["platform"][0]);

        var first = await RegisterAsync(tess, token);
        var again = await RegisterAsync(tess, token, "ios"); // every app start: same row, refreshed
        Assert.Equal((first.RegisteredAt.ToUnixTimeMilliseconds(), "ios"), (again.RegisteredAt.ToUnixTimeMilliseconds(), again.Platform));
        Assert.Equal(1, await DevicesAsync(client, token));

        Assert.Contains("support pass", await Problem(await api.Support(client, "change").PostAsJsonAsync("/devices", new DeviceRequest(Token(), "ios"), Ct), HttpStatusCode.Forbidden));
        Assert.Contains("support pass", await Problem(await api.Support(client, "change").DeleteAsync($"/devices/{Uri.EscapeDataString(token)}", Ct), HttpStatusCode.Forbidden));

        await RegisterAsync(tom, token); // Tom signs in on Tess's phone: the phone is his now
        Assert.Equal(HttpStatusCode.NoContent, (await api.Client(tess).DeleteAsync($"/devices/{Uri.EscapeDataString(token)}", Ct)).StatusCode);
        Assert.Equal(1, await DevicesAsync(client, token)); // not hers to remove any more

        await api.DeliverAsync(new WorkOrderStatusChanged(client, Guid.NewGuid(), "WO-000101", Guid.NewGuid(), "approved", "assigned", "Pat Planner", DateTimeOffset.UtcNow,
            "Belt slipping", null, null, Id(tom), "Tom Technician", null, AssigneeChanged: true));
        var push = Assert.Single(await api.Expo.WaitForAsync(m => m.To == token));
        Assert.Equal(("Assigned to you: WO-000101: Belt slipping", "assigned", "Bearer test-expo-token"), (push.Title, push.Kind, push.Authorization));
        Assert.StartsWith("/work-orders/", push.Link);

        Assert.Equal(HttpStatusCode.NoContent, (await api.Client(tom).DeleteAsync($"/devices/{Uri.EscapeDataString(token)}", Ct)).StatusCode);
        Assert.Equal(0, await DevicesAsync(client, token));
        Assert.Equal(HttpStatusCode.NoContent, (await api.Client(tom).DeleteAsync($"/devices/{Uri.EscapeDataString(token)}", Ct)).StatusCode); // already gone: still 204
    }

    [Fact]
    public async Task Site_notices_reach_the_audience_at_that_site_and_unregistered_phones_are_forgotten()
    {
        var client = Guid.NewGuid();
        var north = Guid.NewGuid();
        var south = Guid.NewGuid();
        var northKeeper = TestUser.Member(client, "Nora Keeper", "inventory.manage") with { Sites = [north] };
        var southKeeper = TestUser.Member(client, "Sam Keeper", "inventory.manage") with { Sites = [south] };
        var owner = TestUser.Member(client, "Olga Owner", "owner");
        var tech = TestUser.Member(client, "Tess Technician", "workorders.read");
        var (n, s, o, t, gone) = (Token(), Token(), Token(), Token(), Token());
        await RegisterAsync(northKeeper, n);
        await RegisterAsync(southKeeper, s);
        await RegisterAsync(owner, o);
        await RegisterAsync(tech, t);
        await RegisterAsync(northKeeper, gone, "ios"); // a second phone, since uninstalled
        api.Expo.Gone[gone] = true;
        api.Expo.FailNext(1); // Expo is briefly down: the batch is tried again

        var part = Guid.NewGuid();
        await api.DeliverAsync(new StockLow(client, Guid.NewGuid(), "North store", north, part, "BRG-6204", "Bearing 6204", "pcs", 1, 4, 10, DateOnly.FromDateTime(DateTime.UtcNow), DateTimeOffset.UtcNow));

        var pushes = await api.Expo.WaitForAsync(m => m.Kind == "low_stock" && m.Body.Contains("below the minimum of 4"), 3);
        Assert.Equal(new[] { n, o, gone }.Order(), pushes.Select(p => p.To).Order());
        Assert.DoesNotContain(api.Expo.Messages, m => m.To == s || m.To == t);
        Assert.Equal("Low stock: BRG-6204 Bearing 6204 in North store", pushes[0].Title);

        for (var i = 0; i < 100 && await DevicesAsync(client, gone) > 0; i++) await Task.Delay(50, Ct);
        Assert.Equal(0, await DevicesAsync(client, gone));
        Assert.Equal(1, await DevicesAsync(client, n));
    }
}
