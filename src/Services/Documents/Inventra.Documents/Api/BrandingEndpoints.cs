using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Http;
using Inventra.Contracts.Documents;
using Inventra.Documents.Data;
using Inventra.Documents.Domain;
using Inventra.Documents.Storage;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Inventra.Documents.Api;

/// <summary>Url: a signed link to the picture, usable in an img tag without a token until ExpiresAt (1 hour). Revision goes up with each upload.</summary>
public sealed record LogoResponse(string Url, DateTimeOffset ExpiresAt, string ContentType, long SizeBytes, int Revision, DateTimeOffset UploadedAt, string UploadedByName);

/// <summary>
/// The company logo for the client apps. Everyone in the company can see it; only the Owner changes it.
/// Access is told (BrandingLogoChanged), so GET /me says whether there is one.
/// </summary>
public static class BrandingEndpoints
{
    private static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(1);
    private const string OwnerOnly = "Only your company's Owner can change the logo. Ask them to do it.";

    public static RouteGroupBuilder MapBrandingEndpoints(this RouteGroupBuilder app)
    {
        var logo = app.MapGroup("/branding/logo").WithTags("Branding");
        logo.MapGet("/", Get).Produces<LogoResponse>().ProducesProblem(404).WithSummary("A link to the company logo, or 404 when there isn't one.");
        logo.MapPut("/", Upload).DisableAntiforgery().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(BrandingLogo.MaxBytes + 64 * 1024))
            .Produces<LogoResponse>().ProducesValidationProblem().ProducesProblem(403)
            .WithSummary("Uploads (or replaces) the logo: multipart field \"file\", PNG, JPEG or WebP, up to 1 MB. Owner only.");
        logo.MapDelete("/", Delete).Produces(204).ProducesProblem(403).ProducesProblem(404).WithSummary("Removes the logo. Owner only.");
        return app;
    }

    private static IResult NoLogo() => Problems.NotFound("Your company has no logo yet. The Owner can upload one in Settings > Company.");

    private static async Task<LogoResponse> ResponseAsync(BrandingLogo logo, IFileStore store, TimeProvider clock, CancellationToken ct)
    {
        var url = await store.DownloadLinkAsync(logo.BlobName, null, LinkLifetime, ct);
        return new LogoResponse(url.ToString(), clock.GetUtcNow().Add(LinkLifetime), logo.ContentType, logo.SizeBytes, logo.Revision, logo.UploadedAt, logo.UploadedByName);
    }

    internal static async Task<IResult> Get(DocumentsDbContext db, IFileStore store, TimeProvider clock, CancellationToken ct)
    {
        var logo = await db.Logos.AsNoTracking().SingleOrDefaultAsync(ct);
        return logo is { HasLogo: true } ? TypedResults.Ok(await ResponseAsync(logo, store, clock, ct)) : NoLogo();
    }

    internal static async Task<IResult> Upload(IFormFile? file, ClientCaller caller, DocumentsDbContext db, IDbContextOutbox<DocumentsDbContext> outbox, IFileStore store,
        TimeProvider clock, CancellationToken ct)
    {
        if (!caller.IsOwner) return Problems.Forbidden(OwnerOnly);
        if (file is null || file.Length == 0) return new FieldErrors().Add("file", "Choose an image file for the logo.").ToResult();

        var head = new byte[16];
        await using (var peek = file.OpenReadStream())
        {
            _ = await peek.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        }

        var contentType = FileKinds.Detect(head);
        if (BrandingLogo.Problem(contentType, file.Length) is { } problem) return new FieldErrors().Add("file", problem).ToResult();

        var now = clock.GetUtcNow();
        var logo = await db.Logos.SingleOrDefaultAsync(ct);
        if (logo is null) db.Logos.Add(logo = BrandingLogo.Create(caller.TenantId));
        var old = logo.Replace(contentType!, file.Length, caller.ActorName, now);
        await using (var content = file.OpenReadStream())
        {
            await store.SaveAsync(logo.BlobName, content, contentType!, ct);
        }

        await outbox.PublishAsync(new BrandingLogoChanged(caller.TenantId, logo.Revision, now));
        await outbox.PublishAsync(caller.Activity(DocumentEndpoints.Service, old is null ? "branding.logo_uploaded" : "branding.logo_replaced", null, null,
            $"{(old is null ? "Uploaded" : "Replaced")} the company logo ({file.Length / 1024.0:N0} KB {contentType}).", now));
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (DbUpdateException)
        {
            await store.DeleteAsync(logo.BlobName, CancellationToken.None); // don't leave an orphaned file behind
            return Problems.Conflict("Someone else changed the logo at the same moment. Reload the page and try again.");
        }

        if (old is not null) await store.DeleteAsync(old, CancellationToken.None);
        return TypedResults.Ok(await ResponseAsync(logo, store, clock, ct));
    }

    internal static async Task<IResult> Delete(ClientCaller caller, DocumentsDbContext db, IDbContextOutbox<DocumentsDbContext> outbox, IFileStore store, TimeProvider clock,
        CancellationToken ct)
    {
        if (!caller.IsOwner) return Problems.Forbidden(OwnerOnly);
        var logo = await db.Logos.SingleOrDefaultAsync(ct);
        if (logo is not { HasLogo: true }) return NoLogo();
        var now = clock.GetUtcNow();
        var old = logo.Remove(caller.ActorName, now);
        await outbox.PublishAsync(new BrandingLogoChanged(caller.TenantId, null, now));
        await outbox.PublishAsync(caller.Activity(DocumentEndpoints.Service, "branding.logo_removed", null, null, "Removed the company logo.", now));
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Problems.Conflict("Someone else changed the logo at the same moment. Reload the page and try again.");
        }

        await store.DeleteAsync(old, CancellationToken.None);
        return TypedResults.NoContent();
    }
}
