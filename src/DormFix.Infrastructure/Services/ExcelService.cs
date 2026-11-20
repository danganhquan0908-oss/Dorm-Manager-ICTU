using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using DormFix.Application.DTOs.Residents;
using DormFix.Application.Interfaces;

namespace DormFix.Infrastructure.Services;

/// <summary>
/// Reads the first worksheet of an .xlsx workbook without accepting macros or external links.
/// </summary>
public sealed class ExcelService : IResidentWorkbookReader
{
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public async Task<IReadOnlyList<ResidentImportRow>> ReadAsync(Stream workbook, CancellationToken cancellationToken = default)
    {
        using var archive = new ZipArchive(workbook, ZipArchiveMode.Read, leaveOpen: true);
        var sharedStrings = await ReadSharedStringsAsync(archive, cancellationToken);
        var worksheetPath = await GetFirstWorksheetPathAsync(archive, cancellationToken);
        var worksheet = await ReadXmlAsync(archive, worksheetPath, cancellationToken)
            ?? throw new InvalidDataException("Tệp Excel không có worksheet đầu tiên.");

        var sheetRows = worksheet.Root?.Element(Spreadsheet + "sheetData")?.Elements(Spreadsheet + "row").ToArray()
            ?? Array.Empty<XElement>();
        if (sheetRows.Length < 2) throw new InvalidDataException("Tệp Excel cần có hàng tiêu đề và ít nhất một hàng dữ liệu.");

        var headerCells = ReadRowCells(sheetRows[0], sharedStrings);
        var headers = headerCells.ToDictionary(pair => NormalizeHeader(pair.Value), pair => pair.Key);
        var required = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["studentCode"] = ["mssv", "masinhvien", "studentcode"],
            ["fullName"] = ["hovaten", "hoten", "fullname"],
            ["gender"] = ["gioitinh", "gender"],
            ["dateOfBirth"] = ["ngaysinh", "dateofbirth"],
            ["phone"] = ["sodienthoai", "dienthoai", "phone", "phonenumber"],
            ["email"] = ["email", "thudientu"],
            ["nationality"] = ["quoctich", "nationality"],
            ["buildingCode"] = ["toanha", "matoa", "building", "buildingcode"],
            ["roomNumber"] = ["sophong", "phong", "room", "roomnumber"],
            ["startDate"] = ["ngayvao", "ngaybatdau", "startdate"],
            ["endDate"] = ["ngayketthuc", "ngayra", "enddate"]
        };
        var columns = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (field, aliases) in required)
        {
            var header = aliases.FirstOrDefault(headers.ContainsKey);
            if (header is null)
            {
                if (field == "endDate") continue;
                throw new InvalidDataException($"Thiếu cột bắt buộc trong tệp Excel: {aliases[0]}.");
            }
            columns[field] = headers[header];
        }

        var result = new List<ResidentImportRow>();
        foreach (var row in sheetRows.Skip(1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var values = ReadRowCells(row, sharedStrings);
            if (values.Values.All(string.IsNullOrWhiteSpace)) continue;
            var rowNumber = int.TryParse((string?)row.Attribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedRow)
                ? parsedRow
                : result.Count + 2;
            string Value(string field) => columns.TryGetValue(field, out var column) && values.TryGetValue(column, out var value) ? value.Trim() : string.Empty;

            result.Add(new ResidentImportRow
            {
                RowNumber = rowNumber,
                StudentCode = Value("studentCode"),
                FullName = Value("fullName"),
                Gender = Value("gender"),
                DateOfBirth = Value("dateOfBirth"),
                Phone = Value("phone"),
                Email = Value("email"),
                Nationality = Value("nationality"),
                BuildingCode = Value("buildingCode"),
                RoomNumber = Value("roomNumber"),
                StartDate = Value("startDate"),
                EndDate = Value("endDate")
            });
        }

        return result;
    }

    private static async Task<IReadOnlyList<string>> ReadSharedStringsAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        var document = await ReadXmlAsync(archive, "xl/sharedStrings.xml", cancellationToken);
        if (document?.Root is null) return Array.Empty<string>();
        return document.Root.Elements(Spreadsheet + "si")
            .Select(item => string.Concat(item.Descendants(Spreadsheet + "t").Select(text => text.Value)))
            .ToArray();
    }

    private static async Task<string> GetFirstWorksheetPathAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        var workbook = await ReadXmlAsync(archive, "xl/workbook.xml", cancellationToken);
        var relationshipId = (string?)workbook?.Root?.Element(Spreadsheet + "sheets")?.Elements(Spreadsheet + "sheet").FirstOrDefault()?.Attribute(Relationships + "id");
        if (relationshipId is null) return "xl/worksheets/sheet1.xml";

        var relationships = await ReadXmlAsync(archive, "xl/_rels/workbook.xml.rels", cancellationToken);
        XNamespace packageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
        var target = (string?)relationships?.Root?.Elements(packageRelationships + "Relationship")
            .FirstOrDefault(relation => (string?)relation.Attribute("Id") == relationshipId)?.Attribute("Target");
        if (string.IsNullOrWhiteSpace(target)) return "xl/worksheets/sheet1.xml";
        return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target.TrimStart('.', '/');
    }

    private static async Task<XDocument?> ReadXmlAsync(ZipArchive archive, string path, CancellationToken cancellationToken)
    {
        var entry = archive.GetEntry(path.Replace('\\', '/'));
        if (entry is null) return null;
        await using var stream = entry.Open();
        var settings = new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 50_000_000
        };
        using var reader = XmlReader.Create(stream, settings);
        return await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken);
    }

    private static Dictionary<int, string> ReadRowCells(XElement row, IReadOnlyList<string> sharedStrings)
    {
        var result = new Dictionary<int, string>();
        foreach (var cell in row.Elements(Spreadsheet + "c"))
        {
            var reference = (string?)cell.Attribute("r");
            if (reference is null) continue;
            var column = ColumnNumber(reference);
            var type = (string?)cell.Attribute("t");
            var value = type switch
            {
                "s" when int.TryParse(cell.Element(Spreadsheet + "v")?.Value, out var index) && index >= 0 && index < sharedStrings.Count => sharedStrings[index],
                "inlineStr" => string.Concat(cell.Descendants(Spreadsheet + "t").Select(text => text.Value)),
                _ => cell.Element(Spreadsheet + "v")?.Value ?? string.Empty
            };
            result[column] = value;
        }
        return result;
    }

    private static int ColumnNumber(string cellReference)
    {
        var number = 0;
        foreach (var character in cellReference.TakeWhile(char.IsLetter))
        {
            number = number * 26 + char.ToUpperInvariant(character) - 'A' + 1;
        }
        return number - 1;
    }

    private static string NormalizeHeader(string value)
    {
        var normalized = value.Trim().Normalize(NormalizationForm.FormD);
        return string.Concat(normalized
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .Where(char.IsLetterOrDigit))
            .ToLowerInvariant();
    }
}
