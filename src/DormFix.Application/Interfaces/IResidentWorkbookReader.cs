using DormFix.Application.DTOs.Residents;

namespace DormFix.Application.Interfaces;

public interface IResidentWorkbookReader
{
    Task<IReadOnlyList<ResidentImportRow>> ReadAsync(Stream workbook, CancellationToken cancellationToken = default);
}
