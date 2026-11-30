using System.Text.RegularExpressions;
using DormFix.Application.DTOs.Notices;
using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Application.Services;

/// <summary>
/// Manages plain-text operational notices with mutually exclusive targeting (ALL | BUILDINGS | ROOMS),
/// ACTIVE-only editing with version bumping, permanent ARCHIVED read-only lock, water-outage retention until
/// explicit restoration, active RoomAssignment filtering, and unified UTC+7 RoomAssignment date-range overlap
/// history isolation across all three target scopes (FR-022..FR-024).
/// </summary>
public sealed partial class NoticeService(
    IDormFixDbContext context,
    ITranslationService? translationService = null,
    INotificationDispatcher? notifications = null)
{
    private readonly IDormFixDbContext _context = context;
    private readonly ITranslationService? _translationService = translationService;
    private readonly INotificationDispatcher? _notifications = notifications;

    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    // Reject raw HTML tags / rich-text markup to enforce plain-text operational notices (FR-022)
    [GeneratedRegex(@"<\s*/?\s*(?:script|style|iframe|object|embed|div|span|p|br|img|a|table|tr|td|ul|ol|li|h[1-6]|strong|em|b|i)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DisallowedHtmlMarkupRegex();

    public static DateOnly ToVietnamDate(DateTime utcTimestamp)
    {
        var utc = utcTimestamp.Kind == DateTimeKind.Utc
            ? utcTimestamp
            : DateTime.SpecifyKind(utcTimestamp, DateTimeKind.Utc);
        return DateOnly.FromDateTime(utc.Add(VietnamOffset));
    }

    public static bool IsEffectivelyActive(OperationalNotice notice, DateTime nowUtc)
    {
        if (!notice.IsActive)
            return false;

        // Water outage notices NEVER auto-expire when ExpectedEndAt passes (FR-023 / SM-8)
        if (string.Equals(notice.Category, NoticeCategoryConstants.WaterOutage, StringComparison.OrdinalIgnoreCase))
            return true;

        return !notice.ExpectedEndAt.HasValue || notice.ExpectedEndAt.Value > nowUtc;
    }

    public static (DateOnly NoticeStartDate, DateOnly NoticeEffectiveEndDate) ComputeNoticeVietnamDateWindow(
        OperationalNotice notice,
        DateTime nowUtc)
    {
        var startDate = ToVietnamDate(notice.CreatedAt);
        DateTime effectiveEndUtc;
        if (string.Equals(notice.Category, NoticeCategoryConstants.WaterOutage, StringComparison.OrdinalIgnoreCase))
        {
            if (notice.WaterRestoredAt.HasValue)
            {
                effectiveEndUtc = notice.WaterRestoredAt.Value;
            }
            else if (notice.IsActive)
            {
                // An active water outage remains ongoing even after its estimated ExpectedEndAt passes (FR-023 / SM-8)
                effectiveEndUtc = notice.ExpectedEndAt.HasValue && notice.ExpectedEndAt.Value > nowUtc
                    ? notice.ExpectedEndAt.Value
                    : nowUtc;
            }
            else
            {
                effectiveEndUtc = notice.ExpectedEndAt ?? nowUtc;
            }
        }
        else
        {
            effectiveEndUtc = notice.ExpectedEndAt ?? nowUtc;
        }

        var endDate = ToVietnamDate(effectiveEndUtc);
        if (endDate < startDate)
            endDate = startDate;
        return (startDate, endDate);
    }

    public async Task<OperationalNoticeDto> PublishAsync(
        UpsertOperationalNoticeRequest request,
        int actorUserId,
        DateTime? nowUtcOverride = null,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = NormalizeUtc(nowUtcOverride ?? DateTime.UtcNow);
        var validated = await ValidateAndResolveTargetsAsync(request, nowUtc, cancellationToken);

        OperationalNoticeDto? publishedDto = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var notice = new OperationalNotice
            {
                Id = Guid.NewGuid(),
                Title = validated.Title,
                Content = validated.Content,
                Category = validated.Category,
                Priority = validated.Priority,
                TargetScope = validated.Scope,
                CreatedAt = nowUtc,
                IsActive = true,
                CreatedBy = actorUserId,
                ExpectedEndAt = validated.ExpectedEndAt,
                Version = 1
            };

            foreach (var bld in validated.ResolvedBuildings)
            {
                notice.Targets.Add(new NoticeTarget
                {
                    OperationalNoticeId = notice.Id,
                    BuildingId = bld.Id,
                    RoomId = null
                });
            }

            foreach (var rm in validated.ResolvedRooms)
            {
                notice.Targets.Add(new NoticeTarget
                {
                    OperationalNoticeId = notice.Id,
                    BuildingId = null,
                    RoomId = rm.Id
                });
            }

            await _context.AddAsync(notice, ct);

            var publisherName = actorUserId > 0
                ? await _context.Users
                    .AsNoTracking()
                    .Where(u => u.Id == actorUserId)
                    .Select(u => u.FullName)
                    .FirstOrDefaultAsync(ct)
                : null;

            publishedDto = MapNoticeToDto(
                notice,
                nowUtc,
                validated.ResolvedBuildings,
                validated.ResolvedRooms,
                publisherName);
        }, cancellationToken);

        if (publishedDto is not null && _notifications is not null)
        {
            await _notifications.DispatchOperationalNoticeChangedAsync(publishedDto, "NoticePublished", cancellationToken);
        }

        return publishedDto!;
    }

    public async Task<OperationalNoticeDto> UpdateAsync(
        Guid noticeId,
        UpsertOperationalNoticeRequest request,
        int actorUserId,
        DateTime? nowUtcOverride = null,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = NormalizeUtc(nowUtcOverride ?? DateTime.UtcNow);
        var validated = await ValidateAndResolveTargetsAsync(request, nowUtc, cancellationToken);

        OperationalNoticeDto? updatedDto = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var notice = await _context.OperationalNotices
                .Include(n => n.Publisher)
                .Include(n => n.Targets)
                .FirstOrDefaultAsync(n => n.Id == noticeId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy thông báo vận hành.");

            if (!IsEffectivelyActive(notice, nowUtc))
            {
                if (notice.IsActive)
                {
                    notice.IsActive = false;
                    _context.Update(notice);
                    await _context.SaveChangesAsync(ct);
                }

                throw new InvalidOperationException("Thông báo đã ở trạng thái ARCHIVED và bị khóa chỉ đọc vĩnh viễn, không thể chỉnh sửa.");
            }

            notice.Title = validated.Title;
            notice.Content = validated.Content;
            notice.Category = validated.Category;
            notice.Priority = validated.Priority;
            notice.TargetScope = validated.Scope;
            notice.ExpectedEndAt = validated.ExpectedEndAt;
            notice.EditedAt = nowUtc;
            notice.Version += 1;

            // Atomically replace NoticeTargets in the same serializable transaction
            var existingTargets = notice.Targets.ToList();
            foreach (var oldTarget in existingTargets)
            {
                _context.Remove(oldTarget);
            }
            notice.Targets.Clear();
            await _context.SaveChangesAsync(ct);

            foreach (var bld in validated.ResolvedBuildings)
            {
                var target = new NoticeTarget
                {
                    OperationalNoticeId = notice.Id,
                    BuildingId = bld.Id,
                    RoomId = null
                };
                notice.Targets.Add(target);
                await _context.AddAsync(target, ct);
            }

            foreach (var rm in validated.ResolvedRooms)
            {
                var target = new NoticeTarget
                {
                    OperationalNoticeId = notice.Id,
                    BuildingId = null,
                    RoomId = rm.Id
                };
                notice.Targets.Add(target);
                await _context.AddAsync(target, ct);
            }

            _context.Update(notice);
            updatedDto = MapNoticeToDto(
                notice,
                nowUtc,
                validated.ResolvedBuildings,
                validated.ResolvedRooms,
                notice.Publisher?.FullName);
        }, cancellationToken);

        if (updatedDto is not null && _notifications is not null)
        {
            await _notifications.DispatchOperationalNoticeChangedAsync(updatedDto, "NoticeUpdated", cancellationToken);
        }

        return updatedDto!;
    }

    public async Task<OperationalNoticeDto> MarkWaterRestoredAsync(
        Guid noticeId,
        int actorUserId,
        DateTime? nowUtcOverride = null,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = NormalizeUtc(nowUtcOverride ?? DateTime.UtcNow);
        OperationalNoticeDto? archivedDto = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var notice = await _context.OperationalNotices
                .Include(n => n.Publisher)
                .Include(n => n.Targets).ThenInclude(t => t.Building)
                .Include(n => n.Targets).ThenInclude(t => t.Room).ThenInclude(r => r!.Building)
                .FirstOrDefaultAsync(n => n.Id == noticeId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy thông báo vận hành.");

            if (!string.Equals(notice.Category, NoticeCategoryConstants.WaterOutage, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Chỉ thông báo mất nước (WATER_OUTAGE) mới dùng thao tác xác nhận đã cấp nước trở lại.");

            if (!notice.IsActive)
                throw new InvalidOperationException("Thông báo mất nước này đã được lưu trữ (ARCHIVED) trước đó.");

            notice.WaterRestoredAt = nowUtc;
            notice.IsActive = false;
            _context.Update(notice);

            archivedDto = MapNoticeToDto(notice, nowUtc);
        }, cancellationToken);

        if (archivedDto is not null && _notifications is not null)
        {
            await _notifications.DispatchOperationalNoticeChangedAsync(archivedDto, "NoticeArchived", cancellationToken);
        }

        return archivedDto!;
    }

    public async Task<OperationalNoticeDto> ArchiveAsync(
        Guid noticeId,
        int actorUserId,
        DateTime? nowUtcOverride = null,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = NormalizeUtc(nowUtcOverride ?? DateTime.UtcNow);
        OperationalNoticeDto? archivedDto = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var notice = await _context.OperationalNotices
                .Include(n => n.Publisher)
                .Include(n => n.Targets).ThenInclude(t => t.Building)
                .Include(n => n.Targets).ThenInclude(t => t.Room).ThenInclude(r => r!.Building)
                .FirstOrDefaultAsync(n => n.Id == noticeId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy thông báo vận hành.");

            if (!IsEffectivelyActive(notice, nowUtc))
            {
                if (notice.IsActive)
                {
                    notice.IsActive = false;
                    _context.Update(notice);
                    await _context.SaveChangesAsync(ct);
                }
                throw new InvalidOperationException("Thông báo đã ở trạng thái ARCHIVED trước đó.");
            }

            if (string.Equals(notice.Category, NoticeCategoryConstants.WaterOutage, StringComparison.OrdinalIgnoreCase))
            {
                notice.WaterRestoredAt = nowUtc;
            }
            else
            {
                notice.ExpectedEndAt = nowUtc;
            }

            notice.IsActive = false;
            _context.Update(notice);
            archivedDto = MapNoticeToDto(notice, nowUtc);
        }, cancellationToken);

        if (archivedDto is not null && _notifications is not null)
        {
            await _notifications.DispatchOperationalNoticeChangedAsync(archivedDto, "NoticeArchived", cancellationToken);
        }

        return archivedDto!;
    }

    public async Task<IReadOnlyList<OperationalNoticeDto>> GetNoticesForWardenAsync(
        string view = "active",
        DateTime? nowUtcOverride = null,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = NormalizeUtc(nowUtcOverride ?? DateTime.UtcNow);
        await SyncExpiredTimedNoticesAsync(nowUtc, cancellationToken);

        var normalizedView = NormalizeView(view);
        var notices = await QueryNoticesWithGraph().ToListAsync(cancellationToken);

        if (normalizedView == "active")
        {
            return OrderActiveNotices(notices.Where(n => IsEffectivelyActive(n, nowUtc)))
                .Select(n => MapNoticeToDto(n, nowUtc))
                .ToList();
        }

        return OrderHistoryNotices(notices.Where(n => !IsEffectivelyActive(n, nowUtc)))
            .Select(n => MapNoticeToDto(n, nowUtc))
            .ToList();
    }

    public async Task<IReadOnlyList<OperationalNoticeDto>> GetNoticesForStudentAsync(
        string studentCode,
        string view = "active",
        DateTime? nowUtcOverride = null,
        CancellationToken cancellationToken = default)
    {
        var code = studentCode.Trim();
        var nowUtc = NormalizeUtc(nowUtcOverride ?? DateTime.UtcNow);
        await SyncExpiredTimedNoticesAsync(nowUtc, cancellationToken);

        var normalizedView = NormalizeView(view);
        var assignments = await _context.RoomAssignments
            .AsNoTracking()
            .Include(a => a.Room).ThenInclude(r => r!.Building)
            .Where(a => a.StudentMssv == code)
            .ToListAsync(cancellationToken);

        if (assignments.Count == 0)
            return [];

        var activeAssignment = assignments.FirstOrDefault(a => a.Status == RoomAssignmentStatus.Active);
        var notices = await QueryNoticesWithGraph().ToListAsync(cancellationToken);

        if (normalizedView == "active")
        {
            if (activeAssignment?.Room is null)
                return [];

            var matched = notices.Where(n => MatchesActiveStudentAssignment(n, activeAssignment, nowUtc));
            return OrderActiveNotices(matched)
                .Select(n => MapNoticeToDto(n, nowUtc))
                .ToList();
        }

        // History feed: unified UTC+7 RoomAssignment date-range overlap across ALL, BUILDINGS, and ROOMS (FR-023 / EC-6)
        var historyMatched = notices.Where(n => MatchesHistoryStudentAssignments(n, assignments, activeAssignment, nowUtc));
        return OrderHistoryNotices(historyMatched)
            .Select(n => MapNoticeToDto(n, nowUtc))
            .ToList();
    }

    public async Task<bool> CanStudentViewNoticeAsync(
        string studentCode,
        Guid noticeId,
        DateTime? nowUtcOverride = null,
        CancellationToken cancellationToken = default)
    {
        var code = studentCode.Trim();
        var nowUtc = NormalizeUtc(nowUtcOverride ?? DateTime.UtcNow);

        var notice = await QueryNoticesWithGraph()
            .FirstOrDefaultAsync(n => n.Id == noticeId, cancellationToken);
        if (notice is null)
            return false;

        var assignments = await _context.RoomAssignments
            .AsNoTracking()
            .Include(a => a.Room).ThenInclude(r => r!.Building)
            .Where(a => a.StudentMssv == code)
            .ToListAsync(cancellationToken);
        if (assignments.Count == 0)
            return false;

        var activeAssignment = assignments.FirstOrDefault(a => a.Status == RoomAssignmentStatus.Active);
        return (activeAssignment is not null && MatchesActiveStudentAssignment(notice, activeAssignment, nowUtc))
            || MatchesHistoryStudentAssignments(notice, assignments, activeAssignment, nowUtc);
    }

    private static bool MatchesActiveStudentAssignment(
        OperationalNotice notice,
        RoomAssignment activeAssignment,
        DateTime nowUtc)
    {
        if (!IsEffectivelyActive(notice, nowUtc) || activeAssignment.Room is null)
            return false;

        var (_, noticeEffectiveEndDate) = ComputeNoticeVietnamDateWindow(notice, nowUtc);
        if (activeAssignment.StartDate > noticeEffectiveEndDate)
            return false;

        return ScopeMatchesAssignment(notice, activeAssignment);
    }

    private static bool MatchesHistoryStudentAssignments(
        OperationalNotice notice,
        IReadOnlyList<RoomAssignment> allAssignments,
        RoomAssignment? activeAssignment,
        DateTime nowUtc)
    {
        var isActive = IsEffectivelyActive(notice, nowUtc);
        var (noticeStartDate, noticeEffectiveEndDate) = ComputeNoticeVietnamDateWindow(notice, nowUtc);

        if (!isActive)
        {
            // Archived notice: ANY RoomAssignment overlapping [noticeStartDate, noticeEffectiveEndDate] in UTC+7 matching scope
            return allAssignments.Any(a =>
                a.Room is not null
                && AssignmentOverlapsWindow(a, noticeStartDate, noticeEffectiveEndDate)
                && ScopeMatchesAssignment(notice, a));
        }

        // Still-active notice: ONLY appears in history if NOT already matched by current active assignment
        // AND a historical (Transferred/CheckedOut) assignment overlapped the notice's window & scope (EC-6)
        if (activeAssignment is not null && MatchesActiveStudentAssignment(notice, activeAssignment, nowUtc))
            return false;

        return allAssignments.Any(a =>
            a.Status != RoomAssignmentStatus.Active
            && a.Room is not null
            && AssignmentOverlapsWindow(a, noticeStartDate, noticeEffectiveEndDate)
            && ScopeMatchesAssignment(notice, a));
    }

    private static bool AssignmentOverlapsWindow(RoomAssignment assignment, DateOnly noticeStartDate, DateOnly noticeEffectiveEndDate)
    {
        return assignment.StartDate <= noticeEffectiveEndDate
            && (!assignment.EndDate.HasValue || assignment.EndDate.Value >= noticeStartDate);
    }

    private static bool ScopeMatchesAssignment(OperationalNotice notice, RoomAssignment assignment)
    {
        return notice.TargetScope switch
        {
            NoticeTargetScope.All => true,
            NoticeTargetScope.Buildings => assignment.Room is not null
                && notice.Targets.Any(t => t.BuildingId.HasValue && t.BuildingId.Value == assignment.Room.BuildingId),
            NoticeTargetScope.Rooms => notice.Targets.Any(t => t.RoomId.HasValue && t.RoomId.Value == assignment.RoomId),
            _ => false
        };
    }

    private static IEnumerable<OperationalNotice> OrderActiveNotices(IEnumerable<OperationalNotice> notices)
    {
        // P1 Emergency banners first (with WATER_OUTAGE pinned at very top per FR-023), newest first; then P2 General newest first
        return notices
            .OrderBy(n => n.Priority == NoticePriority.EmergencyP1 ? 0 : 1)
            .ThenBy(n => string.Equals(n.Category, NoticeCategoryConstants.WaterOutage, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenByDescending(n => n.CreatedAt);
    }

    private static IEnumerable<OperationalNotice> OrderHistoryNotices(IEnumerable<OperationalNotice> notices)
    {
        return notices
            .OrderByDescending(n => n.WaterRestoredAt ?? n.ExpectedEndAt ?? n.CreatedAt)
            .ThenByDescending(n => n.CreatedAt);
    }

    private async Task SyncExpiredTimedNoticesAsync(DateTime nowUtc, CancellationToken cancellationToken)
    {
        var expired = await _context.OperationalNotices
            .Where(n => n.IsActive
                && n.Category != NoticeCategoryConstants.WaterOutage
                && n.ExpectedEndAt.HasValue
                && n.ExpectedEndAt.Value <= nowUtc)
            .ToListAsync(cancellationToken);

        if (expired.Count == 0)
            return;

        foreach (var item in expired)
        {
            item.IsActive = false;
            _context.Update(item);
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    private IQueryable<OperationalNotice> QueryNoticesWithGraph()
    {
        return _context.OperationalNotices
            .AsNoTracking()
            .Include(n => n.Publisher)
            .Include(n => n.Targets).ThenInclude(t => t.Building)
            .Include(n => n.Targets).ThenInclude(t => t.Room).ThenInclude(r => r!.Building);
    }

    private sealed record ValidatedNoticeInput(
        string Title,
        string Content,
        string Category,
        NoticePriority Priority,
        NoticeTargetScope Scope,
        DateTime? ExpectedEndAt,
        List<Building> ResolvedBuildings,
        List<Room> ResolvedRooms);

    private async Task<ValidatedNoticeInput> ValidateAndResolveTargetsAsync(
        UpsertOperationalNoticeRequest request,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var title = (request.Title ?? string.Empty).Trim();
        var content = (request.Content ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(title) || title.Length > 200)
            throw new ArgumentException("Tiêu đề thông báo là bắt buộc và tối đa 200 ký tự.");
        if (string.IsNullOrWhiteSpace(content) || content.Length > 10000)
            throw new ArgumentException("Nội dung thông báo là bắt buộc và chỉ nhận văn bản thuần tối đa 10.000 ký tự.");
        if (DisallowedHtmlMarkupRegex().IsMatch(title) || DisallowedHtmlMarkupRegex().IsMatch(content))
            throw new ArgumentException("Thông báo chỉ hỗ trợ văn bản thuần, không cho phép mã HTML hoặc rich text.");

        var category = (request.Category ?? string.Empty).Trim().ToUpperInvariant();
        if (!NoticeCategoryConstants.AllowedCategories.Contains(category))
            throw new ArgumentException("Loại thông báo không hợp lệ. Chỉ chấp nhận: INSPECTION, WATER_OUTAGE, EVENT, UTILITY_DEADLINE, PARKING_DEADLINE.");

        if (!Enum.IsDefined(typeof(NoticePriority), request.Priority))
            throw new ArgumentException("Mức độ ưu tiên chỉ chấp nhận P1 (1 - Khẩn cấp) hoặc P2 (2 - Thông tin chung).");
        var priority = (NoticePriority)request.Priority;

        var rawScope = (request.TargetScope ?? string.Empty).Trim().ToUpperInvariant();
        var scope = rawScope switch
        {
            "ALL" or "1" => NoticeTargetScope.All,
            "BUILDINGS" or "2" => NoticeTargetScope.Buildings,
            "ROOMS" or "3" => NoticeTargetScope.Rooms,
            _ => throw new ArgumentException("Chế độ phạm vi đích không hợp lệ. Chỉ chấp nhận ALL, BUILDINGS hoặc ROOMS.")
        };

        var buildingCodes = (request.TargetBuildings ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var roomIds = (request.TargetRoomIds ?? [])
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        // Strict mutual exclusion: NEVER mix buildings and rooms in the same notice (FR-022)
        if (buildingCodes.Count > 0 && roomIds.Count > 0)
            throw new ArgumentException("Không được trộn đồng thời danh sách tòa và phòng lẻ trong cùng một thông báo.");

        var resolvedBuildings = new List<Building>();
        var resolvedRooms = new List<Room>();

        switch (scope)
        {
            case NoticeTargetScope.All:
                if (buildingCodes.Count > 0 || roomIds.Count > 0)
                    throw new ArgumentException("Phạm vi ALL (Toàn KTX) không được kèm danh sách tòa hoặc phòng lẻ.");
                break;

            case NoticeTargetScope.Buildings:
                if (buildingCodes.Count == 0)
                    throw new ArgumentException("Phạm vi BUILDINGS yêu cầu chọn ít nhất 1 tòa nhà trong danh mục A1–A11.");
                if (roomIds.Count > 0)
                    throw new ArgumentException("Không được trộn phòng lẻ khi chọn phạm vi BUILDINGS.");

                var existingBuildings = await _context.Buildings
                    .AsNoTracking()
                    .Where(b => buildingCodes.Contains(b.Code))
                    .ToListAsync(cancellationToken);
                if (existingBuildings.Count != buildingCodes.Count)
                {
                    var foundCodes = existingBuildings.Select(b => b.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var missing = buildingCodes.Where(c => !foundCodes.Contains(c));
                    throw new ArgumentException($"Mã tòa không tồn tại trong hệ thống: {string.Join(", ", missing)}.");
                }
                resolvedBuildings = existingBuildings;
                break;

            case NoticeTargetScope.Rooms:
                if (roomIds.Count == 0)
                    throw new ArgumentException("Phạm vi ROOMS yêu cầu chọn ít nhất 1 phòng cụ thể.");
                if (buildingCodes.Count > 0)
                    throw new ArgumentException("Không được trộn danh sách tòa khi chọn phạm vi ROOMS.");

                var existingRooms = await _context.Rooms
                    .AsNoTracking()
                    .Include(r => r.Building)
                    .Where(r => roomIds.Contains(r.Id))
                    .ToListAsync(cancellationToken);
                if (existingRooms.Count != roomIds.Count)
                {
                    var foundIds = existingRooms.Select(r => r.Id).ToHashSet();
                    var missingIds = roomIds.Where(id => !foundIds.Contains(id));
                    throw new ArgumentException($"ID phòng không tồn tại trong hệ thống: {string.Join(", ", missingIds)}.");
                }
                resolvedRooms = existingRooms;
                break;
        }

        DateTime? expectedEndUtc = request.ExpectedEndAt.HasValue
            ? NormalizeUtc(request.ExpectedEndAt.Value)
            : null;

        if (!string.Equals(category, NoticeCategoryConstants.WaterOutage, StringComparison.OrdinalIgnoreCase))
        {
            if (!expectedEndUtc.HasValue)
                throw new ArgumentException("Thông báo kiểm tra, sự kiện và hạn thanh toán bắt buộc có thời điểm kết thúc hiệu lực (expectedEndAt).");
            if (expectedEndUtc.Value <= nowUtc)
                throw new ArgumentException("Thời điểm kết thúc hiệu lực (expectedEndAt) phải lớn hơn thời điểm phát hành hiện tại.");
        }

        return new ValidatedNoticeInput(title, content, category, priority, scope, expectedEndUtc, resolvedBuildings, resolvedRooms);
    }

    private OperationalNoticeDto MapNoticeToDto(
        OperationalNotice notice,
        DateTime nowUtc,
        IReadOnlyList<Building>? explicitBuildings = null,
        IReadOnlyList<Room>? explicitRooms = null,
        string? explicitPublisherName = null)
    {
        var effectiveActive = IsEffectivelyActive(notice, nowUtc);
        var scopeText = notice.TargetScope switch
        {
            NoticeTargetScope.Buildings => "BUILDINGS",
            NoticeTargetScope.Rooms => "ROOMS",
            _ => "ALL"
        };

        var buildingCodes = (explicitBuildings is not null
            ? explicitBuildings.Select(b => b.Code)
            : notice.Targets
                .Where(t => t.Building is not null)
                .Select(t => t.Building!.Code))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var rooms = (explicitRooms is not null
            ? explicitRooms.Select(r => new NoticeRoomTargetDto
            {
                RoomId = r.Id,
                BuildingCode = r.Building?.Code ?? string.Empty,
                RoomNumber = r.RoomNumber
            })
            : notice.Targets
                .Where(t => t.Room is not null)
                .Select(t => new NoticeRoomTargetDto
                {
                    RoomId = t.Room!.Id,
                    BuildingCode = t.Room.Building?.Code ?? string.Empty,
                    RoomNumber = t.Room.RoomNumber
                }))
            .OrderBy(r => r.BuildingCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.RoomNumber, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var summary = notice.TargetScope switch
        {
            NoticeTargetScope.Buildings => $"Tòa: {string.Join(", ", buildingCodes)}",
            NoticeTargetScope.Rooms => $"Phòng: {string.Join(", ", rooms.Select(r => $"{r.BuildingCode}-{r.RoomNumber}"))}",
            _ => "Toàn KTX (A1–A11)"
        };

        return new OperationalNoticeDto
        {
            Id = notice.Id,
            Title = notice.Title,
            Content = notice.Content,
            Category = notice.Category,
            Priority = notice.Priority,
            TargetScope = scopeText,
            TargetBuildings = buildingCodes,
            TargetRooms = rooms,
            TargetSummary = summary,
            CreatedAt = notice.CreatedAt,
            EditedAt = notice.EditedAt,
            ExpectedEndAt = notice.ExpectedEndAt,
            WaterRestoredAt = notice.WaterRestoredAt,
            IsActive = effectiveActive,
            Version = notice.Version,
            CreatedBy = notice.CreatedBy,
            CreatedByName = explicitPublisherName ?? notice.Publisher?.FullName ?? "Quản sinh KTX",
            TranslationAvailable = _translationService?.IsAvailable == true
        };
    }

    private static string NormalizeView(string? view)
    {
        if (string.IsNullOrWhiteSpace(view))
            return "active";
        var v = view.Trim().ToLowerInvariant();
        if (v is "active" or "history")
            return v;
        throw new ArgumentException("Tham số view chỉ chấp nhận 'active' hoặc 'history'.");
    }

    private static DateTime NormalizeUtc(DateTime dt) => dt.Kind switch
    {
        DateTimeKind.Utc => dt,
        DateTimeKind.Local => dt.ToUniversalTime(),
        _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
    };
}
