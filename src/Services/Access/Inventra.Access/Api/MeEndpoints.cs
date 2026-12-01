using Inventra.Access.Data;
using Inventra.Access.Domain;
using Inventra.BuildingBlocks.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Inventra.Access.Api;

public static class MeEndpoints
{
    public static RouteGroupBuilder MapMeEndpoints(this RouteGroupBuilder app)
    {
        app.MapGet("/me", GetMe).WithTags("Me").WithSummary("The signed-in person, their company and what they may do. Call it after sign-in.");
        app.MapPut("/me/preferences", SetPreferences).WithTags("Me").Produces<MeResponse>().ProducesValidationProblem().ProducesProblem(409).WithSummary("Saves the person's theme: system, light or dark.");
        app.MapGet("/branding", (Caller caller) => TypedResults.Ok(BrandingResponse.From(caller.Client))).WithTags("Branding").Produces<BrandingResponse>()
            .WithSummary("The company's display name, default theme and logo.");
        app.MapPut("/branding", SetBranding).WithTags("Branding").Produces<BrandingResponse>().ProducesValidationProblem().ProducesProblem(403)
            .WithSummary("Changes the display name and default theme. Owner only; the logo is uploaded to Documents (PUT /api/documents/branding/logo).");
        app.MapGet("/permissions", GetCatalog).WithTags("Roles").WithSummary("The permission catalog, grouped by area.");
        return app;
    }

    internal static Ok<MeResponse> GetMe(Caller caller) => TypedResults.Ok(ToMe(caller));

    internal static MeResponse ToMe(Caller caller) => new(
        caller.User?.Id,
        caller.User is { } u ? UserViews.DisplayName(u) : caller.ActorName,
        caller.User?.Email,
        caller.User?.Theme ?? ThemePreference.System,
        new CompanyRef(caller.Client.TenantId, caller.Client.Name, caller.Client.Slug),
        caller.IsOwner,
        caller.IsOwner ? Permissions.All : caller.Permissions.Order(StringComparer.Ordinal).ToList(),
        caller.Grants.Select(MeRole.From).ToList(),
        caller.Pass is { } p ? new SupportSessionResponse(p.Id, p.Access, p.ExpiresAt) : null,
        BrandingResponse.From(caller.Client));

    internal static async Task<IResult> SetPreferences(PreferencesRequest request, Caller caller, AccessDbContext db, CancellationToken ct)
    {
        if (caller.User is not { } user)
            return Problems.Conflict("A support session has no profile, so there are no preferences to save.");

        ThemePreference? theme = request.Theme?.Trim().ToLowerInvariant() switch
        {
            "system" => ThemePreference.System,
            "light" => ThemePreference.Light,
            "dark" => ThemePreference.Dark,
            _ => null,
        };
        if (theme is null) return new FieldErrors().Add("theme", "Choose system, light or dark.").ToResult();

        user.SetTheme(theme.Value);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToMe(caller));
    }

    internal static async Task<IResult> SetBranding(BrandingRequest request, Caller caller, AccessDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!caller.IsOwner) return Problems.Forbidden("Only your company's Owner can change the company name shown and the default theme. Ask them to do it.");
        var errors = new FieldErrors();
        if (request.DisplayName?.Trim().Length > ClientAccount.DisplayNameMax)
            errors.Add("displayName", $"Use {ClientAccount.DisplayNameMax} characters or fewer, or leave it empty to show {caller.Client.Name}.");
        var theme = ParseTheme(request.DefaultTheme);
        if (theme is null) errors.Add("defaultTheme", "Choose system, light or dark.");
        if (errors.Any) return errors.ToResult();

        var client = await db.Clients.SingleAsync(ct); // the caller's copy isn't tracked
        var before = BrandingResponse.From(client);
        client.SetBranding(request.DisplayName, theme!.Value);
        db.AuditEntries.Add(caller.Audit(AccessAuditActions.BrandingChanged, null, null,
            $"Set the name shown to \"{client.DisplayName ?? client.Name}\" (was \"{before.DisplayName}\") and the default theme to {Name(client.DefaultTheme)} (was {Name(before.DefaultTheme)}).",
            clock.GetUtcNow()));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Problems.Conflict("Someone else changed your company's settings a moment ago. Reload the page and try again.");
        }

        return TypedResults.Ok(BrandingResponse.From(client));
    }

    private static string Name(ThemePreference t) => t.ToString().ToLowerInvariant();

    private static ThemePreference? ParseTheme(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "system" => ThemePreference.System,
        "light" => ThemePreference.Light,
        "dark" => ThemePreference.Dark,
        _ => null,
    };

    internal static Ok<List<PermissionAreaResponse>> GetCatalog() => TypedResults.Ok(Permissions.Catalog
        .Select(a => new PermissionAreaResponse(a.Key, a.Title, a.Permissions.Select(p => new PermissionResponse(p.Key, p.Label)).ToList()))
        .ToList());
}
