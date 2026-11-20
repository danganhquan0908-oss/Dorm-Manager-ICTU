using System.Net;
using System.Net.Http.Json;
using System.Diagnostics;
using System.Text.Json;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using DormFix.IntegrationTests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DormFix.IntegrationTests.Realtime;

public sealed class SosBroadcastTests
{
    [Fact]
    public async Task Sos_is_persisted_and_reports_pending_delivery_when_no_warden_is_connected()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.StudentCode,
            DormFixApiFactory.StudentPassword);

        var response = await client.PostAsJsonAsync("/api/sos/trigger", new
        {
            sosType = SosType.ElectricalHazard,
            requestId = Guid.NewGuid().ToString("N"),
            note = "Kiểm thử SOS nội bộ"
        });

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var alert = body.RootElement.GetProperty("data");
        alert.GetProperty("roomId").GetInt32().Should().Be(1);
        alert.GetProperty("deliveryPending").GetBoolean().Should().BeTrue();
        alert.GetProperty("studentMssv").GetString().Should().Be(DormFixApiFactory.StudentCode);

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        (await context.SosAlerts.CountAsync()).Should().Be(1);
        (await context.SosAlerts.SingleAsync()).Status.Should().Be(SosStatus.Active);
    }

    [Fact]
    public async Task Authenticated_warden_receives_persisted_sos_after_student_trigger()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var warden = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.WardenCode,
            DormFixApiFactory.WardenPassword);
        using var student = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.StudentCode,
            DormFixApiFactory.StudentPassword);
        var accessToken = warden.DefaultRequestHeaders.Authorization!.Parameter!;
        var received = new TaskCompletionSource<JsonDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/dorm"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(accessToken);
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();
        connection.On<JsonElement>("SosAlertReceived", alert =>
        {
            received.TrySetResult(JsonDocument.Parse(alert.GetRawText()));
        });
        await connection.StartAsync();

        var dispatchStarted = Stopwatch.GetTimestamp();
        var response = await student.PostAsJsonAsync("/api/sos/trigger", new
        {
            sosType = SosType.FireOrExplosion,
            requestId = Guid.NewGuid().ToString("N"),
            note = "Kiểm tra phát SignalR"
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var alert = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Stopwatch.GetElapsedTime(dispatchStarted).TotalMilliseconds.Should().BeLessThan(1000);
        alert.RootElement.GetProperty("studentMssv").GetString().Should().Be(DormFixApiFactory.StudentCode);
        alert.RootElement.GetProperty("roomId").GetInt32().Should().Be(factory.StudentRoomId);
        alert.RootElement.GetProperty("deliveryPending").GetBoolean().Should().BeTrue();

        await connection.InvokeAsync("ConfirmSosAlertDelivered", alert.RootElement.GetProperty("id").GetInt32());
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        (await context.SosAlerts.SingleAsync()).DeliveredAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Reconnected_warden_receives_unacknowledged_sos_replay()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var student = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.StudentCode,
            DormFixApiFactory.StudentPassword);
        var trigger = await student.PostAsJsonAsync("/api/sos/trigger", new
        {
            sosType = SosType.ElectricalHazard,
            requestId = Guid.NewGuid().ToString("N"),
            note = "Test replay khi Quản sinh kết nối lại"
        });
        trigger.StatusCode.Should().Be(HttpStatusCode.Accepted);
        using var triggerBody = JsonDocument.Parse(await trigger.Content.ReadAsStringAsync());
        var expectedId = triggerBody.RootElement.GetProperty("data").GetProperty("id").GetInt32();

        using var warden = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.WardenCode,
            DormFixApiFactory.WardenPassword);
        var accessToken = warden.DefaultRequestHeaders.Authorization!.Parameter!;
        var replayed = new TaskCompletionSource<JsonDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/dorm"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(accessToken);
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();
        connection.On<JsonElement>("ActiveSosReplayed", alert =>
        {
            if (alert.GetProperty("id").GetInt32() == expectedId)
                replayed.TrySetResult(JsonDocument.Parse(alert.GetRawText()));
        });
        await connection.StartAsync();

        using var alert = await replayed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        alert.RootElement.GetProperty("studentMssv").GetString().Should().Be(DormFixApiFactory.StudentCode);
        alert.RootElement.GetProperty("roomId").GetInt32().Should().Be(factory.StudentRoomId);
        alert.RootElement.GetProperty("deliveryPending").GetBoolean().Should().BeTrue();
        await connection.InvokeAsync("ConfirmSosAlertDelivered", expectedId);

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        (await context.SosAlerts.SingleAsync()).DeliveredAt.Should().NotBeNull();
    }
}
