namespace DormFix.Application.DTOs.Residents;

public sealed class ResidentImportCommitResult
{
    public int CreatedRows { get; init; }
    public int UpdatedRows { get; init; }
    public int CredentialEmailsSent { get; init; }
    public IReadOnlyList<string> FailedCredentialEmails { get; init; } = Array.Empty<string>();
}
