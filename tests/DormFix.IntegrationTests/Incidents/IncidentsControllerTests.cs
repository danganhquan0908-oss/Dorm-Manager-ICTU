using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DormFix.Domain.Enums;
using DormFix.Domain.Entities;
using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Services;
using DormFix.IntegrationTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DormFix.IntegrationTests.Incidents;

public sealed class IncidentsControllerTests
{
    [Fact]
    public async Task Student_without_active_room_assignment_cannot_create_a_repair_report()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        const string password = "NoRoom@12345";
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
        const string otherPassword = "OtherStudent@12345";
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
}
