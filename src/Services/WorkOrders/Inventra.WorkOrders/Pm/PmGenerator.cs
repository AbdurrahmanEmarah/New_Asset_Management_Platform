using Inventra.BuildingBlocks.Data;
using Inventra.Contracts.Access;
using Inventra.Contracts.Shared;
using Inventra.Contracts.WorkOrders;
using Inventra.WorkOrders.Api;
using Inventra.WorkOrders.Data;
using Inventra.WorkOrders.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Inventra.WorkOrders.Pm;

/// <summary>
/// Raises work orders from a client's PM schedules. Safe to run any number of times, at once or in a row:
/// runs for the same client wait for each other (an advisory lock), a schedule never has two open work
/// orders for one asset (checked here and enforced by a unique index), and a calendar schedule's due
/// date moves on as soon as it raises one.
/// </summary>
public sealed class PmGenerator(WorkOrdersDbContext db, IDbContextOutbox<WorkOrdersDbContext> outbox, ITenantContext tenant, TimeProvider clock)
{
    public const string ActorName = "Planned maintenance";

    public async Task<PmRunResponse> RunAsync(Guid clientId, CancellationToken ct)
    {
        await tenant.UseAsync(clientId, ct);
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var raised = new List<string>();
        var skipped = 0;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"pm:" + clientId}, 0))", ct);

        var schedules = await db.Schedules.Where(s => s.Active).OrderBy(s => s.CreatedAt).ToListAsync(ct);
        foreach (var schedule in schedules)
        {
            if (!schedule.IsMeter && !schedule.IsDueForCalendar(today)) continue;
            var targets = await TargetsAsync(schedule, ct);
            var open = await db.WorkOrders.Where(w => w.ScheduleId == schedule.Id && WorkOrder.OpenStatuses.Contains(w.Status))
                .Select(w => w.AssetId).ToListAsync(ct);

            foreach (var asset in targets)
            {
                if (schedule.IsMeter)
                {
                    var latest = await db.Readings.Where(r => r.AssetId == asset.AssetId && r.Unit == schedule.MeterUnit)
                        .OrderByDescending(r => r.At).ThenByDescending(r => r.Id).FirstOrDefaultAsync(ct);
                    if (latest is null) continue;
                    var baseline = await db.Baselines.FirstOrDefaultAsync(b => b.ScheduleId == schedule.Id && b.AssetId == asset.AssetId, ct);
                    if (!schedule.IsDueForMeter(latest.Value, baseline?.Reading)) continue;
                    if (open.Contains(asset.AssetId)) { skipped++; continue; }
                    if (baseline is null) db.Baselines.Add(MeterBaseline.Create(clientId, schedule.Id, asset.AssetId, latest.Value));
                    else baseline.Move(latest.Value);
                    raised.Add(await RaiseAsync(schedule, asset, null, $"Meter reached {latest.Value} {schedule.MeterUnit}.", now, ct));
                }
                else
                {
                    if (open.Contains(asset.AssetId)) { skipped++; continue; }
                    raised.Add(await RaiseAsync(schedule, asset, schedule.NextDueOn, $"Due {schedule.NextDueOn:yyyy-MM-dd}.", now, ct));
                }
            }

            if (!schedule.IsMeter) schedule.AdvanceDueDate(today);
        }

        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return new PmRunResponse(raised.Count, skipped, raised);
    }

    /// <summary>The live assets a schedule covers: its one asset, or every asset of the type at the site.</summary>
    private Task<List<AssetCopy>> TargetsAsync(PmSchedule s, CancellationToken ct) => s.AssetId is { } id
        ? db.Assets.Where(a => a.AssetId == id && !a.Retired).ToListAsync(ct)
        : db.Assets.Where(a => a.TypeId == s.AssetTypeId && a.SiteId == s.SiteId && !a.Retired).OrderBy(a => a.Tag).ToListAsync(ct);

    private async Task<string> RaiseAsync(PmSchedule s, AssetCopy asset, DateOnly? dueOn, string why, DateTimeOffset now, CancellationToken ct)
    {
        var number = await db.TakeNumberAsync(s.TenantId, ct);
        var w = WorkOrder.Raise(s.TenantId, number, asset.AssetId, asset.SiteId, s.Title, s.Description, s.Priority, dueOn,
            null, ActorName, s.Checklist.Select(c => (c.Text, c.Unit)), s.Id, s.AutoApprove, now);
        db.WorkOrders.Add(w);
        await outbox.PublishAsync(new ClientActivityRecorded(s.TenantId, "workorders", "pm-generator", ActorName, "system", "workorder.pm_raised",
            "asset", asset.AssetId, $"Raised {w.Number} on {asset.Tag} from the schedule \"{s.Title}\". {why}", null, now));
        await outbox.PublishAsync(WorkOrderEndpoints.StatusEvent(w, "", ActorName, null, false, now, asset.Tag));
        return number;
    }
}

/// <summary>
/// Runs the PM generator and the overdue scan for every client with schedules or work orders, once an hour (PmGenerator:IntervalMinutes),
/// one client at a time, each in its own scope. A failure for one client is logged and doesn't stop the others.
/// </summary>
public sealed class PmGeneratorService(IServiceScopeFactory scopes, IConfiguration config, ILogger<PmGeneratorService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var minutes = config.GetValue("PmGenerator:IntervalMinutes", 60);
        if (minutes <= 0) return; // switched off (tests run the generator directly)
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));
        do
        {
            await RunAllAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunAllAsync(CancellationToken ct)
    {
        List<Guid> clients;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<WorkOrdersDbContext>();
            clients = await db.PmClients.Select(c => c.ClientId).ToListAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "The PM generator couldn't list the clients with schedules. It tries again at the next run.");
            return;
        }

        foreach (var client in clients)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<PmGenerator>().RunAsync(client, ct);
                if (result.Raised > 0) log.LogInformation("PM generator raised {Count} work orders for client {ClientId}.", result.Raised, client);
                await using var overdueScope = scopes.CreateAsyncScope(); // its own scope: a scope acts for one client and one unit of work
                var overdue = await overdueScope.ServiceProvider.GetRequiredService<OverdueScanner>().RunAsync(client, ct);
                if (overdue > 0) log.LogInformation("Announced {Count} overdue work orders for client {ClientId}.", overdue, client);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "The PM generator failed for client {ClientId}. It tries again at the next run.", client);
            }
        }
    }
}
