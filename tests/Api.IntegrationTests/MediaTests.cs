using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class MediaTests(ApiFixture fixture)
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D];
    private static readonly byte[] Mp4 = [0, 0, 0, 0x18, .. "ftypisom"u8, 0, 0, 0, 0];
    private static readonly byte[] Html = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");
    private static readonly byte[] Svg = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'></svg>");

    [Fact]
    public async Task Images_and_videos_are_stored_under_a_generated_name()
    {
        var before = fixture.Cloudinary.UploadedFileNames.Count;

        var status = await UploadAsync([("victim.png", Png), ("movie.png", Mp4)], ["2", "0"], ["0", "1"]);

        Assert.Equal(HttpStatusCode.OK, status);
        var names = fixture.Cloudinary.UploadedFileNames.Skip(before).ToList();
        Assert.Equal(2, names.Count);
        Assert.Matches("^[0-9a-f]{32}\\.png$", names[0]);
        Assert.Matches("^[0-9a-f]{32}\\.mp4$", names[1]);
    }

    [Fact]
    public async Task Resource_type_can_be_left_out()
    {
        Assert.Equal(HttpStatusCode.OK, await UploadAsync([("a.png", Png)], ["0"], []));
    }

    [Theory]
    [InlineData("html", "0", "0")]
    [InlineData("svg", "0", "0")]
    [InlineData("empty", "0", "0")]
    [InlineData("too large", "0", "0")]
    [InlineData("mp4", "0", "0")] // a video sent as an image
    [InlineData("png", "3", "0")] // the folder of the old OTP codes
    [InlineData("png", "99", "0")]
    [InlineData("png", "0", "99")]
    public async Task Other_uploads_are_rejected(string kind, string type, string resourceType)
    {
        var content = kind switch
        {
            "html" => Html,
            "svg" => Svg,
            "empty" => [],
            "too large" => [.. Png, .. new byte[10 * 1024 * 1024]],
            "mp4" => Mp4,
            _ => Png
        };
        var before = fixture.Cloudinary.UploadedFileNames.Count;

        // The valid file next to it must not be uploaded either
        var status = await UploadAsync([("ok.png", Png), ("a.png", content)], ["0", type], ["0", resourceType]);

        Assert.True((int)status is 400 or 422, $"{kind}: {status}");
        Assert.Equal(before, fixture.Cloudinary.UploadedFileNames.Count);
    }

    [Fact]
    public async Task Too_many_files_or_a_wrong_number_of_types_are_rejected()
    {
        var files = Enumerable.Repeat(("a.png", Png), 11).ToArray();

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            await UploadAsync(files, Enumerable.Repeat("0", 11), Enumerable.Repeat("0", 11)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await UploadAsync(files[..2], ["0"], ["0", "0"]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await UploadAsync(files[..2], ["0", "0"], ["0"]));
    }

    private async Task<HttpStatusCode> UploadAsync((string Name, byte[] Content)[] files, IEnumerable<string> types,
        IEnumerable<string> resourceTypes)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var form = new MultipartFormDataContent();
        foreach (var (name, content) in files)
        {
            var part = new ByteArrayContent(content);
            part.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(part, "files", name);
        }

        foreach (var type in types) form.Add(new StringContent(type), "types");
        foreach (var type in resourceTypes) form.Add(new StringContent(type), "resourceType");
        using var response = await client.PostAsync("/api/media", form);
        return response.StatusCode;
    }
}
