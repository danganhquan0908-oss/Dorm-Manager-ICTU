using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DormFix.Application.DTOs.Billing;
using DormFix.Application.Interfaces;

namespace DormFix.Infrastructure.Services;

/// <summary>
/// Parses KTX utility billing files (.xlsx, .csv, and text-based Excel-exported .pdf) without external packages,
/// and generates official 14-column KTX Excel templates with merged headers and formulas.
/// </summary>
public sealed partial class UtilityWorkbookReader : IUtilityWorkbookReader
{
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    [GeneratedRegex(@"(?:thang|ky|t)\s*0?(\d{1,2})\s*[/\-\._]\s*(20\d{2})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PeriodRegex();

    [GeneratedRegex(@"\b0?([1-9]|1[0-2])\s*[/\-\._]\s*(20\d{2})\b", RegexOptions.CultureInvariant)]
    private static partial Regex LoosePeriodRegex();

    [GeneratedRegex(@"^A(?:[1-9]|1[0-9]|20)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BuildingCodeRegex();

    [GeneratedRegex(@"([A-Z]+)(\d+):([A-Z]+)(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MergeRefRegex();

    [GeneratedRegex(@"^(\d{1,3}(?:\.\d{3})+)$", RegexOptions.CultureInvariant)]
    private static partial Regex VietnameseDotThousandsRegex();

    [GeneratedRegex(@"^(\d{1,3}(?:,\d{3})+)$", RegexOptions.CultureInvariant)]
    private static partial Regex CommaThousandsRegex();

    public async Task<ParsedUtilityWorkbook> ReadAsync(Stream fileStream, string fileName, CancellationToken cancellationToken = default)
    {
        var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        return ext switch
        {
            ".xlsx" => await ReadXlsxAsync(fileStream, fileName ?? "utility.xlsx", cancellationToken),
            ".csv" => await ReadCsvAsync(fileStream, fileName ?? "utility.csv", cancellationToken),
            ".pdf" => await ReadPdfAsync(fileStream, fileName ?? "utility.pdf", cancellationToken),
            _ => throw new InvalidDataException("Định dạng tệp không được hỗ trợ. Vui lòng kéo thả tệp Excel (.xlsx), CSV (.csv) hoặc PDF xuất từ Excel (.pdf).")
        };
    }

    private async Task<ParsedUtilityWorkbook> ReadXlsxAsync(Stream stream, string fileName, CancellationToken cancellationToken)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var sharedStrings = await ReadSharedStringsAsync(archive, cancellationToken);
        var worksheetPath = await GetFirstWorksheetPathAsync(archive, cancellationToken);
        var worksheet = await ReadXmlAsync(archive, worksheetPath, cancellationToken)
            ?? throw new InvalidDataException("Tệp Excel không có trang tính (worksheet) hợp lệ.");

        var sheetRows = worksheet.Root?.Element(Spreadsheet + "sheetData")?.Elements(Spreadsheet + "row").ToArray()
            ?? Array.Empty<XElement>();
        if (sheetRows.Length < 2)
            throw new InvalidDataException("Tệp Excel không có đủ dữ liệu bảng điện nước.");

        var grid = new SortedDictionary<int, Dictionary<int, CellValue>>();
        foreach (var row in sheetRows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowNum = int.TryParse((string?)row.Attribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : grid.Count + 1;
            var cells = ReadXlsxRowCells(row, sharedStrings);
            if (cells.Count > 0)
                grid[rowNum] = cells;
        }

        // Expand merged cells so vertically merged building codes (A1..A11) and multi-row headers propagate cleanly
        var mergeCells = worksheet.Root?.Element(Spreadsheet + "mergeCells")?.Elements(Spreadsheet + "mergeCell")
            ?? Enumerable.Empty<XElement>();
        foreach (var merge in mergeCells)
        {
            var range = (string?)merge.Attribute("ref");
            if (string.IsNullOrWhiteSpace(range)) continue;
            var match = MergeRefRegex().Match(range);
            if (!match.Success) continue;

            var startCol = ColumnLettersToIndex(match.Groups[1].Value);
            var startRow = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            var endCol = ColumnLettersToIndex(match.Groups[3].Value);
            var endRow = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);

            if (!grid.TryGetValue(startRow, out var originRow) || !originRow.TryGetValue(startCol, out var originVal))
                continue;
            if (string.IsNullOrWhiteSpace(originVal.Text)) continue;

            // Propagate vertical merges in first 3 columns (Building/Room) and header rows (first 10 rows)
            var maxExpandRow = Math.Min(endRow, startRow + 500);
            for (var r = startRow; r <= maxExpandRow; r++)
            {
                if (!grid.TryGetValue(r, out var targetRow))
                {
                    if (r > 12) continue;
                    targetRow = new Dictionary<int, CellValue>();
                    grid[r] = targetRow;
                }
                for (var c = startCol; c <= Math.Min(endCol, startCol + 20); c++)
                {
                    if (r == startRow && c == startCol) continue;
                    if (r <= 12 || c <= 2)
                    {
                        if (!targetRow.ContainsKey(c) || string.IsNullOrWhiteSpace(targetRow[c].Text))
                            targetRow[c] = originVal;
                    }
                }
            }
        }

        return ParseStructuredGrid(grid, fileName, "XLSX");
    }

    private async Task<ParsedUtilityWorkbook> ReadCsvAsync(Stream stream, string fileName, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var text = await reader.ReadToEndAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException("Tệp CSV rỗng.");

        var delimiter = DetectCsvDelimiter(text);
        var rows = ParseCsvRecords(text, delimiter);
        var grid = new SortedDictionary<int, Dictionary<int, CellValue>>();
        for (var i = 0; i < rows.Count; i++)
        {
            var dict = new Dictionary<int, CellValue>();
            for (var c = 0; c < rows[i].Count; c++)
            {
                var val = rows[i][c].Trim();
                if (!string.IsNullOrEmpty(val))
                    dict[c] = new CellValue(val, IsNumericXml: false);
            }
            if (dict.Count > 0)
                grid[i + 1] = dict;
        }

        return ParseStructuredGrid(grid, fileName, "CSV");
    }

    private static ParsedUtilityWorkbook ParseStructuredGrid(
        SortedDictionary<int, Dictionary<int, CellValue>> grid,
        string fileName,
        string sourceFormat)
    {
        var result = new ParsedUtilityWorkbook
        {
            FileName = fileName,
            SourceFormat = sourceFormat
        };

        // 1. Scan top 12 rows for billing period & tariff header hints
        var topRows = grid.Where(kv => kv.Key <= 12).ToList();
        foreach (var (_, cells) in topRows)
        {
            foreach (var cell in cells.Values)
            {
                var raw = cell.Text.Trim();
                if (string.IsNullOrEmpty(raw)) continue;

                var normalized = RemoveDiacritics(raw);
                if (!result.DetectedPeriodMonth.HasValue)
                {
                    var m = PeriodRegex().Match(normalized);
                    if (m.Success)
                    {
                        result.DetectedPeriodMonth = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                        result.DetectedPeriodYear = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    }
                }

                if (result.ElectricHeaderNote is null && normalized.Contains("gia", StringComparison.OrdinalIgnoreCase) && normalized.Contains("vat", StringComparison.OrdinalIgnoreCase))
                    result.ElectricHeaderNote = CollapseWhitespace(raw);
                if (result.WaterHeaderNote is null && normalized.Contains("11800", StringComparison.OrdinalIgnoreCase))
                    result.WaterHeaderNote = CollapseWhitespace(raw);
                if (result.DrainageHeaderNote is null && normalized.Contains("thoat nuoc", StringComparison.OrdinalIgnoreCase))
                    result.DrainageHeaderNote = CollapseWhitespace(raw);
            }
        }

        if (!result.DetectedPeriodMonth.HasValue)
        {
            var fnMatch = PeriodRegex().Match(RemoveDiacritics(fileName));
            if (!fnMatch.Success)
                fnMatch = LoosePeriodRegex().Match(fileName);
            if (fnMatch.Success)
            {
                result.DetectedPeriodMonth = int.Parse(fnMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                result.DetectedPeriodYear = int.Parse(fnMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            }
        }

        // 2. Locate column mapping (Official 14-column KTX format OR Flat template format)
        var layout = DetectGridColumnMap(grid);
        if (layout is null)
            throw new InvalidDataException("Không nhận diện được cấu trúc cột bảng điện nước. Vui lòng sử dụng mẫu Bảng tổng hợp điện nước KTX (.xlsx/.csv) hoặc tải tệp mẫu từ hệ thống.");

        // 3. Extract room data rows after layout.HeaderEndRow
        string currentBuilding = string.Empty;
        foreach (var (rowNum, cells) in grid)
        {
            if (rowNum <= layout.HeaderEndRow) continue;

            var rawBld = GetCellText(cells, layout.BuildingCol);
            var rawRoom = GetCellText(cells, layout.RoomCol);

            if (!string.IsNullOrWhiteSpace(rawBld))
            {
                var cleanBld = rawBld.Trim().ToUpperInvariant().Replace("TÒA", "", StringComparison.OrdinalIgnoreCase).Replace("TOA", "", StringComparison.OrdinalIgnoreCase).Trim();
                if (BuildingCodeRegex().IsMatch(cleanBld))
                    currentBuilding = cleanBld;
            }

            if (string.IsNullOrWhiteSpace(rawRoom)) continue;
            var normRoom = NormalizeCompact(rawRoom);
            if (normRoom is "p" or "phong" or "tong" or "tongcong" or "cong") continue;

            var elecOld = TryGetInt(cells, layout.ElectricOldCol);
            var elecNew = TryGetInt(cells, layout.ElectricNewCol);
            var waterOld = TryGetInt(cells, layout.WaterOldCol);
            var waterNew = TryGetInt(cells, layout.WaterNewCol);

            // Skip footer/signature/empty decoration rows that have no meter indexes at all
            if (!elecOld.HasValue && !elecNew.HasValue && !waterOld.HasValue && !waterNew.HasValue)
                continue;

            result.Rows.Add(new ParsedUtilitySheetRow
            {
                SourceRowNumber = rowNum,
                RawBuildingCode = string.IsNullOrWhiteSpace(rawBld) ? currentBuilding : rawBld.Trim().ToUpperInvariant(),
                RawRoomLabel = CollapseWhitespace(rawRoom),
                ElectricOldIndex = elecOld,
                ElectricNewIndex = elecNew,
                ElectricConsumption = TryGetDecimal(cells, layout.ElectricConsCol),
                ElectricUnitPrice = TryGetDecimal(cells, layout.ElectricPriceCol),
                ElectricAmount = TryGetDecimal(cells, layout.ElectricAmountCol),
                WaterOldIndex = waterOld,
                WaterNewIndex = waterNew,
                WaterConsumption = TryGetDecimal(cells, layout.WaterConsCol),
                WaterSupplyAmount = TryGetDecimal(cells, layout.WaterSupplyCol),
                WaterDrainageAmount = TryGetDecimal(cells, layout.WaterDrainageCol),
                WaterUnitPrice = TryGetDecimal(cells, layout.WaterPriceCol),
                WaterAmount = TryGetDecimal(cells, layout.WaterAmountCol),
                TotalAmount = TryGetDecimal(cells, layout.TotalAmountCol),
                PaidNote = GetCellText(cells, layout.PaidNoteCol)
            });
        }

        if (result.Rows.Count == 0)
            throw new InvalidDataException("Không tìm thấy dòng chỉ số điện nước phòng nào trong tệp đã tải lên.");

        return result;
    }

    private sealed class GridColumnMap
    {
        public int HeaderEndRow { get; set; }
        public int BuildingCol { get; set; } = -1;
        public int RoomCol { get; set; } = -1;
        public int ElectricOldCol { get; set; } = -1;
        public int ElectricNewCol { get; set; } = -1;
        public int ElectricConsCol { get; set; } = -1;
        public int ElectricPriceCol { get; set; } = -1;
        public int ElectricAmountCol { get; set; } = -1;
        public int WaterOldCol { get; set; } = -1;
        public int WaterNewCol { get; set; } = -1;
        public int WaterConsCol { get; set; } = -1;
        public int WaterSupplyCol { get; set; } = -1;
        public int WaterDrainageCol { get; set; } = -1;
        public int WaterPriceCol { get; set; } = -1;
        public int WaterAmountCol { get; set; } = -1;
        public int TotalAmountCol { get; set; } = -1;
        public int PaidNoteCol { get; set; } = -1;
    }

    private static GridColumnMap? DetectGridColumnMap(SortedDictionary<int, Dictionary<int, CellValue>> grid)
    {
        // Strategy 1: Official KTX formula index row: "1 | 2 | 3=2-1 | 4 | 5=4*3 | 6 | 7 | 8=7-6 | 9 | 10 | 11 | 12=11+5"
        foreach (var (rowNum, cells) in grid.Where(kv => kv.Key <= 15))
        {
            var col3 = cells.FirstOrDefault(c => NormalizeCompact(c.Value.Text) is "3=2-1" or "321");
            var col8 = cells.FirstOrDefault(c => NormalizeCompact(c.Value.Text) is "8=7-6" or "876");
            if (col3.Value is not null && col8.Value is not null)
            {
                var elecConsCol = col3.Key;
                return new GridColumnMap
                {
                    HeaderEndRow = rowNum,
                    BuildingCol = elecConsCol - 4,
                    RoomCol = elecConsCol - 3,
                    ElectricOldCol = elecConsCol - 2,
                    ElectricNewCol = elecConsCol - 1,
                    ElectricConsCol = elecConsCol,
                    ElectricPriceCol = elecConsCol + 1,
                    ElectricAmountCol = elecConsCol + 2,
                    WaterOldCol = col8.Key - 2,
                    WaterNewCol = col8.Key - 1,
                    WaterConsCol = col8.Key,
                    WaterSupplyCol = col8.Key + 1,
                    WaterDrainageCol = col8.Key + 2,
                    WaterAmountCol = col8.Key + 3,
                    TotalAmountCol = col8.Key + 4,
                    PaidNoteCol = col8.Key + 5
                };
            }
        }

        // Strategy 2: Inspect combined header labels across rows 1..10 (supports both official KTX headers without index row and flat tables)
        var maxHeaderRow = Math.Min(10, grid.Keys.DefaultIfEmpty(0).Max());
        var colHeaders = new Dictionary<int, string>();
        var detectedHeaderEnd = 1;

        for (var r = 1; r <= maxHeaderRow; r++)
        {
            if (!grid.TryGetValue(r, out var cells)) continue;
            var hasHeaderKeyword = cells.Values.Any(v =>
            {
                var n = NormalizeCompact(v.Text);
                return n.Contains("chisodau") || n.Contains("chisocuoi") || n.Contains("diencu") || n.Contains("dienmoi") || n.Contains("tongphaithu") || n.Contains("tiendien");
            });
            if (!hasHeaderKeyword) continue;

            detectedHeaderEnd = r;
            foreach (var (col, val) in cells)
            {
                var norm = NormalizeCompact(val.Text);
                if (string.IsNullOrEmpty(norm)) continue;
                colHeaders[col] = colHeaders.TryGetValue(col, out var existing) ? $"{existing}|{norm}" : norm;
            }
        }

        if (colHeaders.Count == 0)
            return null;

        // Check if two "chisodau" columns exist (Official KTX layout without formula row)
        var chiSoDauCols = colHeaders.Where(kv => kv.Value.Contains("chisodau")).Select(kv => kv.Key).OrderBy(c => c).ToList();
        var chiSoCuoiCols = colHeaders.Where(kv => kv.Value.Contains("chisocuoi")).Select(kv => kv.Key).OrderBy(c => c).ToList();
        if (chiSoDauCols.Count >= 2 && chiSoCuoiCols.Count >= 2)
        {
            var eOld = chiSoDauCols[0];
            var wOld = chiSoDauCols[1];
            return new GridColumnMap
            {
                HeaderEndRow = detectedHeaderEnd,
                BuildingCol = FindCol(colHeaders, "d", "day", "toa", "toanha", "matoa", "building") ?? (eOld - 2),
                RoomCol = FindCol(colHeaders, "p", "phong", "sophong", "maphong", "room") ?? (eOld - 1),
                ElectricOldCol = eOld,
                ElectricNewCol = chiSoCuoiCols[0],
                ElectricConsCol = FindColInRange(colHeaders, chiSoCuoiCols[0] + 1, wOld - 1, "sotieuthu", "tieuthu") ?? -1,
                ElectricPriceCol = FindColInRange(colHeaders, chiSoCuoiCols[0] + 1, wOld - 1, "gia", "dongia") ?? -1,
                ElectricAmountCol = FindColInRange(colHeaders, chiSoCuoiCols[0] + 1, wOld - 1, "tongtiendien", "tiendien") ?? -1,
                WaterOldCol = wOld,
                WaterNewCol = chiSoCuoiCols[1],
                WaterConsCol = FindColInRange(colHeaders, chiSoCuoiCols[1] + 1, chiSoCuoiCols[1] + 8, "sotieuthu", "tieuthu") ?? -1,
                WaterSupplyCol = FindColInRange(colHeaders, chiSoCuoiCols[1] + 1, chiSoCuoiCols[1] + 8, "11800", "vat5") ?? -1,
                WaterDrainageCol = FindColInRange(colHeaders, chiSoCuoiCols[1] + 1, chiSoCuoiCols[1] + 8, "thoatnuoc", "1500") ?? -1,
                WaterAmountCol = FindColInRange(colHeaders, chiSoCuoiCols[1] + 1, chiSoCuoiCols[1] + 8, "tongtiennuoc", "tiennuoc") ?? -1,
                TotalAmountCol = FindColInRange(colHeaders, chiSoCuoiCols[1] + 1, chiSoCuoiCols[1] + 10, "tongphaithu", "tongcong") ?? -1,
                PaidNoteCol = FindColInRange(colHeaders, chiSoCuoiCols[1] + 1, chiSoCuoiCols[1] + 12, "danop", "ghichu") ?? -1
            };
        }

        // Strategy 3: Simplified flat header mapping
        var buildingCol = FindCol(colHeaders, "toanha", "matoa", "toa", "day", "d", "buildingcode", "building");
        var roomCol = FindCol(colHeaders, "sophong", "maphong", "phong", "p", "roomnumber", "room");
        var electricOldCol = FindCol(colHeaders, "diencu", "chisodiencu", "chisodiendau", "electricoldindex", "electricold");
        var electricNewCol = FindCol(colHeaders, "dienmoi", "chisodienmoi", "chisodiencuoi", "electricnewindex", "electricnew");
        var waterOldCol = FindCol(colHeaders, "nuoccu", "chisonuoccu", "chisonuocdau", "wateroldindex", "waterold");
        var waterNewCol = FindCol(colHeaders, "nuocmoi", "chisonuocmoi", "chisonuoccuoi", "waternewindex", "waternew");

        if (roomCol is null || electricNewCol is null || waterNewCol is null)
            return null;

        return new GridColumnMap
        {
            HeaderEndRow = detectedHeaderEnd,
            BuildingCol = buildingCol ?? -1,
            RoomCol = roomCol.Value,
            ElectricOldCol = electricOldCol ?? -1,
            ElectricNewCol = electricNewCol.Value,
            ElectricConsCol = FindCol(colHeaders, "tieuthudien", "kwh", "electricconsumption") ?? -1,
            ElectricPriceCol = FindCol(colHeaders, "giadien", "dongiadien", "electricrate", "electricprice") ?? -1,
            ElectricAmountCol = FindCol(colHeaders, "tongtiendien", "tiendien", "electricamount") ?? -1,
            WaterOldCol = waterOldCol ?? -1,
            WaterNewCol = waterNewCol.Value,
            WaterConsCol = FindCol(colHeaders, "tieuthunuoc", "m3", "waterconsumption") ?? -1,
            WaterPriceCol = FindCol(colHeaders, "gianuoc", "dongianuoc", "waterrate", "waterprice") ?? -1,
            WaterAmountCol = FindCol(colHeaders, "tongtiennuoc", "tiennuoc", "wateramount") ?? -1,
            TotalAmountCol = FindCol(colHeaders, "tongphaithu", "tongtien", "tongcong", "totalamount") ?? -1,
            PaidNoteCol = FindCol(colHeaders, "danop", "ghichu", "note") ?? -1
        };
    }

    private static int? FindCol(Dictionary<int, string> headers, params string[] aliases)
    {
        foreach (var alias in aliases)
        {
            foreach (var (col, combined) in headers)
            {
                var parts = combined.Split('|');
                if (parts.Any(p => p == alias || p.Contains(alias, StringComparison.Ordinal)))
                    return col;
            }
        }
        return null;
    }

    private static int? FindColInRange(Dictionary<int, string> headers, int minCol, int maxCol, params string[] aliases)
    {
        foreach (var alias in aliases)
        {
            foreach (var (col, combined) in headers)
            {
                if (col < minCol || col > maxCol) continue;
                var parts = combined.Split('|');
                if (parts.Any(p => p == alias || p.Contains(alias, StringComparison.Ordinal)))
                    return col;
            }
        }
        return null;
    }

    /* ==========================================================================
       PDF TEXT/TABLE EXTRACTOR (Pure C# FlateDecode + ToUnicode CMap + Line Cluster)
       ========================================================================== */
    private async Task<ParsedUtilityWorkbook> ReadPdfAsync(Stream stream, string fileName, CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, cancellationToken);
        var bytes = ms.ToArray();
        if (bytes.Length < 10 || Encoding.ASCII.GetString(bytes, 0, Math.Min(8, bytes.Length)) is not { } hdr || !hdr.StartsWith("%PDF-", StringComparison.Ordinal))
            throw new InvalidDataException("Tệp PDF không hợp lệ.");

        var pdfLines = ExtractPdfLines(bytes);
        if (pdfLines.Count == 0)
            throw new InvalidDataException("Tệp PDF này không chứa dữ liệu văn bản bảng tính (có thể là ảnh scan). Vui lòng tải tệp Excel gốc (.xlsx) hoặc PDF xuất trực tiếp từ Excel.");

        var result = new ParsedUtilityWorkbook
        {
            FileName = fileName,
            SourceFormat = "PDF"
        };

        var fullNormalized = RemoveDiacritics(string.Join("\n", pdfLines.Select(line => line.Text)));
        var periodMatch = PeriodRegex().Match(fullNormalized);
        if (periodMatch.Success)
        {
            result.DetectedPeriodMonth = int.Parse(periodMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            result.DetectedPeriodYear = int.Parse(periodMatch.Groups[2].Value, CultureInfo.InvariantCulture);
        }
        else
        {
            var fnMatch = PeriodRegex().Match(RemoveDiacritics(fileName));
            if (!fnMatch.Success)
                fnMatch = LoosePeriodRegex().Match(fileName);
            if (fnMatch.Success)
            {
                result.DetectedPeriodMonth = int.Parse(fnMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                result.DetectedPeriodYear = int.Parse(fnMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            }
        }

        if (fullNormalized.Contains("2380", StringComparison.OrdinalIgnoreCase) && fullNormalized.Contains("vat 8%", StringComparison.OrdinalIgnoreCase))
            result.ElectricHeaderNote = "Giá 2380+VAT 8%";
        if (fullNormalized.Contains("11800", StringComparison.OrdinalIgnoreCase))
            result.WaterHeaderNote = "Tiêu thụ*11800*VAT 5%";
        if (fullNormalized.Contains("1500", StringComparison.OrdinalIgnoreCase) && fullNormalized.Contains("thoat nuoc", StringComparison.OrdinalIgnoreCase))
            result.DrainageHeaderNote = "DV thoát nước (Tiêu thụ*1500đ*VAT 8%)";

        // Parse each line matching the KTX 12-to-14 token utility row structure
        var rowIndex = 0;
        var invalidUtilityRowCount = 0;
        var buildingLabels = new List<(int PageIndex, double Y, string BuildingCode)>();
        var parsedRows = new List<(ParsedUtilitySheetRow Row, int PageIndex, double Y)>();
        foreach (var pdfLine in pdfLines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = CollapseWhitespace(pdfLine.Text);
            if (string.IsNullOrWhiteSpace(line)) continue;

            if (BuildingCodeRegex().IsMatch(line))
            {
                buildingLabels.Add((pdfLine.PageIndex, pdfLine.Y, line.ToUpperInvariant()));
                continue;
            }

            // Tokenize while keeping compound room labels like "TH bé", "TH to" together
            var tokens = TokenizePdfUtilityLine(line);
            if (tokens.Count == 0) continue;

            var idx = 0;
            if (BuildingCodeRegex().IsMatch(tokens[0]) && tokens.Count > 1)
            {
                buildingLabels.Add((pdfLine.PageIndex, pdfLine.Y, tokens[0].ToUpperInvariant()));
                idx = 1;
            }

            var roomLabel = tokens[idx];
            if (NormalizeCompact(roomLabel) is "1" && tokens.Count > idx + 2 && tokens[idx + 2].Contains('='))
                continue; // skip formula row "1 2 3=2-1 ..."

            // Expected numeric sequence after roomLabel:
            // [0] elecOld, [1] elecNew, [2] elecCons, [3] elecPrice, [4] elecAmount,
            // [5] waterOld, [6] waterNew, [7] waterCons, [8] waterSupply, [9] waterDrainage,
            // ([10] waterAmount optional if blank on negative rows), [last] totalAmount
            var remaining = tokens.Skip(idx + 1).ToList();
            if (!IsPdfUtilityRowCandidate(roomLabel, remaining)) continue;
            // Excel-exported PDFs can place heading fragments on the same reconstructed line as a
            // room row. Ignore those fragments, but require a complete, unambiguous numeric column run.
            remaining = remaining.Where(token => TryParseNumber(token, false, out _)).ToList();
            if (remaining.Count is < 11 or > 12)
            {
                invalidUtilityRowCount++;
                continue;
            }

            if (!TryParseNumber(remaining[0], false, out var eOldDec)
                || !TryParseNumber(remaining[1], false, out var eNewDec)
                || !TryParseNumber(remaining[2], false, out var eConsDec)
                || !TryParseNumber(remaining[3], false, out var ePriceDec)
                || !TryParseNumber(remaining[4], false, out var eAmtDec)
                || !TryParseNumber(remaining[5], false, out var wOldDec)
                || !TryParseNumber(remaining[6], false, out var wNewDec)
                || !TryParseNumber(remaining[7], false, out var wConsDec)
                || !TryParseNumber(remaining[8], false, out var wSupplyDec)
                || !TryParseNumber(remaining[9], false, out var wDrainDec))
            {
                invalidUtilityRowCount++;
                continue;
            }

            if (!TryConvertPdfMeterIndex(eOldDec, out var electricOldIndex)
                || !TryConvertPdfMeterIndex(eNewDec, out var electricNewIndex)
                || !TryConvertPdfMeterIndex(wOldDec, out var waterOldIndex)
                || !TryConvertPdfMeterIndex(wNewDec, out var waterNewIndex))
            {
                invalidUtilityRowCount++;
                continue;
            }

            decimal? wAmt = null;
            decimal? grandTotal = null;
            if (remaining.Count >= 12)
            {
                if (!TryParseNumber(remaining[10], false, out var wTotalDec)
                    || !TryParseNumber(remaining[11], false, out var gTotalDec))
                {
                    invalidUtilityRowCount++;
                    continue;
                }
                wAmt = wTotalDec;
                grandTotal = gTotalDec;
            }
            else if (TryParseNumber(remaining[10], false, out var gOnlyDec))
            {
                wAmt = Math.Max(0m, wSupplyDec + wDrainDec);
                grandTotal = gOnlyDec;
            }
            else
            {
                invalidUtilityRowCount++;
                continue;
            }

            rowIndex++;
            parsedRows.Add((new ParsedUtilitySheetRow
            {
                SourceRowNumber = rowIndex,
                RawBuildingCode = string.Empty,
                RawRoomLabel = roomLabel,
                ElectricOldIndex = electricOldIndex,
                ElectricNewIndex = electricNewIndex,
                ElectricConsumption = eConsDec,
                ElectricUnitPrice = ePriceDec,
                ElectricAmount = eAmtDec,
                WaterOldIndex = waterOldIndex,
                WaterNewIndex = waterNewIndex,
                WaterConsumption = wConsDec,
                WaterSupplyAmount = wSupplyDec,
                WaterDrainageAmount = wDrainDec,
                WaterAmount = wAmt,
                TotalAmount = grandTotal
            }, pdfLine.PageIndex, pdfLine.Y));
        }

        if (invalidUtilityRowCount > 0)
            throw new InvalidDataException($"Không thể đọc an toàn {invalidUtilityRowCount} dòng dữ liệu điện nước trong tệp PDF. Hệ thống đã hủy toàn bộ kết quả tiền kiểm tra để tránh phát hành hóa đơn thiếu hoặc sai số liệu. Vui lòng tải tệp Excel (.xlsx/.csv) gốc hoặc xuất lại PDF trực tiếp từ bảng tính Excel.");

        if (parsedRows.Count == 0)
            throw new InvalidDataException("Không trích xuất được dòng số liệu điện nước nào từ tệp PDF. Vui lòng tải tệp Excel (.xlsx/.csv) gốc hoặc PDF xuất trực tiếp từ bảng tính Excel.");

        foreach (var parsedRow in parsedRows)
        {
            var buildingCode = buildingLabels
                .Where(label => label.PageIndex == parsedRow.PageIndex)
                .OrderBy(label => Math.Abs(label.Y - parsedRow.Y))
                .Select(label => label.BuildingCode)
                .FirstOrDefault();
            parsedRow.Row.RawBuildingCode = buildingCode ?? string.Empty;
            result.Rows.Add(parsedRow.Row);
        }

        return result;
    }

    private static bool IsPdfUtilityRowCandidate(string roomLabel, IReadOnlyCollection<string> valueTokens)
    {
        var room = NormalizeCompact(roomLabel);
        if (Regex.IsMatch($"{roomLabel} {string.Join(' ', valueTokens)}", @"^\s*\d+\s*/\s*\d+\s*$", RegexOptions.CultureInvariant))
            return false;

        if (room is "p" or "phong" or "tong" or "tongcong" or "cong" or "thang"
            or "page" or "pageno" or "trang" or "trangso" or "sotrang"
            or "chi" or "chisodau" or "chisocuoi" or "tieuthu" or "sotieuthu"
            or "dien" or "nuoc" or "gia" or "dongia" or "vat" or "tien" or "tongtien"
            or "d" or "day" or "toa" or "toanha" or "ky" or "nam" or "ngay" or "so"
            or "stt" or "total" or "totalamount" or "subtotal")
            return false;

        // A room-like token with no numeric values is page decoration (for example, a lone
        // numeric page footer), not a partially extracted billing row.
        var numericValueCount = valueTokens.Count(token => TryParseNumber(token, false, out _));
        if (numericValueCount == 0)
            return false;

        if (valueTokens.Any(token => NormalizeCompact(token) is "page" or "pageno" or "trang" or "of"))
            return false;

        // Any non-decoration label followed by numeric values may be an unfamiliar room row.
        // Let the row parser reject it if it does not contain a complete meter sequence.
        return true;
    }

    private static bool TryConvertPdfMeterIndex(decimal value, out int index)
    {
        var rounded = decimal.Round(value, 0, MidpointRounding.AwayFromZero);
        if (rounded < int.MinValue || rounded > int.MaxValue)
        {
            index = 0;
            return false;
        }

        index = decimal.ToInt32(rounded);
        return true;
    }

    private static List<string> TokenizePdfUtilityLine(string line)
    {
        var raw = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (raw.Count >= 2)
        {
            // Merge "TH bé", "TH to" at index 0 or index 1 (after building code)
            var mergeIdx = BuildingCodeRegex().IsMatch(raw[0]) ? 1 : 0;
            if (raw.Count > mergeIdx + 1
                && raw[mergeIdx].Equals("TH", StringComparison.OrdinalIgnoreCase)
                && !char.IsDigit(raw[mergeIdx + 1][0])
                && raw[mergeIdx + 1].Length <= 4)
            {
                raw[mergeIdx] = $"{raw[mergeIdx]} {raw[mergeIdx + 1]}";
                raw.RemoveAt(mergeIdx + 1);
            }
        }
        return raw;
    }

    private sealed class PdfIndirectObject
    {
        public int Number { get; init; }
        public string HeaderText { get; init; } = string.Empty;
        public byte[]? StreamBytes { get; init; }
    }

    private sealed record PdfTextLine(int PageIndex, double Y, string Text);

    private static List<PdfTextLine> ExtractPdfLines(byte[] pdfBytes)
    {
        var latin1 = Encoding.Latin1.GetString(pdfBytes);
        var objects = ParsePdfIndirectObjects(pdfBytes, latin1);

        // 1. Expand PDF 1.5+ compressed object streams (/Type /ObjStm)
        ExpandPdfObjectStreams(objects);

        // 2. Build per-font-object ToUnicode CMap dictionary (avoids glyph ID collisions between bold/regular fonts!)
        var fontObjCMaps = new Dictionary<int, Dictionary<int, string>>();
        var fallbackCMap = new Dictionary<int, string>();

        foreach (var obj in objects.Values)
        {
            if (obj.StreamBytes is not null)
            {
                var streamText = Encoding.Latin1.GetString(obj.StreamBytes);
                if (streamText.Contains("beginbfchar", StringComparison.Ordinal) || streamText.Contains("beginbfrange", StringComparison.Ordinal))
                {
                    var cmap = new Dictionary<int, string>();
                    ParseToUnicodeCMap(streamText, cmap);
                    fontObjCMaps[obj.Number] = cmap;
                    foreach (var kv in cmap)
                        fallbackCMap.TryAdd(kv.Key, kv.Value);
                }
            }
        }

        // Resolve font objects -> their ToUnicode stream object
        var resolvedFontCMaps = new Dictionary<int, Dictionary<int, string>>();
        foreach (var obj in objects.Values)
        {
            var toUnicodeMatch = Regex.Match(obj.HeaderText, @"/ToUnicode\s+(\d+)\s+\d+\s+R");
            if (toUnicodeMatch.Success
                && int.TryParse(toUnicodeMatch.Groups[1].Value, out var cmapObjNum)
                && fontObjCMaps.TryGetValue(cmapObjNum, out var cmap))
            {
                resolvedFontCMaps[obj.Number] = cmap;
            }
        }
        // Also check descendant fonts if /ToUnicode is declared on descendant
        foreach (var obj in objects.Values)
        {
            if (resolvedFontCMaps.ContainsKey(obj.Number)) continue;
            var descMatch = Regex.Match(obj.HeaderText, @"/DescendantFonts\s*\[\s*(\d+)\s+\d+\s+R");
            if (descMatch.Success
                && int.TryParse(descMatch.Groups[1].Value, out var descObjNum)
                && resolvedFontCMaps.TryGetValue(descObjNum, out var cmap))
            {
                resolvedFontCMaps[obj.Number] = cmap;
            }
        }

        // 3. Extract text page-by-page using each page's /Resources /Font map and /Contents streams
        var pageObjects = objects.Values
            .Where(o => Regex.IsMatch(o.HeaderText, @"/Type\s*/Page\b(?!s)"))
            .OrderBy(o => o.Number)
            .ToList();

        var allLines = new List<PdfTextLine>();
        if (pageObjects.Count > 0)
        {
            var pageIndex = 0;
            foreach (var page in pageObjects)
            {
                var currentPageIndex = pageIndex++;
                var pageFontMap = ResolvePageFontCMaps(page, objects, resolvedFontCMaps);
                var contentStreams = ResolvePageContentStreams(page, objects);
                if (contentStreams.Count == 0) continue;

                var combinedStream = string.Join("\n", contentStreams);
                var items = ParsePdfContentStreamTextItems(combinedStream, pageFontMap, fallbackCMap);
                AppendClusteredLines(items, allLines, currentPageIndex);
            }
        }

        // 4. Fallback for minimal synthetic PDFs without /Type /Page wrappers
        if (allLines.Count == 0)
        {
            var fallbackFontMap = new Dictionary<string, Dictionary<int, string>>(StringComparer.Ordinal);
            foreach (var obj in objects.Values)
            {
                if (obj.StreamBytes is null) continue;
                var text = Encoding.Latin1.GetString(obj.StreamBytes);
                if (text.Contains("beginbfchar", StringComparison.Ordinal) || text.Contains("beginbfrange", StringComparison.Ordinal))
                    continue;
                if (text.Contains("BT", StringComparison.Ordinal) && (text.Contains("Tj", StringComparison.Ordinal) || text.Contains("TJ", StringComparison.Ordinal)))
                {
                    var items = ParsePdfContentStreamTextItems(text, fallbackFontMap, fallbackCMap);
                    AppendClusteredLines(items, allLines, pageIndex: 0);
                }
            }
        }

        return allLines;
    }

    private static Dictionary<int, PdfIndirectObject> ParsePdfIndirectObjects(byte[] pdfBytes, string latin1)
    {
        var objects = new Dictionary<int, PdfIndirectObject>();
        var objHeaderRegex = new Regex(@"(?:^|[\r\n\s])(\d+)\s+\d+\s+obj\b");
        var matches = objHeaderRegex.Matches(latin1);

        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            var objNum = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var bodyStart = match.Index + match.Length;
            var nextLimit = i + 1 < matches.Count ? matches[i + 1].Index : latin1.Length;
            var endObjPos = latin1.IndexOf("endobj", bodyStart, Math.Max(0, nextLimit - bodyStart), StringComparison.Ordinal);
            if (endObjPos < 0) continue;

            var streamPos = latin1.IndexOf("stream", bodyStart, endObjPos - bodyStart, StringComparison.Ordinal);
            if (streamPos >= 0)
            {
                var headerText = latin1.Substring(bodyStart, streamPos - bodyStart);
                var dataStart = streamPos + 6;
                if (dataStart < pdfBytes.Length && pdfBytes[dataStart] == '\r') dataStart++;
                if (dataStart < pdfBytes.Length && pdfBytes[dataStart] == '\n') dataStart++;

                var endStreamPos = latin1.LastIndexOf("endstream", endObjPos, endObjPos - dataStart, StringComparison.Ordinal);
                byte[]? streamData = null;
                if (endStreamPos > dataStart)
                {
                    var rawLen = endStreamPos - dataStart;
                    while (rawLen > 0 && (pdfBytes[dataStart + rawLen - 1] == '\n' || pdfBytes[dataStart + rawLen - 1] == '\r'))
                        rawLen--;

                    if (rawLen > 0 && rawLen <= 20_000_000)
                    {
                        var slice = new byte[rawLen];
                        Buffer.BlockCopy(pdfBytes, dataStart, slice, 0, rawLen);
                        if (headerText.Contains("/FlateDecode", StringComparison.Ordinal))
                        {
                            if (TryDecompressZlib(slice, out var inflated))
                                streamData = inflated;
                        }
                        else
                        {
                            streamData = slice;
                        }
                    }
                }

                objects[objNum] = new PdfIndirectObject
                {
                    Number = objNum,
                    HeaderText = headerText,
                    StreamBytes = streamData
                };
            }
            else
            {
                objects[objNum] = new PdfIndirectObject
                {
                    Number = objNum,
                    HeaderText = latin1.Substring(bodyStart, endObjPos - bodyStart)
                };
            }
        }

        return objects;
    }

    private static void ExpandPdfObjectStreams(Dictionary<int, PdfIndirectObject> objects)
    {
        var objStreams = objects.Values
            .Where(o => o.StreamBytes is not null && Regex.IsMatch(o.HeaderText, @"/Type\s*/ObjStm\b"))
            .ToList();

        foreach (var stm in objStreams)
        {
            var nMatch = Regex.Match(stm.HeaderText, @"/N\s+(\d+)");
            var firstMatch = Regex.Match(stm.HeaderText, @"/First\s+(\d+)");
            if (!nMatch.Success || !firstMatch.Success) continue;

            var count = int.Parse(nMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var firstOffset = int.Parse(firstMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var data = stm.StreamBytes!;
            if (firstOffset <= 0 || firstOffset >= data.Length) continue;

            var indexText = Encoding.Latin1.GetString(data, 0, firstOffset);
            var nums = Regex.Matches(indexText, @"\d+").Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
            var pairs = new List<(int ObjNum, int Offset)>();
            for (var i = 0; i + 1 < nums.Length && pairs.Count < count; i += 2)
                pairs.Add((nums[i], nums[i + 1]));

            for (var i = 0; i < pairs.Count; i++)
            {
                var start = firstOffset + pairs[i].Offset;
                var end = i + 1 < pairs.Count ? firstOffset + pairs[i + 1].Offset : data.Length;
                if (start < firstOffset || end <= start || end > data.Length) continue;
                var body = Encoding.Latin1.GetString(data, start, end - start);
                objects.TryAdd(pairs[i].ObjNum, new PdfIndirectObject
                {
                    Number = pairs[i].ObjNum,
                    HeaderText = body
                });
            }
        }
    }

    private static Dictionary<string, Dictionary<int, string>> ResolvePageFontCMaps(
        PdfIndirectObject page,
        Dictionary<int, PdfIndirectObject> objects,
        Dictionary<int, Dictionary<int, string>> resolvedFontCMaps)
    {
        var map = new Dictionary<string, Dictionary<int, string>>(StringComparer.Ordinal);
        var resourcesText = page.HeaderText;

        var resRef = Regex.Match(page.HeaderText, @"/Resources\s+(\d+)\s+\d+\s+R");
        if (resRef.Success && int.TryParse(resRef.Groups[1].Value, out var resObjNum) && objects.TryGetValue(resObjNum, out var resObj))
        {
            resourcesText = resObj.HeaderText;
        }

        var fontDictText = resourcesText;
        var fontRef = Regex.Match(resourcesText, @"/Font\s+(\d+)\s+\d+\s+R");
        if (fontRef.Success && int.TryParse(fontRef.Groups[1].Value, out var fontDictObjNum) && objects.TryGetValue(fontDictObjNum, out var fontDictObj))
        {
            fontDictText = fontDictObj.HeaderText;
        }
        else
        {
            var inlineFont = Regex.Match(resourcesText, @"/Font\s*<<([\s\S]*?)>>");
            if (inlineFont.Success)
                fontDictText = inlineFont.Groups[1].Value;
        }

        foreach (Match m in Regex.Matches(fontDictText, @"/([A-Za-z0-9_\-\+]+)\s+(\d+)\s+\d+\s+R"))
        {
            var alias = m.Groups[1].Value;
            if (int.TryParse(m.Groups[2].Value, out var fObjNum) && resolvedFontCMaps.TryGetValue(fObjNum, out var cmap))
            {
                map[alias] = cmap;
            }
        }

        return map;
    }

    private static List<string> ResolvePageContentStreams(PdfIndirectObject page, Dictionary<int, PdfIndirectObject> objects)
    {
        var streams = new List<string>();
        var single = Regex.Match(page.HeaderText, @"/Contents\s+(\d+)\s+\d+\s+R");
        if (single.Success && int.TryParse(single.Groups[1].Value, out var objNum) && objects.TryGetValue(objNum, out var obj) && obj.StreamBytes is not null)
        {
            streams.Add(Encoding.Latin1.GetString(obj.StreamBytes));
            return streams;
        }

        var array = Regex.Match(page.HeaderText, @"/Contents\s*\[([\s\S]*?)\]");
        if (array.Success)
        {
            foreach (Match m in Regex.Matches(array.Groups[1].Value, @"(\d+)\s+\d+\s+R"))
            {
                if (int.TryParse(m.Groups[1].Value, out var cNum) && objects.TryGetValue(cNum, out var cObj) && cObj.StreamBytes is not null)
                    streams.Add(Encoding.Latin1.GetString(cObj.StreamBytes));
            }
        }

        return streams;
    }

    private static void AppendClusteredLines(List<(double X, double Y, string Text)> items, List<PdfTextLine> targetLines, int pageIndex)
    {
        if (items.Count == 0) return;

        var lineTolerance = EstimateLineGroupingTolerance(items);
        var sorted = items.OrderByDescending(i => i.Y).ThenBy(i => i.X).ToList();
        var lineBuckets = new List<(double Y, List<(double X, string Text)> Parts)>();

        foreach (var item in sorted)
        {
            var bucket = lineBuckets.FirstOrDefault(b => Math.Abs(b.Y - item.Y) <= lineTolerance);
            if (bucket.Parts is null)
            {
                lineBuckets.Add((item.Y, [(item.X, item.Text)]));
            }
            else
            {
                bucket.Parts.Add((item.X, item.Text));
            }
        }

        foreach (var bucket in lineBuckets.OrderByDescending(b => b.Y))
        {
            var orderedParts = bucket.Parts.OrderBy(p => p.X).ToList();
            var sb = new StringBuilder();
            double? previousStartX = null;
            foreach (var (x, t) in orderedParts)
            {
                // Each Tj/TJ item has its own positioned start. Use those positions to separate
                // cells; character-count width estimates fail for scaled PDF text matrices.
                if (previousStartX.HasValue && x - previousStartX.Value > 0.05
                    && sb.Length > 0 && !char.IsWhiteSpace(sb[^1]))
                    sb.Append(' ');
                sb.Append(t);
                previousStartX = x;
            }
            var lineStr = CollapseWhitespace(sb.ToString());
            if (!string.IsNullOrWhiteSpace(lineStr))
                targetLines.Add(new PdfTextLine(pageIndex, bucket.Y, lineStr));
        }
    }

    private static double EstimateLineGroupingTolerance(List<(double X, double Y, string Text)> items)
    {
        var baselines = items.Select(item => item.Y).Distinct().OrderBy(y => y).ToArray();
        if (baselines.Length < 2)
            return 0.1;

        var gaps = new double[baselines.Length - 1];
        for (var i = 0; i < gaps.Length; i++)
            gaps[i] = baselines[i + 1] - baselines[i];
        Array.Sort(gaps);

        var middle = gaps.Length / 2;
        var typicalBaselineGap = gaps.Length % 2 == 0
            ? (gaps[middle - 1] + gaps[middle]) / 2d
            : gaps[middle];

        // Stay below half the typical baseline pitch so adjacent rows cannot collapse together.
        return Math.Clamp(typicalBaselineGap * 0.45d, 0.05d, 3.5d);
    }

    private static bool TryDecompressZlib(byte[] compressed, out byte[] decompressed)
    {
        try
        {
            using var input = new MemoryStream(compressed);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            zlib.CopyTo(output);
            decompressed = output.ToArray();
            return true;
        }
        catch
        {
            try
            {
                using var input = new MemoryStream(compressed);
                using var deflate = new DeflateStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                deflate.CopyTo(output);
                decompressed = output.ToArray();
                return true;
            }
            catch
            {
                decompressed = Array.Empty<byte>();
                return false;
            }
        }
    }

    private static void ParseToUnicodeCMap(string cmapText, Dictionary<int, string> map)
    {
        var bfCharRegex = new Regex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>");
        foreach (Match section in Regex.Matches(cmapText, @"beginbfchar([\s\S]*?)endbfchar"))
        {
            foreach (Match m in bfCharRegex.Matches(section.Groups[1].Value))
            {
                var src = Convert.ToInt32(m.Groups[1].Value, 16);
                var dst = DecodeUtf16Hex(m.Groups[2].Value);
                if (!string.IsNullOrEmpty(dst))
                    map[src] = dst;
            }
        }

        // Form 1: <lo> <hi> <dstStart>
        var rangeScalarRegex = new Regex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>");
        // Form 2 (common in Microsoft Excel PDF): <lo> <hi> [<u1> <u2> ...]
        var rangeArrayRegex = new Regex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*\[([\s\S]*?)\]");

        foreach (Match section in Regex.Matches(cmapText, @"beginbfrange([\s\S]*?)endbfrange"))
        {
            var body = section.Groups[1].Value;
            foreach (Match m in rangeArrayRegex.Matches(body))
            {
                var start = Convert.ToInt32(m.Groups[1].Value, 16);
                var end = Convert.ToInt32(m.Groups[2].Value, 16);
                var items = Regex.Matches(m.Groups[3].Value, @"<([0-9A-Fa-f]+)>");
                for (var i = 0; i < items.Count && start + i <= end; i++)
                {
                    var dst = DecodeUtf16Hex(items[i].Groups[1].Value);
                    if (!string.IsNullOrEmpty(dst))
                        map[start + i] = dst;
                }
            }

            foreach (Match m in rangeScalarRegex.Matches(body))
            {
                var start = Convert.ToInt32(m.Groups[1].Value, 16);
                var end = Convert.ToInt32(m.Groups[2].Value, 16);
                var dstStart = Convert.ToInt32(m.Groups[3].Value, 16);
                for (var code = start; code <= end && code - start < 4096; code++)
                {
                    map[code] = char.ConvertFromUtf32(dstStart + (code - start));
                }
            }
        }
    }

    private static string DecodeUtf16Hex(string hex)
    {
        if (hex.Length % 2 != 0) hex = "0" + hex;
        var bytes = Convert.FromHexString(hex);
        return bytes.Length >= 2 ? Encoding.BigEndianUnicode.GetString(bytes) : Encoding.Latin1.GetString(bytes);
    }

    private static List<(double X, double Y, string Text)> ParsePdfContentStreamTextItems(
        string stream,
        Dictionary<string, Dictionary<int, string>> pageFontCMaps,
        Dictionary<int, string> fallbackCMap)
    {
        var items = new List<(double X, double Y, string Text)>();
        var btBlocks = Regex.Matches(stream, @"BT\b([\s\S]*?)\bET\b");

        var opRegex = new Regex(
            @"/([A-Za-z0-9_\-\+]+)\s+-?\d+(?:\.\d+)?\s+Tf\b"
            + @"|(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+Tm\b"
            + @"|(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(T[dD])\b"
            + @"|(-?\d+(?:\.\d+)?)\s+TL\b"
            + @"|\b(T\*)"
            + @"|\[((?:[^\[\]]|\([^\)]*\))*)\]\s*TJ\b"
            + @"|(\((?:\\.|[^\\\)])*\)|<[0-9A-Fa-f\s]+>)\s*(?:Tj|'|""\s*)"
        );

        foreach (Match block in btBlocks)
        {
            var body = block.Groups[1].Value;
            double lineX = 0, lineY = 0, x = 0, y = 0, leading = 0;
            var activeCMap = fallbackCMap;

            foreach (Match op in opRegex.Matches(body))
            {
                if (op.Groups[1].Success)
                {
                    var fontAlias = op.Groups[1].Value;
                    activeCMap = pageFontCMaps.TryGetValue(fontAlias, out var specific) ? specific : fallbackCMap;
                }
                else if (op.Groups[2].Success)
                {
                    x = lineX = double.Parse(op.Groups[6].Value, CultureInfo.InvariantCulture);
                    y = lineY = double.Parse(op.Groups[7].Value, CultureInfo.InvariantCulture);
                }
                else if (op.Groups[8].Success)
                {
                    var tx = double.Parse(op.Groups[8].Value, CultureInfo.InvariantCulture);
                    var ty = double.Parse(op.Groups[9].Value, CultureInfo.InvariantCulture);
                    lineX += tx;
                    lineY += ty;
                    x = lineX;
                    y = lineY;
                    if (op.Groups[10].Value == "TD")
                        leading = -ty;
                }
                else if (op.Groups[11].Success)
                {
                    leading = double.Parse(op.Groups[11].Value, CultureInfo.InvariantCulture);
                }
                else if (op.Groups[12].Success)
                {
                    lineY -= leading;
                    x = lineX;
                    y = lineY;
                }
                else if (op.Groups[13].Success)
                {
                    var arrayBody = op.Groups[13].Value;
                    var sb = new StringBuilder();
                    foreach (Match piece in Regex.Matches(arrayBody, @"\((?:\\.|[^\\\)])*\)|<[0-9A-Fa-f\s]+>|-?\d+(?:\.\d+)?"))
                    {
                        var token = piece.Value;
                        if (token.StartsWith('('))
                            sb.Append(DecodePdfLiteralString(token, activeCMap));
                        else if (token.StartsWith('<'))
                            sb.Append(DecodePdfHexString(token, activeCMap));
                        else if (double.TryParse(token, NumberStyles.Any, CultureInfo.InvariantCulture, out var kern) && kern < -180)
                            sb.Append(' ');
                    }
                    var txt = sb.ToString().Trim();
                    if (!string.IsNullOrEmpty(txt))
                        items.Add((x, y, txt));
                }
                else if (op.Groups[14].Success)
                {
                    var tok = op.Groups[14].Value;
                    var txt = tok.StartsWith('(') ? DecodePdfLiteralString(tok, activeCMap) : DecodePdfHexString(tok, activeCMap);
                    txt = txt.Trim();
                    if (!string.IsNullOrEmpty(txt))
                        items.Add((x, y, txt));
                }
            }
        }

        return items;
    }

    private static string DecodePdfLiteralString(string literal, Dictionary<int, string> cmap)
    {
        var inner = literal.Length >= 2 ? literal[1..^1] : literal;
        var bytes = new List<byte>(inner.Length);
        for (var i = 0; i < inner.Length; i++)
        {
            if (inner[i] != '\\')
            {
                bytes.Add((byte)inner[i]);
                continue;
            }

            if (++i >= inner.Length)
                break;

            var escaped = inner[i];
            if (escaped is >= '0' and <= '7')
            {
                var octal = escaped - '0';
                var digits = 1;
                while (digits < 3 && i + 1 < inner.Length && inner[i + 1] is >= '0' and <= '7')
                {
                    octal = (octal * 8) + (inner[++i] - '0');
                    digits++;
                }
                bytes.Add((byte)octal);
                continue;
            }

            switch (escaped)
            {
                // A backslash followed by a line ending is a line continuation and contributes no byte.
                case '\r':
                    if (i + 1 < inner.Length && inner[i + 1] == '\n') i++;
                    break;
                case '\n':
                    break;
                case 'n': bytes.Add((byte)'\n'); break;
                case 'r': bytes.Add((byte)'\r'); break;
                case 't': bytes.Add((byte)'\t'); break;
                case 'b': bytes.Add((byte)'\b'); break;
                case 'f': bytes.Add((byte)'\f'); break;
                default:
                    // PDF also escapes parentheses and backslashes; for any other escaped character,
                    // the backslash is ignored and the following byte is retained as-is.
                    bytes.Add((byte)escaped);
                    break;
            }
        }

        var hex = Convert.ToHexString(bytes.ToArray());
        return DecodePdfHexString($"<{hex}>", cmap);
    }

    private static string DecodePdfHexString(string hexToken, Dictionary<int, string> cmap)
    {
        var hex = Regex.Replace(hexToken.Trim('<', '>'), @"\s+", "");
        if (hex.Length == 0) return string.Empty;
        if (hex.Length % 2 != 0) hex += "0";

        // Try 2-byte CID lookup first if CMap is populated
        if (cmap.Count > 0 && hex.Length % 4 == 0)
        {
            var sb = new StringBuilder();
            var matchedAny = false;
            for (var i = 0; i < hex.Length; i += 4)
            {
                var code = Convert.ToInt32(hex.Substring(i, 4), 16);
                if (cmap.TryGetValue(code, out var mapped))
                {
                    sb.Append(mapped);
                    matchedAny = true;
                }
                else if (code >= 32 && code < 127)
                {
                    sb.Append((char)code);
                }
            }
            if (matchedAny) return sb.ToString();
        }

        // Fallback 1-byte lookup / Latin1
        var bytes = Convert.FromHexString(hex);
        var fallback = new StringBuilder(bytes.Length);
        foreach (var b in bytes)
        {
            if (cmap.TryGetValue(b, out var mapped))
                fallback.Append(mapped);
            else if (b >= 32)
                fallback.Append((char)b);
        }
        return fallback.ToString();
    }

    /* ==========================================================================
       OFFICIAL KTX 14-COLUMN EXCEL TEMPLATE GENERATOR (.xlsx)
       ========================================================================== */
    public byte[] GenerateOfficialTemplateXlsx(
        IReadOnlyList<UtilityTemplateRoomItem> rooms,
        int periodMonth,
        int periodYear)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipEntry(archive, "[Content_Types].xml", """
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
  <Default Extension="xml" ContentType="application/xml"/>
  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
</Types>
""");

            WriteZipEntry(archive, "_rels/.rels", """
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
</Relationships>
""");

            WriteZipEntry(archive, "xl/workbook.xml", """
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
  <sheets>
    <sheet name="DienNuocKTX" sheetId="1" r:id="rId1"/>
  </sheets>
</workbook>
""");

            WriteZipEntry(archive, "xl/_rels/workbook.xml.rels", """
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
</Relationships>
""");

            var sb = new StringBuilder();
            var merges = new List<string> { "A1:O1", "A2:O2", "C3:G3", "H3:M3" };

            sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
            sb.Append("""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");

            AppendTextRow(sb, 1, [(0, "BẢNG TỔNG HỢP TIỀN ĐIỆN NƯỚC PHẢI THU KTX")]);
            AppendTextRow(sb, 2, [(0, $"THÁNG {periodMonth:D2}/{periodYear}")]);
            AppendTextRow(sb, 3, [
                (0, "D"), (1, "P"), (2, "Tiền điện"), (7, "Tiền nước"), (13, "Tổng phải thu"), (14, "Đã nộp")
            ]);
            AppendTextRow(sb, 4, [
                (2, "Chỉ số đầu"), (3, "Chỉ số cuối"), (4, "Số tiêu thụ"), (5, "Giá (đã gồm VAT)"), (6, "Tổng tiền điện"),
                (7, "Chỉ số đầu"), (8, "Chỉ số cuối"), (9, "Số tiêu thụ"), (10, "Tiền nước sạch (+VAT)"), (11, "DV thoát nước (+VAT)"), (12, "Tổng tiền nước")
            ]);
            AppendTextRow(sb, 5, [
                (2, "1"), (3, "2"), (4, "3=2-1"), (5, "4"), (6, "5=4*3"),
                (7, "6"), (8, "7"), (9, "8=7-6"), (10, "9"), (11, "10"), (12, "11"), (13, "12=11+5")
            ]);

            var currentRow = 6;
            foreach (var group in rooms.GroupBy(r => r.BuildingCode))
            {
                var groupStart = currentRow;
                foreach (var room in group)
                {
                    var r = currentRow;
                    sb.Append($"<row r=\"{r}\">");
                    if (r == groupStart)
                        AppendInlineStrCell(sb, 0, r, group.Key);
                    AppendInlineStrCell(sb, 1, r, room.RoomNumber);
                    AppendNumericCell(sb, 2, r, room.LastElectricNewIndex ?? 0);
                    AppendNumericCell(sb, 3, r, room.LastElectricNewIndex ?? 0);
                    AppendFormulaCell(sb, 4, r, $"D{r}-C{r}", 0);
                    AppendNumericCell(sb, 5, r, 0);
                    AppendFormulaCell(sb, 6, r, $"E{r}*F{r}", 0);
                    AppendNumericCell(sb, 7, r, room.LastWaterNewIndex ?? 0);
                    AppendNumericCell(sb, 8, r, room.LastWaterNewIndex ?? 0);
                    AppendFormulaCell(sb, 9, r, $"I{r}-H{r}", 0);
                    AppendNumericCell(sb, 10, r, 0);
                    AppendNumericCell(sb, 11, r, 0);
                    AppendFormulaCell(sb, 12, r, $"K{r}+L{r}", 0);
                    AppendFormulaCell(sb, 13, r, $"G{r}+M{r}", 0);
                    sb.Append("</row>");
                    currentRow++;
                }

                if (currentRow - 1 > groupStart)
                    merges.Add($"A{groupStart}:A{currentRow - 1}");
            }

            sb.Append("</sheetData>");
            if (merges.Count > 0)
            {
                sb.Append($"<mergeCells count=\"{merges.Count}\">");
                foreach (var m in merges)
                    sb.Append($"<mergeCell ref=\"{m}\"/>");
                sb.Append("</mergeCells>");
            }
            sb.Append("</worksheet>");

            WriteZipEntry(archive, "xl/worksheets/sheet1.xml", sb.ToString());
        }

        return ms.ToArray();
    }

    /* ==========================================================================
       OPENXML & PARSING HELPERS
       ========================================================================== */
    private sealed record CellValue(string Text, bool IsNumericXml);

    private static async Task<IReadOnlyList<string>> ReadSharedStringsAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        var doc = await ReadXmlAsync(archive, "xl/sharedStrings.xml", cancellationToken);
        if (doc?.Root is null) return Array.Empty<string>();
        return doc.Root.Elements(Spreadsheet + "si")
            .Select(item => string.Concat(item.Descendants(Spreadsheet + "t").Select(t => t.Value)))
            .ToArray();
    }

    private static async Task<string> GetFirstWorksheetPathAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        var workbook = await ReadXmlAsync(archive, "xl/workbook.xml", cancellationToken);
        var relId = (string?)workbook?.Root?.Element(Spreadsheet + "sheets")?.Elements(Spreadsheet + "sheet").FirstOrDefault()?.Attribute(Relationships + "id");
        if (relId is null) return "xl/worksheets/sheet1.xml";

        var rels = await ReadXmlAsync(archive, "xl/_rels/workbook.xml.rels", cancellationToken);
        XNamespace pkgRel = "http://schemas.openxmlformats.org/package/2006/relationships";
        var target = (string?)rels?.Root?.Elements(pkgRel + "Relationship")
            .FirstOrDefault(r => (string?)r.Attribute("Id") == relId)?.Attribute("Target");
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

    private static Dictionary<int, CellValue> ReadXlsxRowCells(XElement row, IReadOnlyList<string> sharedStrings)
    {
        var result = new Dictionary<int, CellValue>();
        var nextCol = 0;
        foreach (var cell in row.Elements(Spreadsheet + "c"))
        {
            var reference = (string?)cell.Attribute("r");
            var col = !string.IsNullOrWhiteSpace(reference) ? ColumnRefToIndex(reference) : nextCol;
            nextCol = col + 1;

            var type = (string?)cell.Attribute("t");
            string text;
            bool isNumericXml = false;

            if (type == "s")
            {
                text = int.TryParse(cell.Element(Spreadsheet + "v")?.Value, out var idx) && idx >= 0 && idx < sharedStrings.Count
                    ? sharedStrings[idx]
                    : string.Empty;
            }
            else if (type == "inlineStr")
            {
                text = string.Concat(cell.Descendants(Spreadsheet + "t").Select(t => t.Value));
            }
            else if (type == "str")
            {
                text = cell.Element(Spreadsheet + "v")?.Value ?? string.Empty;
            }
            else
            {
                text = cell.Element(Spreadsheet + "v")?.Value ?? string.Empty;
                isNumericXml = !string.IsNullOrWhiteSpace(text);
            }

            if (!string.IsNullOrWhiteSpace(text))
                result[col] = new CellValue(text, isNumericXml);
        }
        return result;
    }

    private static int ColumnRefToIndex(string cellRef)
        => ColumnLettersToIndex(new string(cellRef.TakeWhile(char.IsLetter).ToArray()));

    private static int ColumnLettersToIndex(string letters)
    {
        var n = 0;
        foreach (var ch in letters)
            n = n * 26 + char.ToUpperInvariant(ch) - 'A' + 1;
        return Math.Max(0, n - 1);
    }

    private static string IndexToColumnLetters(int colIndex)
    {
        var sb = new StringBuilder();
        var n = colIndex + 1;
        while (n > 0)
        {
            n--;
            sb.Insert(0, (char)('A' + (n % 26)));
            n /= 26;
        }
        return sb.ToString();
    }

    private static string GetCellText(Dictionary<int, CellValue> cells, int col)
        => col >= 0 && cells.TryGetValue(col, out var v) ? v.Text.Trim() : string.Empty;

    private static int? TryGetInt(Dictionary<int, CellValue> cells, int col)
    {
        if (col < 0 || !cells.TryGetValue(col, out var v)) return null;
        return TryParseNumber(v.Text, v.IsNumericXml, out var d)
            ? (int)Math.Round(d, MidpointRounding.AwayFromZero)
            : null;
    }

    private static decimal? TryGetDecimal(Dictionary<int, CellValue> cells, int col)
    {
        if (col < 0 || !cells.TryGetValue(col, out var v)) return null;
        return TryParseNumber(v.Text, v.IsNumericXml, out var d) ? d : null;
    }

    internal static bool TryParseNumber(string raw, bool isNumericXml, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var s = raw.Trim().Replace("đ", "", StringComparison.OrdinalIgnoreCase).Replace("vnd", "", StringComparison.OrdinalIgnoreCase).Trim();
        if (s is "-" or "–" or "—")
        {
            value = 0m;
            return true;
        }

        var negative = false;
        if (s.StartsWith('(') && s.EndsWith(')'))
        {
            negative = true;
            s = s[1..^1].Trim();
        }
        else if (s.StartsWith('-'))
        {
            negative = true;
            s = s[1..].Trim();
        }

        s = s.Replace(" ", "");

        if (isNumericXml)
        {
            if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var xmlDec))
            {
                value = negative ? -xmlDec : xmlDec;
                return true;
            }
        }

        // Vietnamese dot-thousands like 1.005.440 or 781.280
        if (VietnameseDotThousandsRegex().IsMatch(s))
        {
            var digits = s.Replace(".", "");
            if (decimal.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var vnDec))
            {
                value = negative ? -vnDec : vnDec;
                return true;
            }
        }

        // Comma-thousands like 1,005,440
        if (CommaThousandsRegex().IsMatch(s))
        {
            var digits = s.Replace(",", "");
            if (decimal.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var enDec))
            {
                value = negative ? -enDec : enDec;
                return true;
            }
        }

        // Vietnamese decimal with both dot thousands and comma decimal: 1.234,56
        if (s.Contains('.') && s.Contains(',') && s.LastIndexOf(',') > s.LastIndexOf('.'))
        {
            var normalized = s.Replace(".", "").Replace(',', '.');
            if (decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
            {
                value = negative ? -d : d;
                return true;
            }
        }

        // Standard invariant decimal
        if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain))
        {
            value = negative ? -plain : plain;
            return true;
        }

        // Comma-only decimal like 2570,4
        if (s.Contains(',') && !s.Contains('.'))
        {
            var normalized = s.Replace(',', '.');
            if (decimal.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var commaDec))
            {
                value = negative ? -commaDec : commaDec;
                return true;
            }
        }

        return false;
    }

    private static char DetectCsvDelimiter(string text)
    {
        var sample = text.Split('\n').Take(10).Aggregate(string.Empty, (acc, line) => acc + line);
        var semi = sample.Count(c => c == ';');
        var tab = sample.Count(c => c == '\t');
        var comma = sample.Count(c => c == ',');
        if (tab > semi && tab > comma) return '\t';
        if (semi > comma) return ';';
        return ',';
    }

    private static List<List<string>> ParseCsvRecords(string text, char delimiter)
    {
        var records = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    inQuotes = true;
                }
                else if (ch == delimiter)
                {
                    row.Add(field.ToString());
                    field.Clear();
                }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    row.Add(field.ToString());
                    field.Clear();
                    if (row.Any(cell => !string.IsNullOrWhiteSpace(cell)))
                        records.Add(row);
                    row = new List<string>();
                }
                else
                {
                    field.Append(ch);
                }
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            if (row.Any(cell => !string.IsNullOrWhiteSpace(cell)))
                records.Add(row);
        }

        return records;
    }

    private static string RemoveDiacritics(string input)
    {
        var decomposed = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch == 'đ' ? 'd' : ch == 'Đ' ? 'D' : ch);
        }
        return sb.ToString();
    }

    private static string NormalizeCompact(string input)
    {
        var noDia = RemoveDiacritics(input);
        return string.Concat(noDia.Where(c => char.IsLetterOrDigit(c) || c == '=' || c == '-' || c == '*' || c == '+')).ToLowerInvariant();
    }

    private static string CollapseWhitespace(string input)
        => Regex.Replace(input.Trim(), @"\s+", " ");

    private static void WriteZipEntry(ZipArchive archive, string entryPath, string xmlContent)
    {
        var entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(xmlContent);
    }

    private static void AppendTextRow(StringBuilder sb, int rowNum, (int Col, string Text)[] cells)
    {
        sb.Append($"<row r=\"{rowNum}\">");
        foreach (var (col, text) in cells)
            AppendInlineStrCell(sb, col, rowNum, text);
        sb.Append("</row>");
    }

    private static void AppendInlineStrCell(StringBuilder sb, int col, int row, string text)
    {
        var cellRef = $"{IndexToColumnLetters(col)}{row}";
        var escaped = System.Security.SecurityElement.Escape(text) ?? string.Empty;
        sb.Append($"<c r=\"{cellRef}\" t=\"inlineStr\"><is><t>{escaped}</t></is></c>");
    }

    private static void AppendNumericCell(StringBuilder sb, int col, int row, decimal val)
    {
        var cellRef = $"{IndexToColumnLetters(col)}{row}";
        sb.Append($"<c r=\"{cellRef}\"><v>{val.ToString(CultureInfo.InvariantCulture)}</v></c>");
    }

    private static void AppendFormulaCell(StringBuilder sb, int col, int row, string formula, decimal cachedValue)
    {
        var cellRef = $"{IndexToColumnLetters(col)}{row}";
        var escapedFormula = System.Security.SecurityElement.Escape(formula) ?? string.Empty;
        sb.Append($"<c r=\"{cellRef}\"><f>{escapedFormula}</f><v>{cachedValue.ToString(CultureInfo.InvariantCulture)}</v></c>");
    }
}
