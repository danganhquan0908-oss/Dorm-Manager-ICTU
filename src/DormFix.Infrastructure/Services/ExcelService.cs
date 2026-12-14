using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DormFix.Application.DTOs.Residents;
using DormFix.Application.Interfaces;

namespace DormFix.Infrastructure.Services;

/// <summary>
/// Reads a resident roster worksheet from an .xlsx workbook without accepting macros or external links.
/// </summary>
public sealed class ExcelService : IResidentWorkbookReader
{
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public async Task<IReadOnlyList<ResidentImportRow>> ReadAsync(Stream workbook, CancellationToken cancellationToken = default)
    {
        using var archive = new ZipArchive(workbook, ZipArchiveMode.Read, leaveOpen: true);
        var sharedStrings = await ReadSharedStringsAsync(archive, cancellationToken);
        var sheets = await GetWorksheetPathsAsync(archive, cancellationToken);
        var orderedSheets = sheets
            .OrderByDescending(sheet => NormalizeHeader(sheet.Name) == "danhsachtong")
            .ToArray();

        WorksheetRows? selectedSheet = null;
        string? headerError = null;
        foreach (var sheet in orderedSheets)
        {
            var worksheet = await ReadXmlAsync(archive, sheet.Path, cancellationToken);
            var sheetRows = worksheet?.Root?.Element(Spreadsheet + "sheetData")?.Elements(Spreadsheet + "row").ToArray()
                ?? Array.Empty<XElement>();
            for (var rowIndex = 0; rowIndex < sheetRows.Length; rowIndex++)
            {
                var headerCells = ReadRowCells(sheetRows[rowIndex], sharedStrings);
                if (!IsResidentHeaderCandidate(headerCells)) continue;

                try
                {
                    var layout = BuildHeaderLayout(headerCells, rowIndex);
                    if (layout is null) continue;

                    var candidate = new WorksheetRows(sheetRows, layout);
                    if (layout.IsRosterLayout)
                    {
                        selectedSheet = candidate;
                        break;
                    }
                    selectedSheet ??= candidate;
                }
                catch (InvalidDataException exception)
                {
                    headerError ??= exception.Message;
                }
            }

            if (selectedSheet?.Layout.IsRosterLayout == true) break;
        }

        if (selectedSheet is null)
        {
            if (headerError is not null) throw new InvalidDataException(headerError);
            throw new InvalidDataException("Không tìm thấy trang tính có tiêu đề danh sách cư dân hợp lệ.");
        }

        var sheetRowsToRead = selectedSheet.Rows;
        var layoutToRead = selectedSheet.Layout;
        if (sheetRowsToRead.Length <= layoutToRead.HeaderRowIndex + 1)
            throw new InvalidDataException("Tệp Excel cần có hàng tiêu đề và ít nhất một hàng dữ liệu.");

        var result = new List<ResidentImportRow>();
        var carriedBuildingCode = string.Empty;
        var carriedRoomNumber = string.Empty;
        int? carriedRoomCapacity = null;
        bool? carriedHasAirConditioner = null;
        bool? carriedHasWaterHeater = null;
        foreach (var row in sheetRowsToRead.Skip(layoutToRead.HeaderRowIndex + 1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var values = ReadRowCells(row, sharedStrings);
            if (values.Values.All(string.IsNullOrWhiteSpace)) continue;

            if (layoutToRead.IsRosterLayout)
            {
                if (values.TryGetValue(layoutToRead.Columns["buildingCode"], out var buildingCode)
                    && !string.IsNullOrWhiteSpace(buildingCode))
                    carriedBuildingCode = buildingCode.Trim();
                if (values.TryGetValue(layoutToRead.Columns["roomNumber"], out var roomNumber)
                    && !string.IsNullOrWhiteSpace(roomNumber))
                {
                    carriedRoomNumber = NormalizeRosterRoom(roomNumber);
                    carriedRoomCapacity = ParseRoomCapacity(roomNumber);
                    var (hasAc, hasWh) = ParseRoomAmenities(roomNumber);
                    if (carriedBuildingCode.Equals("A1", StringComparison.OrdinalIgnoreCase))
                    {
                        hasAc = true;
                        hasWh = true;
                    }
                    carriedHasAirConditioner = hasAc;
                    carriedHasWaterHeater = hasWh;
                }
            }

            var rowNumber = int.TryParse((string?)row.Attribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedRow)
                ? parsedRow
                : result.Count + 2;
            string Value(string field) => layoutToRead.Columns.TryGetValue(field, out var column) && values.TryGetValue(column, out var value) ? value.Trim() : string.Empty;
            var studentCode = Value("studentCode");
            var fullName = Value("fullName");
            var dateOfBirth = Value("dateOfBirth");
            var phone = Value("phone");
            var email = Value("email");
            var gender = Value("gender");
            if (layoutToRead.IsRosterLayout)
            {
                var markedMale = IsGenderMarker(Value("maleGenderMarker"));
                var markedFemale = IsGenderMarker(Value("femaleGenderMarker"));
                gender = markedMale == markedFemale ? string.Empty : markedMale ? "Nam" : "Nữ";
            }

            if (IsNonStudentPlaceholderOrSummaryRow(fullName, studentCode, dateOfBirth, phone, email, gender))
                continue;

            var emailAutoGenerated = string.IsNullOrWhiteSpace(email)
                || email.Equals("anonymous", StringComparison.OrdinalIgnoreCase);
            var resolvedEmail = emailAutoGenerated
                ? (string.IsNullOrWhiteSpace(studentCode) ? string.Empty : $"{studentCode.Trim()}@ms.ictu.edu.vn")
                : email;

            bool? rowHasAirConditioner = carriedHasAirConditioner;
            bool? rowHasWaterHeater = carriedHasWaterHeater;
            if (!layoutToRead.IsRosterLayout)
            {
                var rawRoom = Value("roomNumber");
                if (layoutToRead.Columns.ContainsKey("amenities"))
                {
                    var (hasAc, hasWh) = ParseRoomAmenities($"{Value("amenities")} {rawRoom}");
                    rowHasAirConditioner = hasAc;
                    rowHasWaterHeater = hasWh;
                }
                else
                {
                    var (hasAc, hasWh) = ParseRoomAmenities(rawRoom);
                    if (hasAc || hasWh)
                    {
                        rowHasAirConditioner = hasAc;
                        rowHasWaterHeater = hasWh;
                    }
                    else
                    {
                        rowHasAirConditioner = null;
                        rowHasWaterHeater = null;
                    }
                }
            }

            result.Add(new ResidentImportRow
            {
                RowNumber = rowNumber,
                StudentCode = studentCode,
                FullName = fullName,
                Gender = gender,
                DateOfBirth = dateOfBirth,
                Phone = phone,
                Email = resolvedEmail,
                EmailAutoGenerated = emailAutoGenerated,
                Nationality = Value("nationality"),
                Cccd = Value("cccd"),
                Hometown = Value("hometown"),
                Ethnicity = Value("ethnicity"),
                ParentName = Value("parentName"),
                ParentPhone = Value("parentPhone"),
                BuildingCode = layoutToRead.IsRosterLayout ? carriedBuildingCode : Value("buildingCode"),
                RoomNumber = layoutToRead.IsRosterLayout ? carriedRoomNumber : Value("roomNumber"),
                RoomCapacity = layoutToRead.IsRosterLayout ? carriedRoomCapacity : ParseRoomCapacity(Value("roomNumber")),
                HasAirConditioner = rowHasAirConditioner,
                HasWaterHeater = rowHasWaterHeater,
                IsRoomRosterSync = layoutToRead.IsRosterLayout,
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

    private static readonly IReadOnlyDictionary<string, string[]> HeaderAliases = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["studentCode"] = ["mssv", "masinhvien", "studentcode", "masv"],
        ["fullName"] = ["hovaten", "hoten", "fullname", "hovatensinhvien"],
        ["gender"] = ["gioitinh", "gender"],
        ["dateOfBirth"] = ["ngaysinh", "dateofbirth", "ngaythangnamsinh"],
        ["phone"] = ["sodienthoai", "dienthoai", "phone", "phonenumber", "sodt", "sdt", "sdtsinhvien", "sodienthoaisinhvien", "sodienthoaicanhan"],
        ["email"] = ["email", "emailaddress", "diachiemail", "emailsinhvien", "thudientu"],
        ["nationality"] = ["quoctich", "nationality"],
        ["cccd"] = ["cccd", "socccd", "cmnd", "socmnd", "cmtnd", "cccdcmnd", "cancuoccongdan", "cmtndthecancuoccongdan", "thecancuoccongdan"],
        ["hometown"] = ["quequan", "diachi", "hometown", "noio"],
        ["ethnicity"] = ["dantoc", "ethnicity"],
        ["parentName"] = ["hotenphuhuynh", "tenphuhuynh", "phuhuynh", "parentname"],
        ["parentPhone"] = ["sdtphuhuynh", "sodtphuhuynh", "dienthoaiphuhuynh", "sodienthoaiphuhuynh", "parentphone"],
        ["buildingCode"] = ["toanha", "toa", "matoa", "building", "buildingcode", "nha"],
        ["roomNumber"] = ["sophong", "phong", "room", "roomnumber", "p"],
        ["amenities"] = ["tiennghi", "tienich", "thietbiphong", "amenities"],
        ["startDate"] = ["ngayvao", "ngaybatdau", "startdate"],
        ["endDate"] = ["ngayketthuc", "ngayra", "enddate"]
    };

    private static bool IsResidentHeaderCandidate(IReadOnlyDictionary<int, string> cells)
    {
        var normalized = cells.Values.Select(NormalizeHeader).Where(value => value.Length > 0).ToArray();
        // Student code is distinctive enough to route incomplete resident headers
        // through BuildHeaderLayout, where the missing field is reported explicitly.
        return HeaderAliases["studentCode"].Any(normalized.Contains);
    }

    private static HeaderLayout? BuildHeaderLayout(
        IReadOnlyDictionary<int, string> cells,
        int headerRowIndex)
    {
        var normalizedCells = cells
            .Select(pair => (Column: pair.Key, Raw: pair.Value, Normalized: NormalizeHeader(pair.Value)))
            .Where(cell => cell.Normalized.Length > 0)
            .ToArray();
        var duplicate = normalizedCells
            .GroupBy(cell => cell.Normalized, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            throw new InvalidDataException($"Tiêu đề cột '{duplicate.Key}' bị trùng sau khi chuẩn hóa trong tệp Excel.");

        var headers = normalizedCells.ToDictionary(cell => cell.Normalized, cell => cell.Column, StringComparer.Ordinal);
        var columns = new Dictionary<string, int>(StringComparer.Ordinal);
        int? FindColumn(string field)
        {
            var alias = HeaderAliases[field].FirstOrDefault(headers.ContainsKey);
            return alias is null ? null : headers[alias];
        }

        // Match the roster by its distinctive header signature; workbook copies may rename the sheet tab.
        var isRosterLayout = headers.ContainsKey("masv")
            && headers.ContainsKey("nha")
            && headers.ContainsKey("p")
            && headers.ContainsKey("ngaythangnamsinh")
            && headers.ContainsKey("sodt")
            && headers.ContainsKey("nam")
            && headers.ContainsKey("nu");

        foreach (var field in new[] { "studentCode", "fullName", "gender", "dateOfBirth", "phone", "buildingCode", "roomNumber" })
        {
            var column = FindColumn(field);
            if (column.HasValue)
            {
                columns[field] = column.Value;
                continue;
            }

            if (isRosterLayout && field == "fullName")
            {
                columns[field] = headers["p"] + 1;
                continue;
            }
            if (isRosterLayout && field == "gender") continue;

            var example = field switch
            {
                "studentCode" => "MSSV",
                "fullName" => "Họ và tên",
                "gender" => "Giới tính",
                "dateOfBirth" => "Ngày sinh",
                "phone" => "Số điện thoại",
                "buildingCode" => "Tòa nhà",
                "roomNumber" => "Số phòng",
                _ => field
            };
            throw new InvalidDataException($"Thiếu cột bắt buộc trong tệp Excel: {example}.");
        }

        foreach (var field in new[] { "email", "nationality", "cccd", "hometown", "ethnicity", "parentName", "parentPhone", "amenities", "startDate", "endDate" })
        {
            var column = FindColumn(field);
            if (column.HasValue) columns[field] = column.Value;
        }

        if (isRosterLayout)
        {
            columns["maleGenderMarker"] = headers["nam"];
            columns["femaleGenderMarker"] = headers["nu"];
            if (!columns.ContainsKey("hometown") && columns.TryGetValue("cccd", out var cccdCol))
            {
                var nextCol = cccdCol + 1;
                if (!columns.Values.Contains(nextCol))
                    columns["hometown"] = nextCol;
            }
        }

        return new HeaderLayout(headerRowIndex, columns, isRosterLayout);
    }

    private static bool IsGenderMarker(string value) => value.Trim().Equals("x", StringComparison.OrdinalIgnoreCase);

    private static bool IsNonStudentPlaceholderOrSummaryRow(
        string fullName,
        string studentCode,
        string dateOfBirth,
        string phone,
        string email,
        string gender)
    {
        // Vacant bed/room-header placeholder row or numeric footer totals row (e.g. Nam=706, Nu=382).
        if (string.IsNullOrWhiteSpace(fullName)
            && string.IsNullOrWhiteSpace(studentCode)
            && string.IsNullOrWhiteSpace(dateOfBirth)
            && string.IsNullOrWhiteSpace(phone)
            && string.IsNullOrWhiteSpace(email)
            && string.IsNullOrWhiteSpace(gender))
            return true;

        if (string.IsNullOrWhiteSpace(studentCode)
            && string.IsNullOrWhiteSpace(dateOfBirth)
            && string.IsNullOrWhiteSpace(phone)
            && !string.IsNullOrWhiteSpace(fullName))
        {
            var normalizedName = NormalizeHeader(fullName);
            if (normalizedName is "tong" or "tongcong" or "tongso")
                return true;
        }

        return false;
    }

    public static string NormalizeRosterRoom(string value)
    {
        var firstLabel = value
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Split(['\n', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(label => label.Length > 0)
            ?? string.Empty;
        if (firstLabel.Length == 0) return string.Empty;

        var roomMatch = Regex.Match(firstLabel, @"\bP\s*(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (roomMatch.Success) return $"P{roomMatch.Groups[1].Value}";

        var ascii = RemoveDiacritics(firstLabel).ToUpperInvariant();
        var withoutBuildingPrefix = Regex.Replace(ascii, @"^A\d+\s*[-_.\s]\s*", string.Empty, RegexOptions.CultureInvariant);
        var withoutOccupancy = Regex.Replace(withoutBuildingPrefix, @"\s+\d+\s*/\s*\d+.*$", string.Empty, RegexOptions.CultureInvariant).Trim();

        if (Regex.IsMatch(withoutOccupancy, @"^TH\s+TO(?:\s+A\d+)?$", RegexOptions.CultureInvariant))
            return "TH TO";
        if (Regex.IsMatch(withoutOccupancy, @"^TH\s+(?:BE|NHO)(?:\s+A\d+)?$", RegexOptions.CultureInvariant))
            return "TH BE";

        var basementMatch = Regex.Match(withoutOccupancy, @"^TH\s*([12])?\s*(A\d+)?(?:\s|$)", RegexOptions.CultureInvariant);
        if (basementMatch.Success)
            return $"TH{basementMatch.Groups[1].Value}{basementMatch.Groups[2].Value}";

        return firstLabel;
    }

    public static int? ParseRoomCapacity(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var fractionMatch = Regex.Match(value, @"\d+\s*/\s*(\d+)", RegexOptions.CultureInvariant);
        if (fractionMatch.Success
            && int.TryParse(fractionMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var cap)
            && cap is >= 1 and <= 8)
            return cap;

        // Handle shorthand cells like "P63\nĐH/6" where numerator was omitted before "/<capacity>".
        var slashCapMatch = Regex.Match(value, @"/\s*(\d+)\b", RegexOptions.CultureInvariant);
        if (slashCapMatch.Success
            && int.TryParse(slashCapMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var shortCap)
            && shortCap is >= 1 and <= 8)
            return shortCap;

        return null;
    }

    public static (bool HasAirConditioner, bool HasWaterHeater) ParseRoomAmenities(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return (false, false);

        var ascii = RemoveDiacritics(value).ToUpperInvariant();
        var hasAc = Regex.IsMatch(ascii, @"\b(?:DHNL|NLDH|DH)\b", RegexOptions.CultureInvariant)
            || ascii.Contains("DIEU HOA", StringComparison.Ordinal);
        var hasWh = Regex.IsMatch(ascii, @"\b(?:DHNL|NLDH|NL)\b", RegexOptions.CultureInvariant)
            || ascii.Contains("NONG LANH", StringComparison.Ordinal);
        return (hasAc, hasWh);
    }

    private static string RemoveDiacritics(string value)
    {
        var normalized = value.Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(character);
        }
        return builder.ToString();
    }

    private static async Task<IReadOnlyList<WorksheetPath>> GetWorksheetPathsAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        var workbook = await ReadXmlAsync(archive, "xl/workbook.xml", cancellationToken);
        var worksheetElements = workbook?.Root?.Element(Spreadsheet + "sheets")?.Elements(Spreadsheet + "sheet").ToArray()
            ?? Array.Empty<XElement>();
        if (worksheetElements.Length == 0) throw new InvalidDataException("Tệp Excel không có worksheet hợp lệ.");

        var relationships = await ReadXmlAsync(archive, "xl/_rels/workbook.xml.rels", cancellationToken);
        XNamespace packageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
        var relationshipById = relationships?.Root?.Elements(packageRelationships + "Relationship")
            .Where(relation => (string?)relation.Attribute("TargetMode") != "External")
            .Where(relation => !string.IsNullOrWhiteSpace((string?)relation.Attribute("Id")))
            .ToDictionary(relation => (string)relation.Attribute("Id")!, StringComparer.Ordinal)
            ?? new Dictionary<string, XElement>(StringComparer.Ordinal);

        return worksheetElements
            .Select(sheet =>
            {
                var relationshipId = (string?)sheet.Attribute(Relationships + "id");
                if (relationshipId is null || !relationshipById.TryGetValue(relationshipId, out var relationship)) return null;
                var target = (string?)relationship.Attribute("Target");
                if (string.IsNullOrWhiteSpace(target)) return null;
                return new WorksheetPath((string?)sheet.Attribute("name") ?? string.Empty, ResolveWorksheetPath(target));
            })
            .Where(sheet => sheet is not null)
            .Cast<WorksheetPath>()
            .ToArray();
    }

    private static string ResolveWorksheetPath(string target)
    {
        var rooted = target.StartsWith("/", StringComparison.Ordinal)
            ? target.TrimStart('/')
            : $"xl/{target}";
        var parts = new List<string>();
        foreach (var part in rooted.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(part);
        }
        return string.Join("/", parts);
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
        var normalized = value.Trim().Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        return string.Concat(normalized
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .Where(char.IsLetterOrDigit))
            .ToLowerInvariant();
    }

    private sealed record WorksheetPath(string Name, string Path);
    private sealed record HeaderLayout(int HeaderRowIndex, Dictionary<string, int> Columns, bool IsRosterLayout);
    private sealed record WorksheetRows(XElement[] Rows, HeaderLayout Layout);
}
