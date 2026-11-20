using DormFix.Application.DTOs.Incidents;
using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using DormFix.UnitTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace DormFix.UnitTests.Application.Incidents;

public sealed class SosServiceTests
{
    [Fact]
    public async Task Trigger_persists_student_and_server_room_location_then_dispatches()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var student = await database.AddStudentAsync("20262001", buildingCode: "A1");
        var notifications = SuccessfulDispatcher();
        using var loggerFactory = LoggerFactory.Create(_ => { });
        var service = new SosService((IDormFixDbContext)database.Context, notifications.Object,
            loggerFactory.CreateLogger<SosService>());

        var result = await service.TriggerAsync(student.Id, new SosBeaconRequest
        {
            SosType = SosType.ElectricalHazard,
            RequestId = "sos-request-00000001",
            Note = "Có mùi khét gần ổ điện."
        });

        result.Created.Should().BeTrue();
        result.Dispatched.Should().BeTrue();
        result.Alert.StudentMssv.Should().Be(student.StudentCode);
        result.Alert.RoomId.Should().Be(student.RoomId);
        result.Alert.BuildingCode.Should().Be("A1");
        result.Alert.DeliveryPending.Should().BeTrue();
        notifications.Verify(item => item.DispatchSosAlertAsync(It.IsAny<SosAlertDto>(), It.IsAny<CancellationToken>()), Times.Once);
        var persisted = await database.Context.SosAlerts.SingleAsync();
        persisted.Status.Should().Be(SosStatus.Active);
        persisted.DispatchedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Trigger_rejects_accounts_without_an_active_student_role()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var warden = new User
        {
            StudentCode = "WARDEN-SOS",
            FullName = "Quản sinh",
            PasswordHash = "test-hash",
            Role = UserRole.Warden,
            Status = UserStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        database.Context.Users.Add(warden);
        await database.Context.SaveChangesAsync();
        using var loggerFactory = LoggerFactory.Create(_ => { });
        var notifications = SuccessfulDispatcher();
        var service = new SosService((IDormFixDbContext)database.Context, notifications.Object,
            loggerFactory.CreateLogger<SosService>());

        var act = () => service.TriggerAsync(warden.Id, new SosBeaconRequest { SosType = SosType.ElectricalHazard });

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
        (await database.Context.SosAlerts.CountAsync()).Should().Be(0);
        notifications.Verify(item => item.DispatchSosAlertAsync(It.IsAny<SosAlertDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Trigger_is_idempotent_for_a_retried_request_id()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var student = await database.AddStudentAsync("20262002");
        using var loggerFactory = LoggerFactory.Create(_ => { });
        var notifications = SuccessfulDispatcher();
        var service = new SosService((IDormFixDbContext)database.Context, notifications.Object,
            loggerFactory.CreateLogger<SosService>());
        var request = new SosBeaconRequest { SosType = SosType.FireOrExplosion, RequestId = "sos-request-00000002" };

        var first = await service.TriggerAsync(student.Id, request);
        var retry = await service.TriggerAsync(student.Id, request);

        first.Alert.Id.Should().Be(retry.Alert.Id);
        retry.Created.Should().BeFalse();
        (await database.Context.SosAlerts.CountAsync()).Should().Be(1);
        (await database.Context.SosAlerts.SingleAsync()).TriggerCount.Should().Be(1);
        notifications.Verify(item => item.DispatchSosAlertAsync(It.IsAny<SosAlertDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Trigger_keeps_the_alert_when_signalr_dispatch_fails()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var student = await database.AddStudentAsync("20262003");
        var notifications = SuccessfulDispatcher();
        notifications.Setup(item => item.DispatchSosAlertAsync(It.IsAny<SosAlertDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("No Warden connection"));
        using var loggerFactory = LoggerFactory.Create(_ => { });
        var service = new SosService((IDormFixDbContext)database.Context, notifications.Object,
            loggerFactory.CreateLogger<SosService>());

        var result = await service.TriggerAsync(student.Id, new SosBeaconRequest { SosType = SosType.ElectricalHazard });

        result.Dispatched.Should().BeFalse();
        result.Alert.DeliveryPending.Should().BeTrue();
        (await database.Context.SosAlerts.CountAsync()).Should().Be(1);
    }

    private static Mock<INotificationDispatcher> SuccessfulDispatcher()
    {
        var notifications = new Mock<INotificationDispatcher>(MockBehavior.Strict);
        notifications.Setup(item => item.DispatchIncidentCreatedAsync(It.IsAny<IncidentDto>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        notifications.Setup(item => item.DispatchIncidentStatusChangedAsync(It.IsAny<IncidentDto>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        notifications.Setup(item => item.DispatchSosAlertAsync(It.IsAny<SosAlertDto>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        notifications.Setup(item => item.DispatchSosAlertStatusChangedAsync(It.IsAny<SosAlertDto>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        notifications.Setup(item => item.DispatchToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return notifications;
    }
}
