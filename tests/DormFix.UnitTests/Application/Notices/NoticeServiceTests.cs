using DormFix.Application.DTOs.Notices;
using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.UnitTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace DormFix.UnitTests.Application.Notices;

public sealed class NoticeServiceTests
{
    [Fact]
    public async Task Publish_enforces_exclusive_target_scopes_and_rejects_mixed_buildings_and_rooms()
    {
        await using var db = await UnitTestDatabase.CreateAsync();
        var service = new NoticeService(db.Context);
        var a2Room = await db.Context.Rooms.Include(r => r.Building)
            .FirstAsync(r => r.Building!.Code == "A2" && r.RoomNumber == "101");
        var nowUtc = new DateTime(2026, 11, 20, 3, 0, 0, DateTimeKind.Utc); // 10:00 UTC+7

        // Mixing targetBuildings + targetRoomIds MUST fail with ArgumentException (400)
        var mixedBuildingsAndRooms = () => service.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Thông báo trộn phạm vi",
            Content = "Nội dung kiểm tra.",
            Category = NoticeCategoryConstants.Inspection,
            Priority = (int)NoticePriority.GeneralP2,
            TargetScope = "BUILDINGS",
            TargetBuildings = ["A1"],
            TargetRoomIds = [a2Room.Id],
            ExpectedEndAt = nowUtc.AddHours(6)
        }, db.WardenId, nowUtc);
        await mixedBuildingsAndRooms.Should().ThrowAsync<ArgumentException>().WithMessage("*trộn*");

        // ALL scope with non-empty buildings MUST fail
        var allWithBuildings = () => service.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Toàn KTX nhưng kèm tòa",
            Content = "Nội dung.",
            Category = NoticeCategoryConstants.Event,
            Priority = (int)NoticePriority.GeneralP2,
            TargetScope = "ALL",
            TargetBuildings = ["A1"],
            ExpectedEndAt = nowUtc.AddHours(4)
        }, db.WardenId, nowUtc);
        await allWithBuildings.Should().ThrowAsync<ArgumentException>();

        // ROOMS scope with empty room list MUST fail
        var emptyRooms = () => service.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Theo phòng nhưng rỗng",
            Content = "Nội dung.",
            Category = NoticeCategoryConstants.UtilityDeadline,
            Priority = (int)NoticePriority.GeneralP2,
            TargetScope = "ROOMS",
            TargetRoomIds = [],
            ExpectedEndAt = nowUtc.AddDays(1)
        }, db.WardenId, nowUtc);
        await emptyRooms.Should().ThrowAsync<ArgumentException>();

        // Timed category without ExpectedEndAt MUST fail
        var missingEnd = () => service.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Kiểm tra không có giờ kết thúc",
            Content = "Nội dung.",
            Category = NoticeCategoryConstants.Inspection,
            Priority = (int)NoticePriority.GeneralP2,
            TargetScope = "ALL",
            ExpectedEndAt = null
        }, db.WardenId, nowUtc);
        await missingEnd.Should().ThrowAsync<ArgumentException>();

        // Valid ALL / BUILDINGS / ROOMS notices persist exact NoticeTargets counts
        var allNotice = await service.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Tổng vệ sinh toàn KTX",
            Content = "Thực hiện lúc 08:00 ngày 21/11/2026.",
            Category = NoticeCategoryConstants.Event,
            Priority = (int)NoticePriority.GeneralP2,
            TargetScope = "ALL",
            ExpectedEndAt = nowUtc.AddDays(2)
        }, db.WardenId, nowUtc);
        (await db.Context.NoticeTargets.CountAsync(t => t.OperationalNoticeId == allNotice.Id)).Should().Be(0);

        var bldNotice = await service.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Súc rửa bể nước A1-A3",
            Content = "Tạm ngừng cấp nước tòa A1, A2, A3.",
            Category = NoticeCategoryConstants.WaterOutage,
            Priority = (int)NoticePriority.EmergencyP1,
            TargetScope = "BUILDINGS",
            TargetBuildings = ["A1", "A2", "A3"],
            ExpectedEndAt = nowUtc.AddHours(4)
        }, db.WardenId, nowUtc);
        var bldTargets = await db.Context.NoticeTargets.Where(t => t.OperationalNoticeId == bldNotice.Id).ToListAsync();
        bldTargets.Should().HaveCount(3);
        bldTargets.Should().OnlyContain(t => t.BuildingId != null && t.RoomId == null);

        var roomNotice = await service.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Nhắc hạn điện nước phòng A2-101",
            Content = "Vui lòng thanh toán trước 17:00.",
            Category = NoticeCategoryConstants.UtilityDeadline,
            Priority = (int)NoticePriority.GeneralP2,
            TargetScope = "ROOMS",
            TargetRoomIds = [a2Room.Id],
            ExpectedEndAt = nowUtc.AddDays(1)
        }, db.WardenId, nowUtc);
        var roomTargets = await db.Context.NoticeTargets.Where(t => t.OperationalNoticeId == roomNotice.Id).ToListAsync();
        roomTargets.Should().ContainSingle();
        roomTargets[0].RoomId.Should().Be(a2Room.Id);
        roomTargets[0].BuildingId.Should().BeNull();
    }

    [Fact]
    public async Task Active_vs_history_filtering_enforces_utc7_residency_overlap_mid_notice_transfer_and_post_expiry_move_in()
    {
        await using var db = await UnitTestDatabase.CreateAsync();
        var service = new NoticeService(db.Context);

        var a2Room101 = await db.Context.Rooms.Include(r => r.Building).SingleAsync(r => r.Building!.Code == "A2" && r.RoomNumber == "101");
        var a5Room101 = await db.Context.Rooms.Include(r => r.Building).SingleAsync(r => r.Building!.Code == "A5" && r.RoomNumber == "101");
        var a6Room101 = await db.Context.Rooms.Include(r => r.Building).SingleAsync(r => r.Building!.Code == "A6" && r.RoomNumber == "101");

        // Student AN: lived in A2-101 from 2026-11-01 to 2026-11-22 (Transferred), then A5-101 from 2026-11-22 (Active)
        var an = await db.AddStudentAsync("2026AN01", "A2", "101", Gender.Female);
        var anOldAssign = await db.Context.RoomAssignments.SingleAsync(a => a.StudentMssv == an.StudentCode);
        anOldAssign.StartDate = new DateOnly(2026, 11, 1);
        anOldAssign.EndDate = new DateOnly(2026, 11, 22);
        anOldAssign.Status = RoomAssignmentStatus.Transferred;
        db.Context.RoomAssignments.Add(new RoomAssignment
        {
            StudentMssv = an.StudentCode,
            RoomId = a5Room101.Id,
            StartDate = new DateOnly(2026, 11, 22),
            Status = RoomAssignmentStatus.Active
        });

        // Student BINH: moved into A2-101 on 2026-11-25 (AFTER old notices ended on 2026-11-21)
        var binh = await db.AddStudentAsync("2026BI01", "A2", "101", Gender.Female);
        var binhAssign = await db.Context.RoomAssignments.SingleAsync(a => a.StudentMssv == binh.StudentCode);
        binhAssign.StartDate = new DateOnly(2026, 11, 25);

        // Student CUC: stays in A6-101 since 2026-11-01
        var cuc = await db.AddStudentAsync("2026CU01", "A6", "101", Gender.Female);
        var cucAssign = await db.Context.RoomAssignments.SingleAsync(a => a.StudentMssv == cuc.StudentCode);
        cucAssign.StartDate = new DateOnly(2026, 11, 1);

        await db.Context.SaveChangesAsync();

        // Publish 3 notices on 2026-11-20 (VN date) ending 2026-11-21 (VN date)
        var pubUtc = new DateTime(2026, 11, 20, 2, 0, 0, DateTimeKind.Utc); // 09:00 VN 2026-11-20
        var endUtc = new DateTime(2026, 11, 21, 10, 0, 0, DateTimeKind.Utc); // 17:00 VN 2026-11-21

        var oldAll = await service.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Thông báo toàn KTX cũ",
            Content = "Đã kết thúc 21/11.",
            Category = NoticeCategoryConstants.Event,
            Priority = (int)NoticePriority.GeneralP2,
            TargetScope = "ALL",
            ExpectedEndAt = endUtc
        }, db.WardenId, pubUtc);

        var oldBuildingA2 = await service.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Kiểm tra PCCC tòa A2",
            Content = "Kiểm tra ngày 21/11.",
            Category = NoticeCategoryConstants.Inspection,
            Priority = (int)NoticePriority.EmergencyP1,
            TargetScope = "BUILDINGS",
            TargetBuildings = ["A2"],
            ExpectedEndAt = endUtc
        }, db.WardenId, pubUtc);

        var oldRoomA2101 = await service.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Nhắc điện nước A2-101",
            Content = "Đóng trước 21/11.",
            Category = NoticeCategoryConstants.UtilityDeadline,
            Priority = (int)NoticePriority.GeneralP2,
            TargetScope = "ROOMS",
            TargetRoomIds = [a2Room101.Id],
            ExpectedEndAt = endUtc
        }, db.WardenId, pubUtc);

        // Also publish a STILL-ACTIVE room notice for A2-101 published 2026-11-21 ending 2026-11-30 (overlaps An's stay until 2026-11-22!)
        var activeA2101 = await service.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Sửa chữa cục bộ A2-101 đang diễn ra",
            Content = "Đang xử lý tới 30/11.",
            Category = NoticeCategoryConstants.Inspection,
            Priority = (int)NoticePriority.EmergencyP1,
            TargetScope = "ROOMS",
            TargetRoomIds = [a2Room101.Id],
            ExpectedEndAt = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc)
        }, db.WardenId, new DateTime(2026, 11, 21, 5, 0, 0, DateTimeKind.Utc));

        // Check on 2026-11-26 10:00 VN (2026-11-26 03:00 UTC)
        var checkUtc = new DateTime(2026, 11, 26, 3, 0, 0, DateTimeKind.Utc);

        // 1. AN is now Active in A5-101 -> Active feed must NOT show A2-101's active notice (EC-6)
        var anActive = await service.GetNoticesForStudentAsync(an.StudentCode, "active", checkUtc);
        anActive.Should().BeEmpty();

        // AN's History feed MUST show all 3 archived notices + A2-101's mid-transfer notice (because An stayed in A2-101 11/01..11/22!)
        var anHistory = await service.GetNoticesForStudentAsync(an.StudentCode, "history", checkUtc);
        anHistory.Select(n => n.Id).Should().Contain([oldAll.Id, oldBuildingA2.Id, oldRoomA2101.Id, activeA2101.Id]);

        // 2. BINH moved into A2-101 on 2026-11-25 (AFTER oldAll/oldBuildingA2/oldRoomA2101 ended on 2026-11-21)
        // Binh sees activeA2101 in active feed (2026-11-25 <= 2026-11-30)
        var binhActive = await service.GetNoticesForStudentAsync(binh.StudentCode, "active", checkUtc);
        binhActive.Select(n => n.Id).Should().Equal(activeA2101.Id);

        // Binh's History feed MUST be EMPTY across ALL, BUILDINGS, and ROOMS (SM-7 / EC-6)!
        var binhHistory = await service.GetNoticesForStudentAsync(binh.StudentCode, "history", checkUtc);
        binhHistory.Should().BeEmpty();

        // 3. CUC in A6-101 sees ONLY oldAll in history — zero leakage of A2 building or A2-101 room notices
        var cucActive = await service.GetNoticesForStudentAsync(cuc.StudentCode, "active", checkUtc);
        cucActive.Should().BeEmpty();
        var cucHistory = await service.GetNoticesForStudentAsync(cuc.StudentCode, "history", checkUtc);
        cucHistory.Select(n => n.Id).Should().Equal(oldAll.Id);
    }

    [Fact]
    public async Task Active_notice_edit_bumps_version_water_outage_never_auto_expires_and_archived_is_readonly_409()
    {
        await using var db = await UnitTestDatabase.CreateAsync();
        var service = new NoticeService(db.Context);
        var a1Student = await db.AddStudentAsync("2026WA01", "A1", "101", Gender.Male);
        var a1Assignment = await db.Context.RoomAssignments.SingleAsync(a => a.StudentMssv == a1Student.StudentCode);
        a1Assignment.StartDate = new DateOnly(2026, 11, 1);
        await db.Context.SaveChangesAsync();
        var t0 = new DateTime(2026, 11, 20, 2, 0, 0, DateTimeKind.Utc);

        var water = await service.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Tạm cắt nước A1",
            Content = "Dự kiến có nước lúc 15:00 ngày 20/11/2026.",
            Category = NoticeCategoryConstants.WaterOutage,
            Priority = (int)NoticePriority.EmergencyP1,
            TargetScope = "BUILDINGS",
            TargetBuildings = ["A1"],
            ExpectedEndAt = t0.AddHours(3) // passes at t0 + 3h
        }, db.WardenId, t0);

        // Edit while ACTIVE -> bumps Version to 2, sets EditedAt, replaces targets atomically (A1 -> A1, A3)
        var edited = await service.UpdateAsync(water.Id, new UpsertOperationalNoticeRequest
        {
            Title = "Tạm cắt nước A1 & A3 (cập nhật)",
            Content = "Kéo dài thêm 2 giờ; hotline 0912345678.",
            Category = NoticeCategoryConstants.WaterOutage,
            Priority = (int)NoticePriority.EmergencyP1,
            TargetScope = "BUILDINGS",
            TargetBuildings = ["A1", "A3"],
            ExpectedEndAt = t0.AddHours(5)
        }, db.WardenId, t0.AddHours(1));

        edited.Version.Should().Be(2);
        edited.EditedAt.Should().NotBeNull();
        edited.TargetBuildings.Should().BeEquivalentTo(["A1", "A3"]);

        // Even 24 hours AFTER ExpectedEndAt, WATER_OUTAGE notice MUST STILL BE ACTIVE (FR-023 / SM-8)!
        var afterEstimatedEnd = t0.AddHours(30);
        var activeForA1 = await service.GetNoticesForStudentAsync(a1Student.StudentCode, "active", afterEstimatedEnd);
        activeForA1.Select(n => n.Id).Should().Contain(water.Id);

        // Mark water restored -> sets WaterRestoredAt, IsActive = false (ARCHIVED)
        var restored = await service.MarkWaterRestoredAsync(water.Id, db.WardenId, afterEstimatedEnd);
        restored.IsActive.Should().BeFalse();
        restored.WaterRestoredAt.Should().Be(afterEstimatedEnd);

        // Editing ARCHIVED notice MUST throw InvalidOperationException (HTTP 409)
        var editArchived = () => service.UpdateAsync(water.Id, new UpsertOperationalNoticeRequest
        {
            Title = "Sửa sau lưu trữ",
            Content = "Không được phép.",
            Category = NoticeCategoryConstants.WaterOutage,
            Priority = (int)NoticePriority.EmergencyP1,
            TargetScope = "ALL"
        }, db.WardenId, afterEstimatedEnd.AddMinutes(5));
        await editArchived.Should().ThrowAsync<InvalidOperationException>().WithMessage("*ARCHIVED*");
    }

    [Fact]
    public async Task Translation_preserves_building_room_date_hotline_metrics_caches_by_version_and_falls_back_safely()
    {
        await using var db = await UnitTestDatabase.CreateAsync();
        var student = await db.AddStudentAsync("2026TR01", "A2", "101", Gender.Female);
        var assignment = await db.Context.RoomAssignments.SingleAsync(a => a.StudentMssv == student.StudentCode);
        assignment.StartDate = new DateOnly(2026, 11, 1);
        await db.Context.SaveChangesAsync();
        var t0 = new DateTime(2026, 11, 20, 2, 0, 0, DateTimeKind.Utc);
        var noticeService = new NoticeService(db.Context);

        var notice = await noticeService.PublishAsync(new UpsertOperationalNoticeRequest
        {
            Title = "Cắt nước tòa A2 phòng A2-101 ngày 28/11/2026",
            Content = "Tạm ngừng cấp nước lúc 17:00, liên hệ hotline 0912345678. Định mức 50 kWh và 12 m3.",
            Category = NoticeCategoryConstants.WaterOutage,
            Priority = (int)NoticePriority.EmergencyP1,
            TargetScope = "BUILDINGS",
            TargetBuildings = ["A2"]
        }, db.WardenId, t0);

        // 1. Unavailable/unapproved provider -> returns TranslationAvailable=false and unchanged Vietnamese original
        var unavailableMock = new Mock<ITranslationService>(MockBehavior.Strict);
        unavailableMock.SetupGet(t => t.IsAvailable).Returns(false);
        unavailableMock.SetupGet(t => t.ProviderName).Returns("PrivateTranslationDisabled");
        var unavailSvc = new NoticeTranslationService(db.Context, unavailableMock.Object, noticeService);

        var unavailRes = await unavailSvc.TranslateNoticeAsync(notice.Id, "lo", student.StudentCode, UserRole.Student, t0);
        unavailRes.TranslationAvailable.Should().BeFalse();
        unavailRes.OriginalTitle.Should().Be(notice.Title);
        unavailRes.OriginalContent.Should().Be(notice.Content);
        unavailRes.TranslatedContent.Should().BeNull();

        // 2. Approved private provider -> preserves tokens A2, A2-101, 28/11/2026, 17:00, 0912345678, 50 kWh, 12 m3 & caches by Version
        var providerMock = new Mock<ITranslationService>(MockBehavior.Strict);
        providerMock.SetupGet(t => t.IsAvailable).Returns(true);
        providerMock.SetupGet(t => t.ProviderName).Returns("LocalPrivateNMT");
        providerMock.Setup(t => t.TranslateAsync(It.IsAny<string>(), It.IsAny<string>(), "en", It.IsAny<CancellationToken>()))
            .ReturnsAsync((string maskedTitle, string maskedContent, string _, CancellationToken _) =>
                new TranslationProviderResult($"[EN] {maskedTitle}", $"[EN] {maskedContent}"));

        var transSvc = new NoticeTranslationService(db.Context, providerMock.Object, noticeService);
        var first = await transSvc.TranslateNoticeAsync(notice.Id, "en", student.StudentCode, UserRole.Student, t0);
        first.TranslationAvailable.Should().BeTrue();
        first.FromCache.Should().BeFalse();
        first.OriginalTitle.Should().Be(notice.Title);
        first.TranslatedTitle.Should().Contain("A2").And.Contain("A2-101").And.Contain("28/11/2026");
        first.TranslatedContent.Should().Contain("17:00").And.Contain("0912345678").And.Contain("50 kWh").And.Contain("12 m3");

        // Second call hits cache (provider NOT called again)
        var cached = await transSvc.TranslateNoticeAsync(notice.Id, "en", student.StudentCode, UserRole.Student, t0);
        cached.FromCache.Should().BeTrue();
        providerMock.Verify(t => t.TranslateAsync(It.IsAny<string>(), It.IsAny<string>(), "en", It.IsAny<CancellationToken>()), Times.Once);

        // Provider runtime failure falls back safely with unchanged Vietnamese original
        providerMock.Setup(t => t.TranslateAsync(It.IsAny<string>(), It.IsAny<string>(), "lo", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Local NMT timeout"));
        var failed = await transSvc.TranslateNoticeAsync(notice.Id, "lo", student.StudentCode, UserRole.Student, t0);
        failed.TranslationAvailable.Should().BeFalse();
        failed.OriginalTitle.Should().Be(notice.Title);
        failed.OriginalContent.Should().Be(notice.Content);
    }
}
