using DormFix.Api.Services;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Api.BackgroundServices;

/// <summary>
/// Periodically deletes video attachments belonging to closed or rejected incident reports
/// once they pass the retention window (default 30 days) so Cloudinary Free storage stays bounded.
/// Image attachments and ticket records remain intact.
/// </summary>
public sealed class IncidentVideoRetentionWorker(
    IServiceScopeFactory scopeFactory,
    IncidentAttachmentStorage attachmentStorage,
    IConfiguration configuration,
    ILogger<IncidentVideoRetentionWorker> logger) : BackgroundService
{
    public const int DefaultRetentionDays = 30;
    private static readonly TimeSpan PollInterval = TimeSpan.FromHours(6);

    private int RetentionDays => Math.Max(1, configuration.GetValue("Storage:VideoRetentionDays", DefaultRetentionDays));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        do
        {
            try
            {
                await CleanupExpiredVideosAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Incident video retention cleanup failed; retrying on next cycle.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<int> CleanupExpiredVideosAsync(DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var cutoffUtc = nowUtc.AddDays(-RetentionDays);

        await using var scope = scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();

        var expiredVideos = await context.ReportAttachments
            .Include(a => a.IncidentReport)
            .Where(a => a.MediaType.StartsWith("video/")
                && a.IncidentReport != null
                && (a.IncidentReport.Status == IncidentStatus.Closed || a.IncidentReport.Status == IncidentStatus.Rejected)
                && (a.IncidentReport.ClosedAt ?? a.IncidentReport.UpdatedAt ?? a.IncidentReport.CreatedAt) <= cutoffUtc)
            .ToListAsync(cancellationToken);

        if (expiredVideos.Count == 0)
            return 0;

        foreach (var attachment in expiredVideos)
        {
            if (!string.IsNullOrWhiteSpace(attachment.StorageKey))
            {
                try
                {
                    await attachmentStorage.DeleteAsync(attachment.StorageKey, cancellationToken);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not delete expired video storage key {StorageKey} for attachment #{AttachmentId}.",
                        attachment.StorageKey, attachment.Id);
                }
            }

            context.ReportAttachments.Remove(attachment);
        }

        await context.SaveChangesAsync(cancellationToken);
        logger.LogInformation(
            "Cleaned up {Count} expired incident video attachment(s) older than {RetentionDays} days after ticket closure.",
            expiredVideos.Count, RetentionDays);

        return expiredVideos.Count;
    }
}
