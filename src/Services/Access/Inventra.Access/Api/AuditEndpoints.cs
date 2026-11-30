using Inventra.Access.Data;
using Inventra.Access.Domain;
using Inventra.BuildingBlocks.Http;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Access.Api;

/// <summary>
/// The audit explorer: the company's audit log (every service writes to it), filtered, paged and exported.
/// Needs "View the audit log".
/// </summary>
public static class AuditEndpoints
{
    public static RouteGroupBuilder MapAuditEndpoints(this RouteGroupBuilder app)
    {
        app.MapGet("/audit", ListAudit).WithTags("Audit").Produces<List<AuditEntryResponse>>().ProducesValidationProblem().RequirePermission(Permissions.AuditView)
            .WithSummary("The company's audit log, newest first. Page with before (the last entry id you have) and take (up to 200). " +
                "Filters: actor (name, contains), actorKind (user, support, platform, system, api_key), action (prefix, e.g. asset., workorder., stock., purchase.), " +
                "subjectType (asset, user, role, part, store…), subjectId, supportPassId, supportOnly=true, from and to (dates, YYYY-MM-DD; to is included).");
        app.MapGet("/audit/export.csv", ExportAudit).WithTags("Audit").Produces(200, contentType: "text/csv").ProducesValidationProblem().ProducesProblem(409)
            .RequirePermission(Permissions.AuditView)
            .WithSummary("The same filters as GET /audit, as a CSV file (up to 100,000 entries).");
        return app;
    }

    private static IQueryable<AuditEntry>? Filter(AccessDbContext db, string? actor, string? actorKind, string? action, string? subjectType, Guid? subjectId,
        Guid? supportPassId, bool? supportOnly, DateOnly? from, DateOnly? to, FieldErrors errors)
    {
        var query = db.AuditEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(actor))
        {
            var term = $"%{actor.Trim()}%";
            query = query.Where(a => EF.Functions.ILike(a.ActorName, term));
        }

        if (!string.IsNullOrWhiteSpace(actorKind))
        {
            if (!Enum.TryParse<ActorKind>(actorKind.Replace("_", ""), true, out var kind) || int.TryParse(actorKind, out _))
                errors.Add("actorKind", "Use user, support, platform, system or api_key.");
            else query = query.Where(a => a.ActorKind == kind);
        }

        if (!string.IsNullOrWhiteSpace(action))
        {
            var prefix = action.Trim();
            query = query.Where(a => a.Action.StartsWith(prefix));
        }

        if (!string.IsNullOrWhiteSpace(subjectType)) query = query.Where(a => a.TargetType == subjectType.Trim());
        if (subjectId is { } subject) query = query.Where(a => a.TargetId == subject);
        if (supportPassId is { } pass) query = query.Where(a => a.SupportPassId == pass);
        if (supportOnly == true) query = query.Where(a => a.SupportPassId != null);
        if (from is { } f && to is { } t && t < f) errors.Add("to", "The end date must be on or after the start date.");
        if (from is { } start)
        {
            var since = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            query = query.Where(a => a.At >= since);
        }

        if (to is { } end)
        {
            var until = new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            query = query.Where(a => a.At < until);
        }

        return errors.Any ? null : query;
    }

    internal static async Task<IResult> ListAudit(AccessDbContext db, int? take, long? before, string? actor, string? actorKind, string? action, string? subjectType,
        Guid? subjectId, Guid? supportPassId, bool? supportOnly, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (Filter(db, actor, actorKind, action, subjectType, subjectId, supportPassId, supportOnly, from, to, errors) is not { } query) return errors.ToResult();
        if (before is { } b) query = query.Where(a => a.Id < b);
        var rows = await query.OrderByDescending(a => a.Id).Take(Math.Clamp(take ?? 50, 1, 200)).ToListAsync(ct);
        return TypedResults.Ok(rows.Select(AuditEntryResponse.From).ToList());
    }

    private static readonly ExportColumn<AuditEntry>[] Columns =
    [
        new("At (UTC)", a => a.At),
        new("Actor", a => a.ActorName),
        new("Actor kind", a => a.ActorKind),
        new("Action", a => a.Action),
        new("Subject type", a => a.TargetType),
        new("Subject id", a => a.TargetId),
        new("Details", a => a.Details),
        new("Support pass", a => a.SupportPassId),
    ];

    internal static async Task<IResult> ExportAudit(AccessDbContext db, TimeProvider clock, string? actor, string? actorKind, string? action,
        string? subjectType, Guid? subjectId, Guid? supportPassId, bool? supportOnly, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (Filter(db, actor, actorKind, action, subjectType, subjectId, supportPassId, supportOnly, from, to, errors) is not { } query) return errors.ToResult();
        var count = await query.CountAsync(ct);
        if (count > Exports.MaxRows) return Exports.TooBig(count);
        var rows = await query.OrderByDescending(a => a.Id).ToListAsync(ct);
        return Exports.File("csv", $"audit-{clock.GetUtcNow():yyyy-MM-dd}", Columns, rows);
    }
}
