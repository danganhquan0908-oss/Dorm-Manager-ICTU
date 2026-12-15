using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DormFix.Api.BackgroundServices;
using DormFix.Api.Services;
using DormFix.Domain.Enums;
using DormFix.Domain.Entities;
using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Services;
using DormFix.IntegrationTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DormFix.IntegrationTests.Incidents;

public sealed class IncidentsControllerTests
{
    [Fact]
    public async Task Student_without_active_room_assignment_cannot_create_a_repair_report()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        var password = DormFixApiFactory.CreateEphemeralPassword();
        var resident = new User
        {
            StudentCode = "20269999",
            FullName = "Sinh viên chưa có phòng",
            PasswordHash = new PasswordHasher().HashPassword(password),
            Role = UserRole.Student,
            Status = UserStatus.Active,
            MustChangePassword = false,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<DormFixDbContext>().Users.Add(resident);
            await scope.ServiceProvider.GetRequiredService<DormFixDbContext>().SaveChangesAsync();
        }
        using var client = await factory.CreateAuthenticatedClientAsync(resident.StudentCode, password);
        using var form = new MultipartFormDataContent
        {
            { new StringContent("1"), "CategoryId" },
            { new StringContent("Bóng đèn hành lang bị hỏng."), "Description" }
        };

        var response = await client.PostAsync("/api/incidents", form);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var verifyScope = factory.Services.CreateScope();
        var context = verifyScope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        (await context.IncidentReports.CountAsync(report => report.ReporterId == resident.Id)).Should().Be(0);
    }

    [Fact]
    public async Task Warden_cannot_trigger_student_sos()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var warden = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.WardenCode,
            DormFixApiFactory.WardenPassword);

        var response = await warden.PostAsJsonAsync("/api/sos/trigger", new
        {
            sosType = SosType.ElectricalHazard,
            requestId = Guid.NewGuid().ToString("N")
        });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Incident_creation_uses_active_room_assignment_and_ignores_client_room_id()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.StudentCode,
            DormFixApiFactory.StudentPassword);
        using var form = new MultipartFormDataContent
        {
            { new StringContent("99999"), "RoomId" },
            { new StringContent("1"), "CategoryId" },
            { new StringContent($"Rò nước dưới bồn {Guid.NewGuid():N}"), "Description" }
        };

        var response = await client.PostAsync("/api/incidents", form);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("data").GetProperty("roomId").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Warden_processes_repair_and_student_feedback_reopens_then_closes_the_ticket()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var student = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.StudentCode,
            DormFixApiFactory.StudentPassword);
        using var warden = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.WardenCode,
            DormFixApiFactory.WardenPassword);
        using var form = new MultipartFormDataContent
        {
            { new StringContent("1"), "CategoryId" },
            { new StringContent($"Ống nước rò {Guid.NewGuid():N}"), "Description" }
        };
        var createdResponse = await student.PostAsync("/api/incidents", form);
        createdResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        using var createdJson = JsonDocument.Parse(await createdResponse.Content.ReadAsStringAsync());
        var incident = createdJson.RootElement.GetProperty("data");
        var incidentId = incident.GetProperty("id").GetInt32();
        var rowVersion = incident.GetProperty("rowVersion").GetString()!;
        using var kanban = JsonDocument.Parse(await (await warden.GetAsync("/api/incidents?status=Pending")).Content.ReadAsStringAsync());
        kanban.RootElement.GetProperty("data").EnumerateArray()
            .Any(item => item.GetProperty("id").GetInt32() == incidentId).Should().BeTrue();

        var inProgress = await warden.PutAsJsonAsync($"/api/incidents/{incidentId}/status", new
        {
            newStatus = IncidentStatus.InProgress,
            rowVersion,
            contractorName = "Đội bảo trì",
            technicianNote = "Đã tiếp nhận kiểm tra"
        });
        inProgress.StatusCode.Should().Be(HttpStatusCode.OK);
        using var inProgressJson = JsonDocument.Parse(await inProgress.Content.ReadAsStringAsync());
        rowVersion = inProgressJson.RootElement.GetProperty("data").GetProperty("rowVersion").GetString()!;

        var fixedResponse = await warden.PutAsJsonAsync($"/api/incidents/{incidentId}/status", new
        {
            newStatus = IncidentStatus.Fixed,
            rowVersion,
            technicianNote = "Đã thay van"
        });
        fixedResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var rejected = await student.PostAsJsonAsync($"/api/incidents/{incidentId}/feedback", new
        {
            accepted = false,
            feedback = "Vẫn còn rò nước"
        });
        rejected.StatusCode.Should().Be(HttpStatusCode.OK);
        using var rejectedJson = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        rejectedJson.RootElement.GetProperty("data").GetProperty("status").GetInt32().Should().Be((int)IncidentStatus.InProgress);

        using var reloaded = JsonDocument.Parse(await (await warden.GetAsync($"/api/incidents/{incidentId}")).Content.ReadAsStringAsync());
        rowVersion = reloaded.RootElement.GetProperty("data").GetProperty("rowVersion").GetString()!;
        var fixedAgain = await warden.PutAsJsonAsync($"/api/incidents/{incidentId}/status", new
        {
            newStatus = IncidentStatus.Fixed,
            rowVersion,
            technicianNote = "Đã sửa lại"
        });
        fixedAgain.StatusCode.Should().Be(HttpStatusCode.OK);

        var accepted = await student.PostAsJsonAsync($"/api/incidents/{incidentId}/feedback", new
        {
            accepted = true,
            feedback = "Đã kiểm tra, hiện không còn rò nước"
        });
        accepted.StatusCode.Should().Be(HttpStatusCode.OK);
        using var acceptedJson = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
        acceptedJson.RootElement.GetProperty("data").GetProperty("status").GetInt32().Should().Be((int)IncidentStatus.Closed);
    }

    [Fact]
    public async Task Student_uploaded_attachment_is_readable_by_warden_and_reporter_but_blocked_for_other_students_and_anonymous()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        var pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEklEQVR4nGNQTX6tmvyaAUIBACWKBc28sHaMAAAAAElFTkSuQmCC");
        var otherPassword = DormFixApiFactory.CreateEphemeralPassword();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            var otherRoomId = await db.Rooms.Where(room => room.Id != factory.StudentRoomId).Select(room => room.Id).FirstAsync();
            var otherStudent = new User
            {
                StudentCode = "20260099",
                FullName = "Sinh viên phòng khác",
                PasswordHash = new PasswordHasher().HashPassword(otherPassword),
                Role = UserRole.Student,
                Status = UserStatus.Active,
                MustChangePassword = false,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                RoomId = otherRoomId
            };
            db.Users.Add(otherStudent);
            db.RoomAssignments.Add(new RoomAssignment
            {
                StudentMssv = otherStudent.StudentCode,
                RoomId = otherRoomId,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
                Status = RoomAssignmentStatus.Active
            });
            await db.SaveChangesAsync();
        }

        using var student = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);
        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);
        using var otherStudentClient = await factory.CreateAuthenticatedClientAsync("20260099", otherPassword);
        using var anonymous = factory.CreateClient();

        using var fileContent = new ByteArrayContent(pngBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        using var form = new MultipartFormDataContent
        {
            { new StringContent("1"), "CategoryId" },
            { new StringContent($"Vòi nước bồn rửa rò rỉ {Guid.NewGuid():N}"), "Description" },
            { fileContent, "attachments", "leak.png" }
        };

        var createResponse = await student.PostAsync("/api/incidents", form);
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        using var createdJson = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var incident = createdJson.RootElement.GetProperty("data");
        var incidentId = incident.GetProperty("id").GetInt32();
        var attachments = incident.GetProperty("attachments").EnumerateArray().ToList();
        attachments.Should().HaveCount(1);
        var fileUrl = attachments[0].GetProperty("fileUrl").GetString()!;
        fileUrl.Should().StartWith($"/api/incidents/{incidentId}/attachments/");

        var wardenAttachment = await warden.GetAsync(fileUrl);
        wardenAttachment.StatusCode.Should().Be(HttpStatusCode.OK);
        wardenAttachment.Content.Headers.ContentType?.MediaType.Should().Be("image/png");
        wardenAttachment.Headers.GetValues("X-Content-Type-Options").Should().Contain("nosniff");
        wardenAttachment.Headers.CacheControl?.NoStore.Should().BeTrue();
        (await wardenAttachment.Content.ReadAsByteArrayAsync()).Should().Equal(pngBytes);

        var reporterAttachment = await student.GetAsync(fileUrl);
        reporterAttachment.StatusCode.Should().Be(HttpStatusCode.OK);
        (await reporterAttachment.Content.ReadAsByteArrayAsync()).Should().Equal(pngBytes);

        (await otherStudentClient.GetAsync(fileUrl)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await anonymous.GetAsync(fileUrl)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Corrupt_attachment_storage_key_returns_not_found_instead_of_server_error()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var student = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);
        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);

        using var form = new MultipartFormDataContent
        {
            { new StringContent("1"), "CategoryId" },
            { new StringContent($"Ảnh lỗi khóa lưu trữ {Guid.NewGuid():N}"), "Description" }
        };
        var createResponse = await student.PostAsync("/api/incidents", form);
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        using var createdJson = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var incidentId = createdJson.RootElement.GetProperty("data").GetProperty("id").GetInt32();

        int attachmentId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            var brokenAttachment = new ReportAttachment
            {
                ReportId = incidentId,
                FileUrl = string.Empty,
                MediaType = "image/png",
                FileSize = 10,
                StorageKey = "../invalid-key"
            };
            db.ReportAttachments.Add(brokenAttachment);
            await db.SaveChangesAsync();
            attachmentId = brokenAttachment.Id;
        }

        var response = await warden.GetAsync($"/api/incidents/{incidentId}/attachments/{attachmentId}");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Warden_active_scope_keeps_fixed_over_3_days_and_hides_closed_or_rejected_older_than_3_days()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();

        var nowUtc = DateTime.UtcNow;
        int fixedOldId, closedRecentId, closedOldId, rejectedOldId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            var student = await db.Users.FirstAsync(u => u.StudentCode == DormFixApiFactory.StudentCode);
            var roomId = factory.StudentRoomId;

            IncidentReport MakeReport(string code, IncidentStatus status, DateTime createdAt, DateTime? closedAt, DateTime? updatedAt) => new()
            {
                TicketCode = code,
                RoomId = roomId,
                ReporterId = student.Id,
                CategoryId = 1,
                Description = $"Ticket {code}",
                AutoPriority = PriorityLevel.Normal,
                FinalPriority = PriorityLevel.Normal,
                Status = status,
                RowVersion = Guid.NewGuid().ToByteArray(),
                CreatedAt = createdAt,
                ClosedAt = closedAt,
                UpdatedAt = updatedAt
            };

            var fixedOld = MakeReport("DF-FIXED-OLD", IncidentStatus.Fixed, nowUtc.AddDays(-6), null, nowUtc.AddDays(-5));
            var closedRecent = MakeReport("DF-CLOSED-REC", IncidentStatus.Closed, nowUtc.AddDays(-4), nowUtc.AddDays(-1), nowUtc.AddDays(-1));
            var closedOld = MakeReport("DF-CLOSED-OLD", IncidentStatus.Closed, nowUtc.AddDays(-8), nowUtc.AddDays(-5), nowUtc.AddDays(-5));
            var rejectedOld = MakeReport("DF-REJECT-OLD", IncidentStatus.Rejected, nowUtc.AddDays(-8), null, nowUtc.AddDays(-5));

            db.IncidentReports.AddRange(fixedOld, closedRecent, closedOld, rejectedOld);
            await db.SaveChangesAsync();

            fixedOldId = fixedOld.Id;
            closedRecentId = closedRecent.Id;
            closedOldId = closedOld.Id;
            rejectedOldId = rejectedOld.Id;
        }

        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);
        using var studentClient = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);

        var activeResp = await warden.GetAsync("/api/incidents?scope=active&closedWithinDays=3");
        activeResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var activeJson = JsonDocument.Parse(await activeResp.Content.ReadAsStringAsync());
        var activeIds = activeJson.RootElement.GetProperty("data").EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToList();

        activeIds.Should().Contain(fixedOldId);
        activeIds.Should().Contain(closedRecentId);
        activeIds.Should().NotContain(closedOldId);
        activeIds.Should().NotContain(rejectedOldId);

        // Backward compatibility: no scope returns everything including old closed/rejected tickets
        var allResp = await warden.GetAsync("/api/incidents");
        allResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var allJson = JsonDocument.Parse(await allResp.Content.ReadAsStringAsync());
        var allIds = allJson.RootElement.GetProperty("data").EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToList();
        allIds.Should().Contain([fixedOldId, closedRecentId, closedOldId, rejectedOldId]);

        // Students retain full room history even when passing scope=active
        var studentResp = await studentClient.GetAsync("/api/incidents?scope=active");
        studentResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var studentJson = JsonDocument.Parse(await studentResp.Content.ReadAsStringAsync());
        var studentIds = studentJson.RootElement.GetProperty("data").EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToList();
        studentIds.Should().Contain(closedOldId);
    }

    [Fact]
    public async Task Warden_history_scope_filters_by_vietnam_close_month_building_and_room()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();

        int novVnBoundaryId, octVnBoundaryId, otherBuildingId, novRejectedId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            var student = await db.Users.FirstAsync(u => u.StudentCode == DormFixApiFactory.StudentCode);
            var roomA1 = await db.Rooms.Include(r => r.Building).FirstAsync(r => r.Building!.Code == "A1");
            var roomA2 = await db.Rooms.Include(r => r.Building).FirstAsync(r => r.Building!.Code == "A2");

            // 2026-10-31 18:00 UTC == 2026-11-01 01:00 UTC+7 (November in Vietnam)
            var novVn = new IncidentReport
            {
                TicketCode = "DF-HIST-NOV-VN",
                RoomId = roomA1.Id,
                ReporterId = student.Id,
                CategoryId = 1,
                Description = "Đóng lúc 01:00 sáng 01/11 giờ VN",
                Status = IncidentStatus.Closed,
                RowVersion = Guid.NewGuid().ToByteArray(),
                CreatedAt = new DateTime(2026, 10, 30, 8, 0, 0, DateTimeKind.Utc),
                ClosedAt = new DateTime(2026, 10, 31, 18, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2026, 10, 31, 18, 0, 0, DateTimeKind.Utc)
            };

            // 2026-10-31 16:00 UTC == 2026-10-31 23:00 UTC+7 (October in Vietnam)
            var octVn = new IncidentReport
            {
                TicketCode = "DF-HIST-OCT-VN",
                RoomId = roomA1.Id,
                ReporterId = student.Id,
                CategoryId = 1,
                Description = "Đóng lúc 23:00 đêm 31/10 giờ VN",
                Status = IncidentStatus.Closed,
                RowVersion = Guid.NewGuid().ToByteArray(),
                CreatedAt = new DateTime(2026, 10, 29, 8, 0, 0, DateTimeKind.Utc),
                ClosedAt = new DateTime(2026, 10, 31, 16, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2026, 10, 31, 16, 0, 0, DateTimeKind.Utc)
            };

            var a2Ticket = new IncidentReport
            {
                TicketCode = "DF-HIST-A2-NOV",
                RoomId = roomA2.Id,
                ReporterId = student.Id,
                CategoryId = 1,
                Description = "Phiếu tòa A2 đóng tháng 11",
                Status = IncidentStatus.Closed,
                RowVersion = Guid.NewGuid().ToByteArray(),
                CreatedAt = new DateTime(2026, 11, 5, 4, 0, 0, DateTimeKind.Utc),
                ClosedAt = new DateTime(2026, 11, 6, 4, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2026, 11, 6, 4, 0, 0, DateTimeKind.Utc)
            };

            var novRejected = new IncidentReport
            {
                TicketCode = "DF-HIST-REJ-NOV",
                RoomId = roomA1.Id,
                ReporterId = student.Id,
                CategoryId = 1,
                Description = "Phiếu từ chối tháng 11 không có ClosedAt",
                Status = IncidentStatus.Rejected,
                RowVersion = Guid.NewGuid().ToByteArray(),
                CreatedAt = new DateTime(2026, 11, 12, 4, 0, 0, DateTimeKind.Utc),
                ClosedAt = null,
                UpdatedAt = new DateTime(2026, 11, 13, 4, 0, 0, DateTimeKind.Utc)
            };

            db.IncidentReports.AddRange(novVn, octVn, a2Ticket, novRejected);
            await db.SaveChangesAsync();

            novVnBoundaryId = novVn.Id;
            octVnBoundaryId = octVn.Id;
            otherBuildingId = a2Ticket.Id;
            novRejectedId = novRejected.Id;

            using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);

            var novA1Resp = await warden.GetAsync($"/api/incidents?scope=history&year=2026&month=11&buildingCode=A1&room=P.{Uri.EscapeDataString(roomA1.RoomNumber)}");
            novA1Resp.StatusCode.Should().Be(HttpStatusCode.OK);
            using var novA1Json = JsonDocument.Parse(await novA1Resp.Content.ReadAsStringAsync());
            var novA1Ids = novA1Json.RootElement.GetProperty("data").EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToList();

            novA1Ids.Should().Contain([novVnBoundaryId, novRejectedId]);
            novA1Ids.Should().NotContain(octVnBoundaryId);
            novA1Ids.Should().NotContain(otherBuildingId);

            var octA1Resp = await warden.GetAsync("/api/incidents?scope=history&year=2026&month=10&buildingCode=A1");
            octA1Resp.StatusCode.Should().Be(HttpStatusCode.OK);
            using var octA1Json = JsonDocument.Parse(await octA1Resp.Content.ReadAsStringAsync());
            var octA1Ids = octA1Json.RootElement.GetProperty("data").EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToList();

            octA1Ids.Should().Contain(octVnBoundaryId);
            octA1Ids.Should().NotContain(novVnBoundaryId);

            var a2CombinedRoomResp = await warden.GetAsync($"/api/incidents?scope=history&year=2026&room={Uri.EscapeDataString($"A2-{roomA2.RoomNumber}")}");
            a2CombinedRoomResp.StatusCode.Should().Be(HttpStatusCode.OK);
            using var a2Json = JsonDocument.Parse(await a2CombinedRoomResp.Content.ReadAsStringAsync());
            var a2Ids = a2Json.RootElement.GetProperty("data").EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToList();
            a2Ids.Should().Contain(otherBuildingId);
            a2Ids.Should().NotContain(novVnBoundaryId);
        }
    }

    [Fact]
    public async Task Warden_summary_endpoint_computes_current_month_completion_rate_and_archived_count()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();

        var vnOffset = TimeSpan.FromHours(7);
        var nowUtc = DateTime.UtcNow;
        var nowVn = nowUtc + vnOffset;
        var monthStartUtc = DateTime.SpecifyKind(new DateTime(nowVn.Year, nowVn.Month, 1, 0, 0, 0, DateTimeKind.Unspecified) - vnOffset, DateTimeKind.Utc);
        var insideMonthUtc = monthStartUtc.AddHours(2) <= nowUtc ? monthStartUtc.AddHours(2) : nowUtc.AddMinutes(-5);
        var prevMonthUtc = monthStartUtc.AddDays(-5);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            var student = await db.Users.FirstAsync(u => u.StudentCode == DormFixApiFactory.StudentCode);
            var roomId = factory.StudentRoomId;

            // Clear any pre-existing incidents so exact counts are deterministic
            db.IncidentReports.RemoveRange(db.IncidentReports);
            await db.SaveChangesAsync();

            db.IncidentReports.AddRange(
                // 1) Pending in current month (denominator only)
                new IncidentReport
                {
                    TicketCode = "DF-SUM-PEND",
                    RoomId = roomId,
                    ReporterId = student.Id,
                    CategoryId = 1,
                    Description = "Pending this month",
                    Status = IncidentStatus.Pending,
                    RowVersion = Guid.NewGuid().ToByteArray(),
                    CreatedAt = insideMonthUtc,
                    UpdatedAt = insideMonthUtc
                },
                // 2) Fixed in current month (numerator + denominator)
                new IncidentReport
                {
                    TicketCode = "DF-SUM-FIX",
                    RoomId = roomId,
                    ReporterId = student.Id,
                    CategoryId = 1,
                    Description = "Fixed this month",
                    Status = IncidentStatus.Fixed,
                    RowVersion = Guid.NewGuid().ToByteArray(),
                    CreatedAt = insideMonthUtc,
                    FixedAt = insideMonthUtc,
                    UpdatedAt = insideMonthUtc
                },
                // 3) Closed in current month (numerator + denominator, recent -> not archived)
                new IncidentReport
                {
                    TicketCode = "DF-SUM-CLOSE",
                    RoomId = roomId,
                    ReporterId = student.Id,
                    CategoryId = 1,
                    Description = "Closed this month",
                    Status = IncidentStatus.Closed,
                    RowVersion = Guid.NewGuid().ToByteArray(),
                    CreatedAt = insideMonthUtc,
                    ClosedAt = nowUtc.AddHours(-2),
                    UpdatedAt = nowUtc.AddHours(-2)
                },
                // 4) Closed in previous month (> 3 days ago -> archived, excluded from this month KPI)
                new IncidentReport
                {
                    TicketCode = "DF-SUM-PREV",
                    RoomId = roomId,
                    ReporterId = student.Id,
                    CategoryId = 1,
                    Description = "Closed last month",
                    Status = IncidentStatus.Closed,
                    RowVersion = Guid.NewGuid().ToByteArray(),
                    CreatedAt = prevMonthUtc.AddDays(-1),
                    ClosedAt = prevMonthUtc,
                    UpdatedAt = prevMonthUtc
                },
                // 5) Rejected in previous month (> 3 days ago -> archived, excluded from KPI)
                new IncidentReport
                {
                    TicketCode = "DF-SUM-REJ",
                    RoomId = roomId,
                    ReporterId = student.Id,
                    CategoryId = 1,
                    Description = "Rejected last month",
                    Status = IncidentStatus.Rejected,
                    RowVersion = Guid.NewGuid().ToByteArray(),
                    CreatedAt = prevMonthUtc.AddDays(-1),
                    ClosedAt = null,
                    UpdatedAt = prevMonthUtc
                }
            );
            await db.SaveChangesAsync();
        }

        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);
        using var studentClient = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);

        (await studentClient.GetAsync("/api/incidents/summary")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var summaryResp = await warden.GetAsync("/api/incidents/summary?closedWithinDays=3");
        summaryResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var summaryJson = JsonDocument.Parse(await summaryResp.Content.ReadAsStringAsync());
        var data = summaryJson.RootElement.GetProperty("data");

        data.GetProperty("year").GetInt32().Should().Be(nowVn.Year);
        data.GetProperty("month").GetInt32().Should().Be(nowVn.Month);
        data.GetProperty("totalThisMonth").GetInt32().Should().Be(3);
        data.GetProperty("resolvedThisMonth").GetInt32().Should().Be(2);
        data.GetProperty("resolvedRatePercent").GetInt32().Should().Be(67);
        data.GetProperty("archivedClosedCount").GetInt32().Should().Be(2);
    }

    private static byte[] CreateMinimalMp4Bytes() =>
    [
        0x00, 0x00, 0x00, 0x1C, 0x66, 0x74, 0x79, 0x70, // ....ftyp
        0x6D, 0x70, 0x34, 0x32, 0x00, 0x00, 0x00, 0x01, // mp42....
        0x69, 0x73, 0x6F, 0x6D, 0x6D, 0x70, 0x34, 0x32, // isommp42
        0x00, 0x00, 0x00, 0x08, 0x6D, 0x64, 0x61, 0x74  // ....mdat
    ];

    [Fact]
    public async Task Student_can_upload_short_mp4_video_with_photo_and_stream_with_range_support_while_blocking_unauthorized_users()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        var pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEklEQVR4nGNQTX6tmvyaAUIBACWKBc28sHaMAAAAAElFTkSuQmCC");
        var mp4Bytes = CreateMinimalMp4Bytes();
        var otherPassword = DormFixApiFactory.CreateEphemeralPassword();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            var otherRoomId = await db.Rooms.Where(room => room.Id != factory.StudentRoomId).Select(room => room.Id).FirstAsync();
            var otherStudent = new User
            {
                StudentCode = "20260188",
                FullName = "Sinh viên phòng khác",
                PasswordHash = new PasswordHasher().HashPassword(otherPassword),
                Role = UserRole.Student,
                Status = UserStatus.Active,
                MustChangePassword = false,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                RoomId = otherRoomId
            };
            db.Users.Add(otherStudent);
            db.RoomAssignments.Add(new RoomAssignment
            {
                StudentMssv = otherStudent.StudentCode,
                RoomId = otherRoomId,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
                Status = RoomAssignmentStatus.Active
            });
            await db.SaveChangesAsync();
        }

        using var student = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);
        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);
        using var otherStudentClient = await factory.CreateAuthenticatedClientAsync("20260188", otherPassword);
        using var anonymous = factory.CreateClient();

        using var photoContent = new ByteArrayContent(pngBytes);
        photoContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        using var videoContent = new ByteArrayContent(mp4Bytes);
        videoContent.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");

        using var form = new MultipartFormDataContent
        {
            { new StringContent("1"), "CategoryId" },
            { new StringContent($"Vòi nước nhà vệ sinh rò thành tia {Guid.NewGuid():N}"), "Description" },
            { photoContent, "attachments", "leak.png" },
            { videoContent, "attachments", "leak-clip.mp4" }
        };

        var createResponse = await student.PostAsync("/api/incidents", form);
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        using var createdJson = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var attachments = createdJson.RootElement.GetProperty("data").GetProperty("attachments").EnumerateArray().ToList();
        attachments.Should().HaveCount(2);

        var videoAttachment = attachments.Single(a => a.GetProperty("mediaType").GetString() == "video/mp4");
        var videoUrl = videoAttachment.GetProperty("fileUrl").GetString()!;

        // Verify Range requests (HTTP 206 Partial Content) work for Safari/iOS video playback.
        using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, videoUrl);
        rangeRequest.Headers.Range = new RangeHeaderValue(0, 15);
        var partialResponse = await warden.SendAsync(rangeRequest);
        partialResponse.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        partialResponse.Content.Headers.ContentType?.MediaType.Should().Be("video/mp4");
        partialResponse.Content.Headers.ContentRange.Should().NotBeNull();
        (await partialResponse.Content.ReadAsByteArrayAsync()).Should().Equal(mp4Bytes[..16]);

        var fullReporterResponse = await student.GetAsync(videoUrl);
        fullReporterResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await fullReporterResponse.Content.ReadAsByteArrayAsync()).Should().Equal(mp4Bytes);

        (await otherStudentClient.GetAsync(videoUrl)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await anonymous.GetAsync(videoUrl)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Student_cannot_upload_more_than_one_video_or_forged_video_bytes()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var student = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);

        // 1) Two valid MP4 videos must be rejected (max 1 video per ticket).
        var mp4Bytes = CreateMinimalMp4Bytes();
        using var vid1 = new ByteArrayContent(mp4Bytes);
        vid1.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        using var vid2 = new ByteArrayContent(mp4Bytes);
        vid2.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        using var twoVideosForm = new MultipartFormDataContent
        {
            { new StringContent("1"), "CategoryId" },
            { new StringContent($"Quạt trần rung lắc mạnh {Guid.NewGuid():N}"), "Description" },
            { vid1, "attachments", "clip1.mp4" },
            { vid2, "attachments", "clip2.mp4" }
        };
        (await student.PostAsync("/api/incidents", twoVideosForm)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 2) Forged bytes claiming video/mp4 must be rejected.
        using var fakeVideo = new ByteArrayContent("not-a-real-video-payload"u8.ToArray());
        fakeVideo.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        using var forgedForm = new MultipartFormDataContent
        {
            { new StringContent("1"), "CategoryId" },
            { new StringContent($"Kiểm tra tệp video giả {Guid.NewGuid():N}"), "Description" },
            { fakeVideo, "attachments", "fake.mp4" }
        };
        (await student.PostAsync("/api/incidents", forgedForm)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 3) HEIC still-image brand ("ftypheic") must not be accepted as an MP4 video.
        var heicHeader = new byte[] { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x68, 0x65, 0x69, 0x63, 0x00, 0x00, 0x00, 0x00 };
        using var heicContent = new ByteArrayContent(heicHeader);
        heicContent.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        using var heicForm = new MultipartFormDataContent
        {
            { new StringContent("1"), "CategoryId" },
            { new StringContent($"Kiểm tra tệp heic giả mp4 {Guid.NewGuid():N}"), "Description" },
            { heicContent, "attachments", "photo.mp4" }
        };
        (await student.PostAsync("/api/incidents", heicForm)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Video_retention_worker_deletes_expired_closed_videos_while_preserving_photos_and_active_videos()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var student = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);

        var pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEklEQVR4nGNQTX6tmvyaAUIBACWKBc28sHaMAAAAAElFTkSuQmCC");
        var mp4Bytes = CreateMinimalMp4Bytes();

        async Task<int> CreateTicketWithVideoAsync(string desc, bool includePhoto)
        {
            using var form = new MultipartFormDataContent
            {
                { new StringContent("1"), "CategoryId" },
                { new StringContent(desc), "Description" }
            };
            if (includePhoto)
            {
                var p = new ByteArrayContent(pngBytes);
                p.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                form.Add(p, "attachments", "photo.png");
            }
            var v = new ByteArrayContent(mp4Bytes);
            v.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            form.Add(v, "attachments", "clip.mp4");

            var resp = await student.PostAsync("/api/incidents", form);
            resp.StatusCode.Should().Be(HttpStatusCode.Created);
            using var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return json.RootElement.GetProperty("data").GetProperty("id").GetInt32();
        }

        var oldClosedId = await CreateTicketWithVideoAsync($"Phiếu đóng 35 ngày trước {Guid.NewGuid():N}", includePhoto: true);
        var recentClosedId = await CreateTicketWithVideoAsync($"Phiếu đóng 5 ngày trước {Guid.NewGuid():N}", includePhoto: false);
        var activeOldId = await CreateTicketWithVideoAsync($"Phiếu đang xử lý 45 ngày {Guid.NewGuid():N}", includePhoto: false);

        var nowUtc = DateTime.UtcNow;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            var oldClosed = await db.IncidentReports.FirstAsync(r => r.Id == oldClosedId);
            oldClosed.Status = IncidentStatus.Closed;
            oldClosed.ClosedAt = nowUtc.AddDays(-35);
            oldClosed.UpdatedAt = nowUtc.AddDays(-35);

            var recentClosed = await db.IncidentReports.FirstAsync(r => r.Id == recentClosedId);
            recentClosed.Status = IncidentStatus.Closed;
            recentClosed.ClosedAt = nowUtc.AddDays(-5);
            recentClosed.UpdatedAt = nowUtc.AddDays(-5);

            var activeOld = await db.IncidentReports.FirstAsync(r => r.Id == activeOldId);
            activeOld.Status = IncidentStatus.InProgress;
            activeOld.CreatedAt = nowUtc.AddDays(-45);
            activeOld.UpdatedAt = nowUtc.AddDays(-45);

            await db.SaveChangesAsync();
        }

        var worker = new IncidentVideoRetentionWorker(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            factory.Services.GetRequiredService<IncidentAttachmentStorage>(),
            factory.Services.GetRequiredService<IConfiguration>(),
            NullLogger<IncidentVideoRetentionWorker>.Instance);

        var removed = await worker.CleanupExpiredVideosAsync(nowUtc);
        removed.Should().Be(1);

        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<DormFixDbContext>();

        var oldClosedAttachments = await verifyDb.ReportAttachments.Where(a => a.ReportId == oldClosedId).ToListAsync();
        oldClosedAttachments.Should().HaveCount(1);
        oldClosedAttachments[0].MediaType.Should().Be("image/png");

        (await verifyDb.ReportAttachments.CountAsync(a => a.ReportId == recentClosedId && a.MediaType == "video/mp4")).Should().Be(1);
        (await verifyDb.ReportAttachments.CountAsync(a => a.ReportId == activeOldId && a.MediaType == "video/mp4")).Should().Be(1);
    }
}
