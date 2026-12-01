using Inventra.BuildingBlocks.Auth;
using Inventra.BuildingBlocks.Http;
using Inventra.Tenancy.Data;
using Inventra.Tenancy.Domain;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Tenancy.Api;

/// <summary>Level: info or warn. ClientIds: the clients who see it (empty or missing: every client). EndsAt: optional.</summary>
public sealed record AnnouncementRequest(string? Title, string? Message, string? Level, IReadOnlyList<Guid>? ClientIds, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt);

public sealed record AnnouncementClient(Guid Id, string Name);

/// <summary>State: scheduled, live or ended. Clients: who sees it (empty: every client).</summary>
public sealed record AnnouncementResponse(
    Guid Id, string Title, string Message, string Level, IReadOnlyList<AnnouncementClient> Clients, DateTimeOffset StartsAt, DateTimeOffset? EndsAt,
    string State, DateTimeOffset CreatedAt, string CreatedByName, DateTimeOffset? UpdatedAt, string? UpdatedByName);

/// <summary>A banner for the client apps. Level: info or warn.</summary>
public sealed record CurrentAnnouncement(Guid Id, string Title, string Message, string Level, DateTimeOffset StartsAt, DateTimeOffset? EndsAt);

/// <summary>
/// Banners in the client apps. Platform staff can read them; only the platform owner creates, changes and
/// deletes them (audited). Client users read the ones live for their company from /announcements/current.
/// </summary>
public static class AnnouncementEndpoints
{
    public static IEndpointRouteBuilder MapAnnouncementEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/announcements").WithTags("Announcements");
        group.MapGet("/current", Current).RequireAuthorization().Produces<List<CurrentAnnouncement>>()
            .WithSummary("The banners live now for the caller's company, warnings first. Platform staff pass clientId to see a client's.");

        var staff = group.MapGroup("/").RequireAuthorization(PlatformPolicies.Read);
        staff.MapGet("/", List).Produces<List<AnnouncementResponse>>().WithSummary("Every announcement: live and scheduled first, then ended.");
        staff.MapPost("/", Create).RequireAuthorization(PlatformPolicies.ManageClients)
            .Produces<AnnouncementResponse>(201).ProducesValidationProblem();
        staff.MapPut("/{id:guid}", Update).RequireAuthorization(PlatformPolicies.ManageClients)
            .Produces<AnnouncementResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        staff.MapDelete("/{id:guid}", Delete).RequireAuthorization(PlatformPolicies.ManageClients)
            .Produces(204).ProducesProblem(404).WithSummary("Removes the banner at once, whatever its state.");
        return app;
    }

    private static IResult NotFound() => Problems.NotFound("No announcement has this id. Reload the list.");

    internal static async Task<IResult> Current(ICurrentUser user, Guid? clientId, TenancyDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var client = user.IsPlatform ? clientId : user.TenantId;
        var now = clock.GetUtcNow();
        var live = await db.Announcements.AsNoTracking()
            .Where(a => a.StartsAt <= now && (a.EndsAt == null || a.EndsAt > now))
            .Where(a => a.ClientIds.Count == 0 || (client != null && a.ClientIds.Contains(client.Value)))
            .OrderByDescending(a => a.Level).ThenByDescending(a => a.StartsAt)
            .ToListAsync(ct);
        return TypedResults.Ok(live.Select(a => new CurrentAnnouncement(a.Id, a.Title, a.Message, LevelName(a.Level), a.StartsAt, a.EndsAt)).ToList());
    }

    internal static async Task<IResult> List(TenancyDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var all = await db.Announcements.AsNoTracking().OrderByDescending(a => a.StartsAt).ToListAsync(ct);
        var names = await NamesAsync(db, all.SelectMany(a => a.ClientIds), ct);
        return TypedResults.Ok(all.OrderBy(a => a.State(now) == "ended").ThenByDescending(a => a.StartsAt).Select(a => Response(a, names, now)).ToList());
    }

    internal static async Task<IResult> Create(AnnouncementRequest request, TenancyDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (level, starts, names, errors) = await ValidateAsync(request, db, now, ct);
        if (errors.Any) return errors.ToResult();

        var announcement = Announcement.Create(request.Title!, request.Message!, level, request.ClientIds ?? [], starts, request.EndsAt, user.Name, now);
        db.Announcements.Add(announcement);
        db.AuditEntries.Add(PlatformAuditEntry.For(user.Id, user.Name, AuditActions.AnnouncementCreated, null, Describe(announcement, names), now));
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/announcements/{announcement.Id}", Response(announcement, names, now));
    }

    internal static async Task<IResult> Update(Guid id, AnnouncementRequest request, TenancyDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var announcement = await db.Announcements.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (announcement is null) return NotFound();
        if (announcement.CannotEditReason(now) is { } why) return Problems.Conflict(why);
        var (level, starts, names, errors) = await ValidateAsync(request, db, now, ct, announcement.StartsAt);
        if (errors.Any) return errors.ToResult();

        announcement.Update(request.Title!, request.Message!, level, request.ClientIds ?? [], starts, request.EndsAt, user.Name, now);
        db.AuditEntries.Add(PlatformAuditEntry.For(user.Id, user.Name, AuditActions.AnnouncementChanged, null, Describe(announcement, names), now));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Problems.Conflict("Someone else changed this announcement a moment ago. Reload it and make your change again.");
        }

        return TypedResults.Ok(Response(announcement, names, now));
    }

    internal static async Task<IResult> Delete(Guid id, TenancyDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var announcement = await db.Announcements.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (announcement is null) return NotFound();
        db.Announcements.Remove(announcement);
        db.AuditEntries.Add(PlatformAuditEntry.For(user.Id, user.Name, AuditActions.AnnouncementDeleted, null,
            $"Deleted the announcement \"{announcement.Title}\" ({announcement.State(now)}).", now));
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<(AnnouncementLevel Level, DateTimeOffset StartsAt, Dictionary<Guid, string> Names, FieldErrors Errors)> ValidateAsync(
        AnnouncementRequest request, TenancyDbContext db, DateTimeOffset now, CancellationToken ct, DateTimeOffset? currentStart = null)
    {
        var errors = new FieldErrors()
            .Require("title", request.Title, "Title")
            .Require("message", request.Message, "Message");
        if (request.Title?.Trim().Length > Announcement.TitleMax) errors.Add("title", $"Use {Announcement.TitleMax} characters or fewer.");
        if (request.Message?.Trim().Length > Announcement.MessageMax) errors.Add("message", $"Use {Announcement.MessageMax} characters or fewer.");
        var level = AnnouncementLevel.Info;
        if (request.Level is not null && !Enum.TryParse(request.Level, ignoreCase: true, out level) || !Enum.IsDefined(level))
            errors.Add("level", "Choose info or warn.");
        var starts = request.StartsAt ?? currentStart ?? now;
        if (request.EndsAt is { } end && end <= starts) errors.Add("endsAt", "Choose an end after the start, or leave it empty to keep the banner up until you delete it.");
        else if (request.EndsAt is { } past && past <= now) errors.Add("endsAt", "Choose an end in the future, or delete the announcement to take it down now.");

        var ids = (request.ClientIds ?? []).Distinct().ToList();
        var names = await NamesAsync(db, ids, ct);
        if (ids.Any(id => !names.ContainsKey(id))) errors.Add("clientIds", "One of the chosen clients doesn't exist any more. Reload the client list and choose again.");
        return (level, starts, names, errors);
    }

    private static async Task<Dictionary<Guid, string>> NamesAsync(TenancyDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : await db.Clients.AsNoTracking().Where(c => list.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
    }

    private static string Describe(Announcement a, Dictionary<Guid, string> names) =>
        $"\"{a.Title}\" ({LevelName(a.Level)}) for {(a.ClientIds.Count == 0 ? "every client" : string.Join(", ", a.ClientIds.Select(id => names.GetValueOrDefault(id, id.ToString()))))}, " +
        $"from {a.StartsAt:u}{(a.EndsAt is { } e ? $" to {e:u}" : " until deleted")}.";

    private static string LevelName(AnnouncementLevel level) => level == AnnouncementLevel.Warn ? "warn" : "info";

    private static AnnouncementResponse Response(Announcement a, Dictionary<Guid, string> names, DateTimeOffset now) => new(
        a.Id, a.Title, a.Message, LevelName(a.Level), a.ClientIds.Select(id => new AnnouncementClient(id, names.GetValueOrDefault(id, "(deleted client)"))).ToList(),
        a.StartsAt, a.EndsAt, a.State(now), a.CreatedAt, a.CreatedByName, a.UpdatedAt, a.UpdatedByName);
}
