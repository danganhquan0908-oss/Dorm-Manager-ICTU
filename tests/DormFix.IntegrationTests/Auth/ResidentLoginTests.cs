using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DormFix.IntegrationTests.Infrastructure;
using FluentAssertions;
using Xunit;

namespace DormFix.IntegrationTests.Auth;

public sealed class ResidentLoginTests
{
    [Fact]
    public async Task Student_login_returns_room_from_active_server_assignment()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/login", new
        {
            studentCode = DormFixApiFactory.StudentCode,
            password = DormFixApiFactory.StudentPassword
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = body.RootElement.GetProperty("data");
        data.GetProperty("buildingCode").GetString().Should().Be("A1");
        data.GetProperty("roomNumber").GetString().Should().Be("101");
        data.GetProperty("mustChangePassword").GetBoolean().Should().BeFalse();
        data.GetProperty("token").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Student_cannot_open_warden_only_active_sos_queue()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.StudentCode,
            DormFixApiFactory.StudentPassword);

        var response = await client.GetAsync("/api/sos/active");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Student_cannot_read_warden_room_map_but_warden_can()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var student = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.StudentCode,
            DormFixApiFactory.StudentPassword);
        using var warden = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.WardenCode,
            DormFixApiFactory.WardenPassword);

        (await student.GetAsync("/api/residents/buildings/A1/rooms")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var response = await warden.GetAsync("/api/residents/buildings/A1/rooms");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("data").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Repeated_bad_passwords_are_rate_limited()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var response = await client.PostAsJsonAsync("/api/auth/login", new
            {
                studentCode = DormFixApiFactory.StudentCode,
                password = "incorrect-password"
            });
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        var locked = await client.PostAsJsonAsync("/api/auth/login", new
        {
            studentCode = DormFixApiFactory.StudentCode,
            password = DormFixApiFactory.StudentPassword
        });

        locked.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        locked.Headers.RetryAfter.Should().NotBeNull();
    }
}
