using DormFix.Application.Services;

namespace DormFix.Api.BackgroundServices;

/// <summary>
/// Periodically dispatches 3-day pre-expiry parking reminder emails to residents with active MPS contracts (FR-017, T060).
/// Deduplicates per contract EndDate and safely retries transient SMTP failures without sending duplicates.
/// </summary>
public sealed class ParkingExpiryReminderWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<ParkingExpiryReminderWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        do
        {
            try
            {
                await RunReminderCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Parking 3-day expiry reminder cycle failed; retrying on the next scheduled tick.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunReminderCycleAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var parkingService = scope.ServiceProvider.GetRequiredService<ParkingService>();
        var todayVn = ParkingService.GetVietnamToday();
        var summary = await parkingService.SendDueExpiryRemindersAsync(todayVn, cancellationToken);

        if (summary.SentCount > 0 || summary.FailedCount > 0)
        {
            logger.LogInformation(
                "Parking 3-day expiry reminder cycle for EndDate {TargetEndDate}: eligible={EligibleCount}, sent={SentCount}, failed={FailedCount}.",
                summary.TargetEndDate.ToString("yyyy-MM-dd"),
                summary.EligibleCount,
                summary.SentCount,
                summary.FailedCount);
        }
    }
}
