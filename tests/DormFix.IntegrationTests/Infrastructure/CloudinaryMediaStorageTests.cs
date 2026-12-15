using System.Net;
using System.Text;
using DormFix.Api.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Xunit;

namespace DormFix.IntegrationTests.Infrastructure;

public sealed class CloudinaryMediaStorageTests
{
    [Fact]
    public void TryParseCloudinaryUrl_extracts_credentials_and_rejects_invalid_urls()
    {
        CloudinaryMediaStorage.TryParseCloudinaryUrl(
            "cloudinary://1234567890:AbC_Secret-123@demo-cloud",
            out var cloud, out var key, out var secret).Should().BeTrue();
        cloud.Should().Be("demo-cloud");
        key.Should().Be("1234567890");
        secret.Should().Be("AbC_Secret-123");

        CloudinaryMediaStorage.TryParseCloudinaryUrl("https://cloudinary.com", out _, out _, out _).Should().BeFalse();
        CloudinaryMediaStorage.TryParseCloudinaryUrl("cloudinary://missingsecret@demo", out _, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void Signature_helpers_match_cloudinary_sha1_specification()
    {
        // Known Cloudinary documentation test vector for API signature:
        // eager=w_400,h_300,c_pad|w_260,h_200,c_crop&public_id=sample_image&timestamp=1315060510 + abcd
        var apiSig = CloudinaryMediaStorage.ComputeApiSignature(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["eager"] = "w_400,h_300,c_pad|w_260,h_200,c_crop",
                ["public_id"] = "sample_image",
                ["timestamp"] = "1315060510"
            },
            "abcd");
        apiSig.Should().Be("bfd09f95f331f558cbd1320e67aa8d488770583e");

        var deliveryUrl = CloudinaryMediaStorage.BuildSignedAuthenticatedDeliveryUrl(
            "demo-cloud", "abcd", 1700000000, "dormfix-ktx/incidents/2026/12/15/abc123", "jpg");
        deliveryUrl.Should().StartWith("https://res.cloudinary.com/demo-cloud/image/authenticated/s--");
        deliveryUrl.Should().EndWith("--/v1700000000/dormfix-ktx/incidents/2026/12/15/abc123.jpg");
    }

    [Fact]
    public void TryParseStorageKey_rejects_traversal_and_untrusted_keys()
    {
        CloudinaryMediaStorage.TryParseStorageKey("cld:v1765800000/dormfix-ktx/incidents/2026/12/15/abc123.jpg", out var v, out var pid, out var fmt)
            .Should().BeTrue();
        v.Should().Be(1765800000);
        pid.Should().Be("dormfix-ktx/incidents/2026/12/15/abc123");
        fmt.Should().Be("jpg");

        CloudinaryMediaStorage.TryParseStorageKey("cld:v1/../../etc/passwd.jpg", out _, out _, out _).Should().BeFalse();
        CloudinaryMediaStorage.TryParseStorageKey("https://evil.example/img.jpg", out _, out _, out _).Should().BeFalse();
        CloudinaryMediaStorage.TryParseStorageKey("cld:v1/dormfix/test.exe", out _, out _, out _).Should().BeFalse();
    }

    [Fact]
    public async Task Upload_read_with_download_fallback_and_delete_work_via_signed_cloudinary_rest_api()
    {
        var requests = new List<(HttpMethod Method, string Uri, string? Body)>();
        var fakeJpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01 };

        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            var uri = req.RequestUri!.ToString();
            string? body = req.Content is FormUrlEncodedContent ? await req.Content.ReadAsStringAsync(ct) : null;
            requests.Add((req.Method, uri, body));

            if (uri.Contains("/image/upload", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"public_id":"dormfix-ktx/incidents/2026/12/15/deadbeef00112233","format":"jpg","version":1765801234}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            // Simulate CDN signed URL returning 401 so we verify private /image/download fallback succeeds.
            if (uri.StartsWith("https://res.cloudinary.com/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);

            if (uri.Contains("/image/download?", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(fakeJpeg)
                };
            }

            if (uri.Contains("/image/destroy", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"result":"ok"}""", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cloudinary:CloudName"] = "demo-cloud",
                ["Cloudinary:ApiKey"] = "588776664645663",
                ["Cloudinary:ApiSecret"] = "test-secret",
                ["Cloudinary:Folder"] = "dormfix-ktx"
            })
            .Build();

        var cloudinary = new CloudinaryMediaStorage(config, new SingleHandlerHttpClientFactory(handler));
        cloudinary.IsConfigured.Should().BeTrue();

        var tempRoot = Path.Combine(Path.GetTempPath(), $"dormfix-cld-test-{Guid.NewGuid():N}");
        var env = new FakeWebHostEnvironment(tempRoot);
        var attachmentStorage = new IncidentAttachmentStorage(env, config, cloudinary);

        using var fileStream = new MemoryStream(fakeJpeg);
        var formFile = new FormFile(fileStream, 0, fakeJpeg.Length, "attachments", "broken.jpg")
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/jpeg"
        };

        var stored = await attachmentStorage.SaveAsync(formFile, CancellationToken.None);
        stored.StorageKey.Should().Be("cld:v1765801234/dormfix-ktx/incidents/2026/12/15/deadbeef00112233.jpg");
        stored.MediaType.Should().Be("image/jpeg");

        await using (var downloaded = await attachmentStorage.OpenReadAsync(stored.StorageKey, CancellationToken.None))
        {
            downloaded.Should().NotBeNull();
            using var ms = new MemoryStream();
            await downloaded!.CopyToAsync(ms);
            ms.ToArray().Should().Equal(fakeJpeg);
        }

        await attachmentStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);

        requests.Should().Contain(r => r.Method == HttpMethod.Post && r.Uri.Contains("/v1_1/demo-cloud/image/upload"));
        requests.Should().Contain(r => r.Method == HttpMethod.Get && r.Uri.StartsWith("https://res.cloudinary.com/demo-cloud/image/authenticated/s--"));
        requests.Should().Contain(r => r.Method == HttpMethod.Get && r.Uri.Contains("/v1_1/demo-cloud/image/download?") && r.Uri.Contains("type=authenticated"));
        requests.Should().Contain(r => r.Method == HttpMethod.Post && r.Uri.Contains("/v1_1/demo-cloud/image/destroy") && r.Body != null && r.Body.Contains("type=authenticated"));
    }

    [Fact]
    public void TryParseStorageKey_supports_cloudinary_video_keys_and_rejects_invalid_video_formats()
    {
        CloudinaryMediaStorage.TryParseStorageKey(
            "cld:video:v1765800000/dormfix-ktx/incidents/2026/12/15/clip123.mp4",
            out var resourceType, out var version, out var publicId, out var format).Should().BeTrue();
        resourceType.Should().Be("video");
        version.Should().Be(1765800000);
        publicId.Should().Be("dormfix-ktx/incidents/2026/12/15/clip123");
        format.Should().Be("mp4");

        CloudinaryMediaStorage.TryParseStorageKey("cld:video:v1/dormfix-ktx/incidents/clip.mov", out resourceType, out _, out _, out format).Should().BeTrue();
        resourceType.Should().Be("video");
        format.Should().Be("mov");

        CloudinaryMediaStorage.TryParseStorageKey("cld:video:v1/dormfix-ktx/incidents/clip.webm", out resourceType, out _, out _, out format).Should().BeTrue();
        resourceType.Should().Be("video");
        format.Should().Be("webm");

        CloudinaryMediaStorage.TryParseStorageKey("cld:video:v1/../../evil.mp4", out _, out _, out _, out _).Should().BeFalse();
        CloudinaryMediaStorage.TryParseStorageKey("cld:video:v1/dormfix-ktx/clip.jpg", out _, out _, out _, out _).Should().BeFalse();
        CloudinaryMediaStorage.TryParseStorageKey("cld:v1/dormfix-ktx/clip.mp4", out _, out _, out _, out _).Should().BeFalse();
    }

    [Fact]
    public async Task Video_upload_read_with_download_fallback_and_delete_use_cloudinary_video_endpoints()
    {
        var requests = new List<(HttpMethod Method, string Uri, string? Body)>();
        var fakeMp4 = new byte[]
        {
            0x00, 0x00, 0x00, 0x1C, 0x66, 0x74, 0x79, 0x70, // ....ftyp
            0x6D, 0x70, 0x34, 0x32, 0x00, 0x00, 0x00, 0x01, // mp42....
            0x69, 0x73, 0x6F, 0x6D, 0x6D, 0x70, 0x34, 0x32, // isommp42
            0x00, 0x00, 0x00, 0x08, 0x6D, 0x64, 0x61, 0x74  // ....mdat
        };

        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            var uri = req.RequestUri!.ToString();
            string? body = req.Content is FormUrlEncodedContent ? await req.Content.ReadAsStringAsync(ct) : null;
            requests.Add((req.Method, uri, body));

            if (uri.Contains("/video/upload", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"public_id":"dormfix-ktx/incidents/2026/12/15/clip00112233","format":"mp4","version":1765805678}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            if (uri.StartsWith("https://res.cloudinary.com/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);

            if (uri.Contains("/video/download?", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(fakeMp4)
                };
            }

            if (uri.Contains("/video/destroy", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"result":"ok"}""", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cloudinary:CloudName"] = "demo-cloud",
                ["Cloudinary:ApiKey"] = "588776664645663",
                ["Cloudinary:ApiSecret"] = "test-secret",
                ["Cloudinary:Folder"] = "dormfix-ktx"
            })
            .Build();

        var cloudinary = new CloudinaryMediaStorage(config, new SingleHandlerHttpClientFactory(handler));
        var tempRoot = Path.Combine(Path.GetTempPath(), $"dormfix-cld-vid-test-{Guid.NewGuid():N}");
        var env = new FakeWebHostEnvironment(tempRoot);
        var attachmentStorage = new IncidentAttachmentStorage(env, config, cloudinary);

        using var fileStream = new MemoryStream(fakeMp4);
        var formFile = new FormFile(fileStream, 0, fakeMp4.Length, "attachments", "leak.mp4")
        {
            Headers = new HeaderDictionary(),
            ContentType = "video/mp4"
        };

        var stored = await attachmentStorage.SaveAsync(formFile, CancellationToken.None);
        stored.StorageKey.Should().Be("cld:video:v1765805678/dormfix-ktx/incidents/2026/12/15/clip00112233.mp4");
        stored.MediaType.Should().Be("video/mp4");

        await using (var downloaded = await attachmentStorage.OpenReadAsync(stored.StorageKey, CancellationToken.None))
        {
            downloaded.Should().NotBeNull();
            using var ms = new MemoryStream();
            await downloaded!.CopyToAsync(ms);
            ms.ToArray().Should().Equal(fakeMp4);
        }

        await attachmentStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);

        requests.Should().Contain(r => r.Method == HttpMethod.Post && r.Uri.Contains("/v1_1/demo-cloud/video/upload"));
        requests.Should().Contain(r => r.Method == HttpMethod.Get && r.Uri.StartsWith("https://res.cloudinary.com/demo-cloud/video/authenticated/s--"));
        requests.Should().Contain(r => r.Method == HttpMethod.Get && r.Uri.Contains("/v1_1/demo-cloud/video/download?") && r.Uri.Contains("type=authenticated"));
        requests.Should().Contain(r => r.Method == HttpMethod.Post && r.Uri.Contains("/v1_1/demo-cloud/video/destroy") && r.Body != null && r.Body.Contains("type=authenticated"));
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }

    private sealed class SingleHandlerHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeWebHostEnvironment(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "DormFix.Api";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = root;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
