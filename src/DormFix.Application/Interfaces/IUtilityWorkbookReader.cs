using DormFix.Application.DTOs.Billing;

namespace DormFix.Application.Interfaces;

/// <summary>
/// Reads KTX utility billing spreadsheets (.xlsx, .csv, and text-based .pdf exports) and generates official Excel templates.
/// </summary>
public interface IUtilityWorkbookReader
{
    Task<ParsedUtilityWorkbook> ReadAsync(Stream fileStream, string fileName, CancellationToken cancellationToken = default);

    byte[] GenerateOfficialTemplateXlsx(
        IReadOnlyList<UtilityTemplateRoomItem> rooms,
        int periodMonth,
        int periodYear);
}
