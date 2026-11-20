using DormFix.Application.DTOs.Incidents;
using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Api.BackgroundServices;

/// <summary>Closes fixed incident reports with no student response after their 48-hour review period.</summary>
public sealed class IncidentAutoCloseWorker(IServiceScopeFactory scopeFactory, ILogger<IncidentAutoCloseWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        do
        {
            try
            {
                await CloseExpiredReportsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Incident auto-close cycle failed; another attempt will run in one minute.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task CloseExpiredReportsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        var notifications = scope.ServiceProvider.GetRequiredService<INotificationDispatcher>();
        var now = DateTime.UtcNow;
        var wardenId = await context.Users
            .Where(user => user.Status == UserStatus.Active && (user.Role == UserRole.Warden || user.Role == UserRole.SuperAdmin))
            .Select(user => (int?)user.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (!wardenId.HasValue) return;

        var incidentService = scope.ServiceProvider.GetRequiredService<IncidentService>();
        var expired = await incidentService.AutoCloseExpiredAsync(now, wardenId.Value, cancellationToken);
        if (expired.Count == 0) return;

        foreach (var report in expired.Where(report => report.Status == IncidentStatus.Closed))
        {
            var dto = new IncidentDto
            {
                Id = report.Id,
                TicketCode = report.TicketCode,
                RoomId = report.RoomId,
                RoomNumber = report.Room?.RoomNumber,
                BuildingCode = report.Room?.Building?.Code,
                ReporterId = report.ReporterId,
                ReporterName = report.Reporter?.FullName,
                ReporterStudentCode = report.Reporter?.StudentCode,
                CategoryId = report.CategoryId,
                CategoryName = report.Category?.Name,
                Description = report.Description,
                Status = report.Status,
                AutoPriority = report.AutoPriority,
                FinalPriority = report.FinalPriority,
                CreatedAt = report.CreatedAt,
                UpdatedAt = report.UpdatedAt,
                ClosedAt = report.ClosedAt,
                FixedAt = report.FixedAt,
                ReviewDeadlineAt = report.ReviewDeadlineAt,
                ContractorName = report.ContractorName,
                TechnicianNote = report.TechnicianNote,
                ScheduledDate = report.ScheduledDate,
                StudentFeedback = report.StudentFeedback,
                RowVersion = Convert.ToBase64String(report.RowVersion)
            };
            await notifications.DispatchIncidentStatusChangedAsync(dto, "Phiếu tự động đóng sau 48 giờ không có phản hồi.", cancellationToken);
        }

        logger.LogInformation("Automatically closed {ReportCount} incident reports after the 48-hour review period.", expired.Count);
    }
}
