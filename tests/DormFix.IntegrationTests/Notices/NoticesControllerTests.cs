using System.Net;
using System.Net.Http.Json;
using DormFix.Application.DTOs.Common;
using DormFix.Application.DTOs.Notices;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Services;
using DormFix.IntegrationTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DormFix.IntegrationTests.Notices;

public sealed class NoticesControllerTests
{
    [Fact]
    public async Task Warden_publishes_edits_and_archives_notices_with_400_on_mixed_targets_409_on_archived_and_503_when_translation_disabled()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();

        int a2RoomId;
        const string a2StudentCode = "2026A201";
        var a2StudentPass = DormFixApiFactory.CreateEphemeralPassword();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            var a2Room = await db.Rooms.Include(r => r.Building).FirstAsync(r => r.Building!.Code == "A2");
            a2RoomId = a2Room.Id;

            db.Users.Add(new User
            {
                StudentCode = a2StudentCode,
                FullName = "Lê Thị B",
                Email = "a2@example.test",
                Phone = "+84912349999",
                PasswordHash = new PasswordHasher().HashPassword(a2StudentPass),
                Role = UserRole.Student,
                Status = UserStatus.Active,
                MustChangePassword = false,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                Gender = Gender.Female,
                RoomId = a2RoomId
            });
            db.RoomAssignments.Add(new RoomAssignment
            {
                StudentMssv = a2StudentCode,
                RoomId = a2RoomId,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-5),
                Status = RoomAssignmentStatus.Active
            });
            await db.SaveChangesAsync();
        }

        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);
        using var a1Student = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);
        using var a2Student = await factory.CreateAuthenticatedClientAsync(a2StudentCode, a2StudentPass);

        // 1. Student cannot publish notices -> 403 Forbidden
        var studentPublish = await a1Student.PostAsJsonAsync("/api/notices", new UpsertOperationalNoticeRequest
        {
            Title = "Sinh viên tự đăng",
            Content = "Không được phép.",
            Category = NoticeCategoryConstants.Event,
            Priority = (int)NoticePriority.GeneralP2,
            TargetScope = "ALL",
            ExpectedEndAt = DateTime.UtcNow.AddDays(1)
        });
        studentPublish.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. Mixed buildings + rooms payload MUST fail with 400 BadRequest
        var mixedResp = await warden.PostAsJsonAsync("/api/notices", new UpsertOperationalNoticeRequest
        {
            Title = "Tin trộn tòa và phòng",
            Content = "Phải bị từ chối.",
            Category = NoticeCategoryConstants.Inspection,
            Priority = (int)NoticePriority.GeneralP2,
            TargetScope = "BUILDINGS",
            TargetBuildings = ["A1"],
            TargetRoomIds = [a2RoomId],
            ExpectedEndAt = DateTime.UtcNow.AddDays(1)
        });
        mixedResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 3. Publish building-scoped WATER_OUTAGE notice for A1 (P1)
        var waterResp = await warden.PostAsJsonAsync("/api/notices", new UpsertOperationalNoticeRequest
        {
            Title = "Tạm ngừng cấp nước tòa A1",
            Content = "Súc rửa bể ngầm tòa A1; liên hệ 0912345678.",
            Category = NoticeCategoryConstants.WaterOutage,
            Priority = (int)NoticePriority.EmergencyP1,
            TargetScope = "BUILDINGS",
            TargetBuildings = ["A1"],
            ExpectedEndAt = DateTime.UtcNow.AddHours(3)
        });
        waterResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var waterNotice = (await waterResp.Content.ReadFromJsonAsync<ApiResponse<OperationalNoticeDto>>())!.Data!;
        waterNotice.TargetScope.Should().Be("BUILDINGS");
        waterNotice.Version.Should().Be(1);

        // 4. Publish room-scoped UTILITY_DEADLINE notice for A2-101 (P2)
        var roomResp = await warden.PostAsJsonAsync("/api/notices", new UpsertOperationalNoticeRequest
        {
            Title = "Nhắc hạn điện nước A2-101",
            Content = "Vui lòng đóng trước 17:00 ngày mai.",
            Category = NoticeCategoryConstants.UtilityDeadline,
            Priority = (int)NoticePriority.GeneralP2,
            TargetScope = "ROOMS",
            TargetRoomIds = [a2RoomId],
            ExpectedEndAt = DateTime.UtcNow.AddDays(2)
        });
        roomResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var roomNotice = (await roomResp.Content.ReadFromJsonAsync<ApiResponse<OperationalNoticeDto>>())!.Data!;

        // 5. Audience isolation check: A1 student sees ONLY waterNotice; A2 student sees ONLY roomNotice
        var a1Feed = (await (await a1Student.GetAsync("/api/notices?view=active"))
            .Content.ReadFromJsonAsync<ApiResponse<List<OperationalNoticeDto>>>())!.Data!;
        a1Feed.Select(n => n.Id).Should().Equal(waterNotice.Id);

        var a2Feed = (await (await a2Student.GetAsync("/api/notices?view=active"))
            .Content.ReadFromJsonAsync<ApiResponse<List<OperationalNoticeDto>>>())!.Data!;
        a2Feed.Select(n => n.Id).Should().Equal(roomNotice.Id);

        // 6. Translation privacy gate: default unapproved provider -> 503 with Vietnamese original intact;
        //    A2 student requesting translation on A1's notice -> 403 Forbidden!
        var forbiddenTranslate = await a2Student.PostAsJsonAsync($"/api/notices/{waterNotice.Id}/translate", new TranslateNoticeRequest { TargetLanguage = "lo" });
        forbiddenTranslate.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var unavailableTranslate = await a1Student.PostAsJsonAsync($"/api/notices/{waterNotice.Id}/translate", new TranslateNoticeRequest { TargetLanguage = "lo" });
        unavailableTranslate.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var transBody = await unavailableTranslate.Content.ReadFromJsonAsync<ApiResponse<TranslatedNoticeDto>>();
        transBody!.Data!.OriginalTitle.Should().Be(waterNotice.Title);
        transBody.Data.OriginalContent.Should().Be(waterNotice.Content);
        transBody.Data.TranslationAvailable.Should().BeFalse();

        // 7. Edit while ACTIVE succeeds and bumps Version
        var editResp = await warden.PutAsJsonAsync($"/api/notices/{waterNotice.Id}", new UpsertOperationalNoticeRequest
        {
            Title = "Tạm ngừng cấp nước tòa A1 (cập nhật)",
            Content = "Đã bổ sung xe bồn hỗ trợ tại sân A1.",
            Category = NoticeCategoryConstants.WaterOutage,
            Priority = (int)NoticePriority.EmergencyP1,
            TargetScope = "BUILDINGS",
            TargetBuildings = ["A1"],
            ExpectedEndAt = DateTime.UtcNow.AddHours(4)
        });
        editResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var editedNotice = (await editResp.Content.ReadFromJsonAsync<ApiResponse<OperationalNoticeDto>>())!.Data!;
        editedNotice.Version.Should().Be(2);

        // 8. Mark water restored -> ARCHIVED & locked permanently; subsequent edit MUST fail with 409 Conflict!
        var restoreResp = await warden.PostAsync($"/api/notices/{waterNotice.Id}/water-restored", null);
        restoreResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var archivedNotice = (await restoreResp.Content.ReadFromJsonAsync<ApiResponse<OperationalNoticeDto>>())!.Data!;
        archivedNotice.IsActive.Should().BeFalse();
        archivedNotice.WaterRestoredAt.Should().NotBeNull();

        var editArchivedResp = await warden.PutAsJsonAsync($"/api/notices/{waterNotice.Id}", new UpsertOperationalNoticeRequest
        {
            Title = "Cố tình sửa tin đã lưu trữ",
            Content = "Không được phép.",
            Category = NoticeCategoryConstants.WaterOutage,
            Priority = (int)NoticePriority.EmergencyP1,
            TargetScope = "BUILDINGS",
            TargetBuildings = ["A1"]
        });
        editArchivedResp.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // 9. After archival, A1 student no longer sees waterNotice in active, and sees it in history!
        var a1ActiveAfter = (await (await a1Student.GetAsync("/api/notices?view=active"))
            .Content.ReadFromJsonAsync<ApiResponse<List<OperationalNoticeDto>>>())!.Data!;
        a1ActiveAfter.Should().BeEmpty();

        var a1HistoryAfter = (await (await a1Student.GetAsync("/api/notices?view=history"))
            .Content.ReadFromJsonAsync<ApiResponse<List<OperationalNoticeDto>>>())!.Data!;
        a1HistoryAfter.Select(n => n.Id).Should().Contain(waterNotice.Id);
    }
}
