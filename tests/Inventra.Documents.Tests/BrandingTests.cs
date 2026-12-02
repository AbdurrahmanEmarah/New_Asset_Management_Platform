using System.Net;
using System.Net.Http.Headers;
using Inventra.Contracts.Documents;
using Inventra.Contracts.Shared;
using Inventra.Documents.Api;
using Inventra.Testing;
using static Inventra.Testing.ServiceApi<Program>;

namespace Inventra.Documents.Tests;

public sealed class BrandingTests(DocumentsApi api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. new byte[500]];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[500]];

    private static MultipartFormDataContent File(byte[] bytes, string name)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent { { content, "file", name } };
    }

    [Fact]
    public async Task The_owner_uploads_replaces_and_removes_the_logo()
    {
        var client = await api.ClientAsync();
        var owner = api.Client(TestUser.Member(client, "Olga Owner", "owner"));
        var member = api.Client(TestUser.Member(client, "Max Member", "assets.read"));

        Assert.StartsWith("Your company has no logo yet", await Problem(await member.GetAsync("/branding/logo", Ct), HttpStatusCode.NotFound));
        Assert.StartsWith("Only your company's Owner", await Problem(await member.PutAsync("/branding/logo", File(Png, "logo.png"), Ct), HttpStatusCode.Forbidden));
        var svg = await FieldErrors(await owner.PutAsync("/branding/logo", File("<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray(), "logo.svg"), Ct));
        Assert.Equal("Upload the logo as a PNG, JPEG or WebP image (SVG isn't accepted).", svg["file"][0]);
        var big = await FieldErrors(await owner.PutAsync("/branding/logo", File([.. Png, .. new byte[1024 * 1024]], "big.png"), Ct));
        Assert.StartsWith("This image is 1,025 KB. Upload a logo of 1 MB or less", big["file"][0]);

        var first = await Read<LogoResponse>(await owner.PutAsync("/branding/logo", File(Png, "logo.png"), Ct));
        Assert.Equal(("image/png", 1, "Olga Owner"), (first.ContentType, first.Revision, first.UploadedByName));
        Assert.Equal(1, (await api.Events.WaitForAsync<BrandingLogoChanged>(e => e.ClientId == client)).Version);
        var blob = new Uri(first.Url).Host + new Uri(first.Url).AbsolutePath;
        Assert.DoesNotContain("file=", first.Url); // shown inline, not downloaded
        Assert.Equal(first.Revision, (await Read<LogoResponse>(await member.GetAsync("/branding/logo", Ct))).Revision);

        var second = await Read<LogoResponse>(await owner.PutAsync("/branding/logo", File(Jpeg, "logo.jpg"), Ct));
        Assert.Equal(("image/jpeg", 2), (second.ContentType, second.Revision));
        await api.Events.WaitForAsync<BrandingLogoChanged>(e => e.ClientId == client && e.Version == 2);
        Assert.Single(api.Files.Blobs.Keys, k => k.StartsWith($"{client:N}/branding/")); // the old picture is gone

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync("/branding/logo", Ct)).StatusCode);
        await api.Events.WaitForAsync<BrandingLogoChanged>(e => e.ClientId == client && e.Version == null);
        Assert.DoesNotContain(api.Files.Blobs.Keys, k => k.StartsWith($"{client:N}/branding/"));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.DeleteAsync("/branding/logo", Ct)).StatusCode);

        var third = await Read<LogoResponse>(await owner.PutAsync("/branding/logo", File(Png, "logo.png"), Ct));
        Assert.Equal(3, third.Revision); // a new revision, so the apps don't show a cached picture
        Assert.NotEqual(blob, new Uri(third.Url).Host + new Uri(third.Url).AbsolutePath);
    }
}
