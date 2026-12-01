using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Notifications.Data;
using Inventra.Notifications.Domain;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Notifications.Api;

/// <summary>Token: the Expo push token from the field app. Platform: ios or android.</summary>
public sealed record DeviceRequest(string? Token, string? Platform);

public sealed record DeviceResponse(string Token, string Platform, DateTimeOffset RegisteredAt, DateTimeOffset RefreshedAt);

/// <summary>
/// The field app registers the phone after sign-in and on every start, and removes it at sign-out. A phone gets
/// pushes for the person's own notifications and for the site notices their roles put them in.
/// </summary>
public static class DeviceEndpoints
{
    public static RouteGroupBuilder MapDeviceEndpoints(this RouteGroupBuilder app)
    {
        var devices = app.MapGroup("/devices").WithTags("Devices");
        devices.MapPost("/", Register).Produces<DeviceResponse>().ProducesValidationProblem().ProducesProblem(403)
            .WithSummary("Registers (or refreshes) this phone for push notifications to the signed-in person. Safe to repeat.");
        devices.MapDelete("/{token}", Remove).Produces(204).ProducesProblem(403)
            .WithSummary("Stops pushes to this phone (URL-encoded token). Only your own; 204 even when it wasn't registered.");
        return app;
    }

    private static IResult? NotAPerson(ClientCaller caller) =>
        caller.IsSupport ? Problems.Forbidden("Phones can't be registered for push notifications under a support pass; they belong to the company's own people.")
        : caller.Info.UserId is null ? Problems.Forbidden("Only a signed-in person can register a phone for push notifications. Sign in to the field app.")
        : null;

    internal static async Task<IResult> Register(DeviceRequest request, ClientCaller caller, NotificationsDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (NotAPerson(caller) is { } refused) return refused;
        var errors = new FieldErrors();
        var token = request.Token?.Trim();
        if (!PushDevice.IsExpoToken(token)) errors.Add("token", "Send the Expo push token from getExpoPushTokenAsync, e.g. ExponentPushToken[xxxxxxxx].");
        var platform = request.Platform?.Trim().ToLowerInvariant();
        if (platform is not ("ios" or "android")) errors.Add("platform", "Use ios or android.");
        if (errors.Any) return errors.ToResult();

        var now = clock.GetUtcNow();
        var me = caller.Info.UserId!.Value;
        var audiences = new[] { NotificationEndpoints.PlannerAudience, NotificationEndpoints.StockAudience }
            .Where(caller.Has)
            .Select(p => caller.SitesFor(p) is { } sites ? new DeviceAudience(p, false, sites.ToList()) : new DeviceAudience(p, true, []))
            .ToList();
        for (var attempt = 0; ; attempt++)
        {
            var device = await db.Devices.FirstOrDefaultAsync(d => d.Token == token, ct);
            if (device is null) db.Devices.Add(device = PushDevice.Register(caller.TenantId, token!, me, platform!, audiences, now));
            else device.Refresh(me, platform!, audiences, now);
            try
            {
                await db.SaveChangesAsync(ct);
                return TypedResults.Ok(new DeviceResponse(device.Token, device.Platform, device.RegisteredAt, device.RefreshedAt));
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                db.ChangeTracker.Clear(); // registered twice at the same moment (app start and sign-in): try once more
            }
        }
    }

    internal static async Task<IResult> Remove(string token, ClientCaller caller, NotificationsDbContext db, CancellationToken ct)
    {
        if (NotAPerson(caller) is { } refused) return refused;
        var me = caller.Info.UserId!.Value;
        await db.Devices.Where(d => d.Token == token && d.UserId == me).ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
    }
}
