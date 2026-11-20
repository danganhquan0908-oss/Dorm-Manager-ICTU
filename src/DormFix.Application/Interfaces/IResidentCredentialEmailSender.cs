namespace DormFix.Application.Interfaces;

public interface IResidentCredentialEmailSender
{
    bool IsConfigured { get; }
    Task SendInitialCredentialAsync(string email, string studentCode, string temporaryPassword, CancellationToken cancellationToken = default);
}
