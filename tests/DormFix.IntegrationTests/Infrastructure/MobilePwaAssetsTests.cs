using System.Net;
using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace DormFix.IntegrationTests.Infrastructure;

public sealed class MobilePwaAssetsTests
{
    [Fact]
    public async Task PwaManifestAndIcons_AreServedCorrectly()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        var manifestRes = await client.GetAsync("/manifest.json");
        manifestRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var manifestJson = await manifestRes.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(manifestJson);
        doc.RootElement.GetProperty("short_name").GetString().Should().Be("DormFix KTX");
        doc.RootElement.GetProperty("display").GetString().Should().Be("standalone");

        var swRes = await client.GetAsync("/sw.js");
        swRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await swRes.Content.ReadAsStringAsync()).Should().Contain("dormfix-static-v1");

        var signalrRes = await client.GetAsync("/lib/signalr.min.js");
        signalrRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var signalrBytes = await signalrRes.Content.ReadAsByteArrayAsync();
        signalrBytes.Length.Should().BeGreaterThan(10_000);

        var iconRes = await client.GetAsync("/icons/icon-192.png");
        iconRes.StatusCode.Should().Be(HttpStatusCode.OK);
        iconRes.Content.Headers.ContentType?.MediaType.Should().Be("image/png");
        var iconBytes = await iconRes.Content.ReadAsByteArrayAsync();
        // Verify PNG signature 89 50 4E 47
        iconBytes.Take(4).Should().Equal(0x89, 0x50, 0x4E, 0x47);
    }

    [Fact]
    public async Task MobileSsoLogin_WhenNotConfigured_RedirectsToMobileDeepLinkScheme()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/api/auth/microsoft/login?client=mobile");

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location?.ToString().Should().Be("dormfix://auth/#sso_error=not_configured");
    }

    [Fact]
    public async Task Cors_AllowsCapacitorMobileOrigins()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add("Origin", "https://localhost");

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values).Should().BeTrue();
        values.Should().Contain("https://localhost");
    }
}
