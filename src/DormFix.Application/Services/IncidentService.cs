using DormFix.Application.DTOs.Incidents;
using DormFix.Application.Exceptions;
using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;
using DormFix.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Application.Services;

/// <summary>Application use cases for resident repair reports, Warden transitions, feedback, and auto-close.</summary>
public sealed class IncidentService(IDormFixDbContext context, IAutoTriageEngine triageEngine)
{
    public async Task<IncidentReport> CreateRepairAsync(
        int reporterId,
        int categoryId,
        string description,
        string? preferredTimeSlot,
        IReadOnlyCollection<ReportAttachment> attachments,
        CancellationToken cancellationToken = default)
    {
        var normalizedDescription = description.Trim();
        if (normalizedDescription.Length is < 5 or > 1000)
            throw new ArgumentException("Mô tả sự cố cần từ 5 đến 1.000 ký tự.", nameof(description));

        IncidentReport? created = null;
        await context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var reporter = await context.Users.FirstOrDefaultAsync(user => user.Id == reporterId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy tài khoản sinh viên.");
            if (reporter.Role != UserRole.Student || reporter.Status != UserStatus.Active)
                throw new InvalidOperationException("Chỉ sinh viên đang hoạt động mới được gửi phiếu báo hỏng.");

            var assignment = await context.RoomAssignments
                .Include(item => item.Room).ThenInclude(room => room!.Building)
                .FirstOrDefaultAsync(item => item.StudentMssv == reporter.StudentCode && item.Status == RoomAssignmentStatus.Active, ct)
                ?? throw new InvalidOperationException("Tài khoản chưa có phân công phòng cư trú hiệu lực.");
            var room = assignment.Room ?? throw new InvalidOperationException("Phân công phòng không còn hợp lệ.");
            var category = await context.EquipmentCategories.FirstOrDefaultAsync(item => item.Id == categoryId, ct)
                ?? throw new KeyNotFoundException("Danh mục thiết bị không tồn tại.");

            var isDuplicate = await context.IncidentReports.AnyAsync(report =>
                report.RoomId == room.Id && report.CategoryId == categoryId && report.Status != IncidentStatus.Closed
                && report.CreatedAt >= DateTime.UtcNow.AddHours(-2)
                && report.Description == normalizedDescription, ct);
            if (isDuplicate)
                throw new DuplicateIncidentException("Đã có phiếu tương tự cho phòng này trong 2 giờ gần nhất. Vui lòng kiểm tra danh sách phiếu.");

            var keywords = await context.TriageKeywords.Where(keyword => keyword.IsActive).AsNoTracking().ToListAsync(ct);
            var priority = triageEngine.Triage(new TriageContext(normalizedDescription, category.Id, category, false, keywords));
            var now = DateTime.UtcNow;
            created = new IncidentReport
            {
                TicketCode = $"TK-{now:yyyyMMdd}-{room.RoomNumber}-{Guid.NewGuid():N}",
                RoomId = room.Id,
                Room = room,
                ReporterId = reporter.Id,
                Reporter = reporter,
                CategoryId = category.Id,
                Category = category,
                Description = normalizedDescription,
                PreferredTimeSlot = string.IsNullOrWhiteSpace(preferredTimeSlot) ? null : preferredTimeSlot.Trim(),
                AutoPriority = priority,
                FinalPriority = priority,
                Status = IncidentStatus.Pending,
                IsEmergency = false,
                RowVersion = Guid.NewGuid().ToByteArray(),
                ImageSizeBytes = attachments.Sum(attachment => attachment.FileSize),
                CreatedAt = now,
                UpdatedAt = now
            };
            foreach (var attachment in attachments) created.Attachments.Add(attachment);
            created.StatusLogs.Add(new ReportStatusLog
            {
                ActorId = reporter.Id,
                Actor = reporter,
                FromStatus = IncidentStatus.Pending,
                ToStatus = IncidentStatus.Pending,
                FromPriority = priority,
                ToPriority = priority,
                EventType = "CREATED",
                Note = "Sinh viên gửi phiếu báo hỏng.",
                CreatedAt = now
            });

            await context.AddAsync(created, ct);
            // Allocate database IDs inside the transaction so each private image gets a non-guessable scoped route.
            await context.SaveChangesAsync(ct);
            foreach (var attachment in created.Attachments)
                attachment.FileUrl = $"/api/incidents/{created.Id}/attachments/{attachment.Id}";
        }, cancellationToken);

        return created ?? throw new InvalidOperationException("Máy chủ không tạo được phiếu báo hỏng.");
    }

    public async Task UpdateRepairStatusAsync(
        IncidentReport incident,
        UpdateIncidentStatusRequest request,
        int wardenId,
        CancellationToken cancellationToken = default)
    {
        byte[] incomingVersion;
        try { incomingVersion = Convert.FromBase64String(request.RowVersion); }
        catch (FormatException) { throw new ArgumentException("RowVersion token không đúng định dạng Base64.", nameof(request)); }
        if (!incident.RowVersion.SequenceEqual(incomingVersion))
            throw new IncidentConcurrencyException("Phiếu đã được cập nhật bởi một quản sinh khác. Vui lòng tải lại dữ liệu.");

        switch (request.NewStatus)
        {
            case IncidentStatus.InProgress:
                if (incident.Status == IncidentStatus.Pending) incident.StartRepair(wardenId);
                incident.UpdateRepairDetails(wardenId, request.ContractorName, request.TechnicianNote ?? request.Note, request.ScheduledDate);
                break;
            case IncidentStatus.Fixed:
                incident.MarkFixed(wardenId, request.ContractorName ?? incident.ContractorName,
                    request.TechnicianNote ?? request.Note ?? incident.TechnicianNote, request.ScheduledDate ?? incident.ScheduledDate);
                break;
            case IncidentStatus.Closed:
                incident.Close(wardenId, request.Note);
                break;
            default:
                throw new ArgumentException("Chỉ hỗ trợ chuyển sang Đang sửa, Đã sửa hoặc Đã đóng.", nameof(request));
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task SubmitRepairFeedbackAsync(
        IncidentReport incident,
        int studentId,
        RepairFeedbackRequest request,
        CancellationToken cancellationToken = default)
    {
        if (incident.ReporterId != studentId) throw new UnauthorizedAccessException("Chỉ người gửi phiếu mới được nghiệm thu.");
        incident.SubmitRepairFeedback(studentId, request.Accepted, request.Feedback);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<IncidentReport>> AutoCloseExpiredAsync(
        DateTime nowUtc,
        int wardenId,
        CancellationToken cancellationToken = default)
    {
        var reports = await context.IncidentReports
            .Where(report => report.Status == IncidentStatus.Fixed && report.ReviewDeadlineAt <= nowUtc)
            .Include(report => report.Room).ThenInclude(room => room!.Building)
            .Include(report => report.Reporter)
            .Include(report => report.Category)
            .Include(report => report.Attachments)
            .Include(report => report.StatusLogs)
            .ToListAsync(cancellationToken);
        foreach (var report in reports) report.AutoCloseIfReviewExpired(nowUtc, wardenId);
        if (reports.Count > 0) await context.SaveChangesAsync(cancellationToken);
        return reports;
    }
}

public sealed class IncidentConcurrencyException(string message) : InvalidOperationException(message);
