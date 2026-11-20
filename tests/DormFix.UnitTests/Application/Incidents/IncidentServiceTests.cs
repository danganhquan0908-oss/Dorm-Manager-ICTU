using DormFix.Application.DTOs.Incidents;
using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Domain.Interfaces;
using DormFix.Infrastructure.Data;
using DormFix.UnitTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DormFix.UnitTests.Application.Incidents;

public sealed class IncidentServiceTests
{
    [Fact]
    public async Task Create_repair_uses_the_active_server_room_and_persists_the_report()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var student = await database.AddStudentAsync("20261001", buildingCode: "A1");
        var service = new IncidentService((IDormFixDbContext)database.Context, new NormalPriorityTriageEngine());

        var incident = await service.CreateRepairAsync(student.Id, categoryId: 1,
            description: "Rò nước dưới bồn rửa.", preferredTimeSlot: null, attachments: []);

        incident.RoomId.Should().Be(student.RoomId);
        incident.Room!.Building!.Code.Should().Be("A1");
        incident.ReporterId.Should().Be(student.Id);
        incident.Status.Should().Be(IncidentStatus.Pending);
        (await database.Context.IncidentReports.CountAsync()).Should().Be(1);
        (await database.Context.ReportStatusLogs.CountAsync(log => log.ReportId == incident.Id && log.EventType == "CREATED"))
            .Should().Be(1);
    }

    [Fact]
    public async Task Create_repair_rejects_nonresident_accounts()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var studentWithoutRoom = new User
        {
            StudentCode = "20261002",
            FullName = "Sinh viên chưa phân phòng",
            PasswordHash = "test-hash",
            Role = UserRole.Student,
            Status = UserStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        database.Context.Users.Add(studentWithoutRoom);
        await database.Context.SaveChangesAsync();
        var service = new IncidentService((IDormFixDbContext)database.Context, new NormalPriorityTriageEngine());

        var act = () => service.CreateRepairAsync(studentWithoutRoom.Id, categoryId: 1,
            description: "Rò nước dưới bồn rửa.", preferredTimeSlot: null, attachments: []);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Tài khoản chưa có phân công phòng cư trú hiệu lực.");
        (await database.Context.IncidentReports.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Repair_lifecycle_supports_rejection_rework_and_acceptance()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var student = await database.AddStudentAsync("20261003");
        var warden = new User
        {
            StudentCode = "WARDEN-TEST",
            FullName = "Quản sinh",
            PasswordHash = "test-hash",
            Role = UserRole.Warden,
            Status = UserStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        database.Context.Users.Add(warden);
        await database.Context.SaveChangesAsync();
        var service = new IncidentService((IDormFixDbContext)database.Context, new NormalPriorityTriageEngine());
        var incident = await service.CreateRepairAsync(student.Id, 1, "Đèn phòng không sáng.", null, []);

        await SetStatusAsync(service, incident, warden.Id, IncidentStatus.InProgress);
        await SetStatusAsync(service, incident, warden.Id, IncidentStatus.Fixed);
        await service.SubmitRepairFeedbackAsync(incident, student.Id, new RepairFeedbackRequest
        {
            Accepted = false,
            Feedback = "Đèn vẫn nhấp nháy."
        });
        incident.Status.Should().Be(IncidentStatus.InProgress);

        await SetStatusAsync(service, incident, warden.Id, IncidentStatus.Fixed);
        await service.SubmitRepairFeedbackAsync(incident, student.Id, new RepairFeedbackRequest
        {
            Accepted = true,
            Feedback = "Đèn đã hoạt động bình thường."
        });

        incident.Status.Should().Be(IncidentStatus.Closed);
        incident.AcceptedAt.Should().NotBeNull();
        (await database.Context.ReportStatusLogs.CountAsync(log => log.ReportId == incident.Id)).Should().BeGreaterThan(3);
    }

    private static Task SetStatusAsync(IncidentService service, IncidentReport incident, int wardenId, IncidentStatus status)
        => service.UpdateRepairStatusAsync(incident, new UpdateIncidentStatusRequest
        {
            NewStatus = status,
            RowVersion = Convert.ToBase64String(incident.RowVersion),
            ContractorName = "Đội bảo trì",
            TechnicianNote = "Đã kiểm tra."
        }, wardenId);

    private sealed class NormalPriorityTriageEngine : IAutoTriageEngine
    {
        public PriorityLevel Triage(TriageContext context) => PriorityLevel.Normal;
    }
}
