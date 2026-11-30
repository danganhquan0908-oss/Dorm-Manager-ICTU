namespace DormFix.Application.Interfaces;

/// <summary>
/// Sends 3-day pre-expiry parking contract reminder emails to resident student emails (FR-017, T060).
/// </summary>
public interface IParkingExpiryEmailSender
{
    bool IsConfigured { get; }

    Task SendParkingExpiryReminderAsync(
        string email,
        string studentCode,
        string fullName,
        string licensePlate,
        DateOnly endDate,
        decimal monthlyFee,
        string sePayMemo,
        CancellationToken cancellationToken = default);
}
