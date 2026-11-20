namespace DormFix.Application.DTOs.Residents;

public sealed class ResidentImportIssueDto
{
    public int RowNumber { get; init; }
    public string StudentCode { get; init; } = string.Empty;
    public string ErrorCode { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}
