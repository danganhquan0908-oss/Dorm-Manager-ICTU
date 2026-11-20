using DormFix.Application.DTOs.Incidents;
using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DormFix.Application.Services;

/// <summary>Persists resident SOS alerts and dispatches them to the authenticated Warden group.</summary>
public sealed class SosService(
    IDormFixDbContext context,
    INotificationDispatcher notifications,
    ILogger<SosService> logger)
{
    public async Task<SosTriggerResult> TriggerAsync(
        int studentId,
        SosBeaconRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.SosType)) throw new ArgumentException("Loại cảnh báo SOS không hợp lệ.", nameof(request));

        int alertId = 0;
        var created = false;
        var duplicateRequest = false;
        await context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var student = await context.Users.FirstOrDefaultAsync(user => user.Id == studentId, ct);
            if (student is null || student.Role != UserRole.Student || student.Status != UserStatus.Active)
                throw new UnauthorizedAccessException("Chỉ sinh viên đang hoạt động mới được gửi SOS.");

            if (!string.IsNullOrWhiteSpace(request.RequestId))
            {
                var idempotentAlert = await context.SosAlerts.FirstOrDefaultAsync(alert =>
                    alert.RequestDeduplicationKey == request.RequestId && alert.StudentMssv == student.StudentCode, ct);
                if (idempotentAlert is not null)
                {
                    alertId = idempotentAlert.Id;
                    duplicateRequest = true;
                    return;
                }

                if (await context.SosAlerts.AnyAsync(alert => alert.RequestDeduplicationKey == request.RequestId, ct))
                    throw new SosRequestConflictException("RequestId SOS đã được sử dụng.");
            }

            var activeAlert = await context.SosAlerts.FirstOrDefaultAsync(alert =>
                alert.StudentMssv == student.StudentCode && alert.Status != SosStatus.Resolved, ct);
            if (activeAlert is not null)
            {
                activeAlert.TriggerCount++;
                activeAlert.LastTriggeredAt = DateTime.UtcNow;
                if (string.IsNullOrWhiteSpace(activeAlert.RequestDeduplicationKey))
                    activeAlert.RequestDeduplicationKey = request.RequestId;
                context.Update(activeAlert);
                alertId = activeAlert.Id;
                return;
            }

            var assignment = await context.RoomAssignments
                .Include(item => item.Room).ThenInclude(room => room!.Building)
                .FirstOrDefaultAsync(item => item.StudentMssv == student.StudentCode && item.Status == RoomAssignmentStatus.Active, ct);
            var now = DateTime.UtcNow;
            var alert = new SosAlert
            {
                StudentMssv = student.StudentCode,
                Student = student,
                RoomId = assignment?.RoomId,
                Room = assignment?.Room,
                SosType = request.SosType,
                Status = SosStatus.Active,
                TriggeredAt = now,
                LastTriggeredAt = now,
                TriggerCount = 1,
                RequestDeduplicationKey = request.RequestId
            };
            await context.AddAsync(alert, ct);
            await context.AddAsync(new ReportStatusLog
            {
                SosAlert = alert,
                ActorId = student.Id,
                EventType = "SOS_TRIGGERED",
                Note = string.IsNullOrWhiteSpace(request.Note) ? "Sinh viên kích hoạt SOS nội bộ." : request.Note.Trim(),
                CreatedAt = now
            }, ct);
            await context.SaveChangesAsync(ct);
            alertId = alert.Id;
            created = true;
        }, cancellationToken);

        var alertEntity = await context.SosAlerts
            .Include(alert => alert.Student)
            .Include(alert => alert.Room).ThenInclude(room => room!.Building)
            .FirstOrDefaultAsync(alert => alert.Id == alertId, cancellationToken)
            ?? throw new InvalidOperationException("Không tìm thấy cảnh báo SOS vừa ghi.");

        var dispatched = false;
        if (!duplicateRequest)
        {
            alertEntity.DispatchedAt = DateTime.UtcNow;
            await context.SaveChangesAsync(cancellationToken);
            try
            {
                await notifications.DispatchSosAlertAsync(Map(alertEntity), cancellationToken);
                dispatched = true;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "SOS alert {SosId} was saved but could not be dispatched.", alertEntity.Id);
            }
        }

        return new SosTriggerResult(Map(alertEntity), created, dispatched);
    }

    private static SosAlertDto Map(SosAlert alert) => new()
    {
        Id = alert.Id,
        StudentMssv = alert.StudentMssv,
        StudentName = alert.Student?.FullName ?? "Không rõ",
        Phone = alert.Student?.Phone,
        RoomId = alert.RoomId,
        BuildingCode = alert.Room?.Building?.Code,
        RoomNumber = alert.Room?.RoomNumber,
        SosType = alert.SosType,
        Status = alert.Status,
        TriggeredAt = alert.TriggeredAt,
        DispatchedAt = alert.DispatchedAt,
        DeliveredAt = alert.DeliveredAt,
        DeliveryPending = !alert.DeliveredAt.HasValue,
        AcknowledgedAt = alert.AcknowledgedAt,
        ResolvedAt = alert.ResolvedAt,
        TriggerCount = alert.TriggerCount
    };
}

public sealed record SosTriggerResult(SosAlertDto Alert, bool Created, bool Dispatched);

public sealed class SosRequestConflictException(string message) : InvalidOperationException(message);
