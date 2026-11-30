using Inventra.Access.Data;
using Inventra.Access.Domain;
using Inventra.BuildingBlocks.Http;
using Inventra.Contracts.Access;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Access.Api;

/// <summary>
/// For other client services (Catalog, Assets, Documents): who the caller is, with the caller's own
/// token and support pass. The tenant gate has already refused anyone who may not act, with its reason.
/// </summary>
public static class CallerEndpoints
{
    public const string Path = "/internal/caller";
    public const string PeoplePath = "/internal/people";

    public static RouteGroupBuilder MapCallerEndpoints(this RouteGroupBuilder app)
    {
        app.MapGet(Path, (Caller caller) => TypedResults.Ok(ToInfo(caller))).WithTags("Internal")
            .WithSummary("Who the caller is inside their company: permissions, site scope and support pass. Used by other services.");
        app.MapGet(PeoplePath, People).WithTags("Internal").Produces<List<PersonInfo>>().ProducesValidationProblem()
            .WithSummary("Active people whose roles grant this permission at this site (no siteId: at every site). Used by Work Orders to choose assignees; needs \"Assign technicians\" or \"Invite and manage users\".");
        return app;
    }

    internal static async Task<IResult> People(string? permission, Guid? siteId, Caller caller, AccessDbContext db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(permission) || !Domain.Permissions.Exists(permission))
            return new FieldErrors().Add("permission", "Name a permission from the catalog, e.g. workorders.complete.").ToResult();
        if (!caller.Has(Domain.Permissions.WorkOrdersAssign) && !caller.Has(Domain.Permissions.UsersManage))
            return Problems.Forbidden($"You need the \"{Domain.Permissions.LabelOf(Domain.Permissions.WorkOrdersAssign)}\" permission to see who can be given work. Ask your company's Owner or an Admin.");

        var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, ct);
        var users = await db.Users.AsNoTracking().Include(u => u.Roles).Where(u => u.Status == UserStatus.Active).ToListAsync(ct);
        return TypedResults.Ok(users
            .Where(u => u.Roles.Any(a => roles.TryGetValue(a.RoleId, out var r)
                && r.EffectivePermissions.Contains(permission)
                && (r.IsOwner || a.SiteIds.Count == 0 || (siteId is { } s && a.SiteIds.Contains(s)))))
            .Select(u => new PersonInfo(u.Id, UserViews.DisplayName(u), u.Email))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList());
    }

    internal static CallerInfo ToInfo(Caller caller) => new(
        caller.TenantId,
        caller.Client.Name,
        caller.ActorId,
        caller.ActorName,
        caller.Pass is null ? "user" : "support",
        caller.User?.Id,
        caller.IsOwner,
        caller.IsOwner || caller.Pass is not null ? Domain.Permissions.All : caller.Permissions.Order(StringComparer.Ordinal).ToList(),
        caller.Grants.Select(g => new CallerGrant(g.Permissions, g.SiteIds)).ToList(),
        caller.Pass?.Id,
        ReadOnly: caller.Pass is { Access: Domain.SupportAccess.Read });
}
