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

    [GeneratedRegex(@"gia\s*(\d[\d\.,]*)\s*\+\s*vat\s*(\d+)\s*%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ElectricRateHeaderRegex();

    [GeneratedRegex(@"tieu\s*thu\s*\*\s*(\d[\d\.,]*)\s*d?\s*\*\s*vat\s*(\d+)\s*%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UtilityFormulaRateHeaderRegex();

    [GeneratedRegex(@"3\s*=\s*2\s*-\s*1(?<between>.*?)5\s*=\s*(?:4\s*\*\s*3|3\s*\*\s*4)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FormulaRowElectricSpanRegex();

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
                if (result.WaterHeaderNote is null
                    && !normalized.Contains("thoat nuoc", StringComparison.OrdinalIgnoreCase)
                    && (normalized.Contains("11800", StringComparison.OrdinalIgnoreCase)
                        || (normalized.Contains("tieu thu", StringComparison.OrdinalIgnoreCase) && normalized.Contains("vat", StringComparison.OrdinalIgnoreCase))))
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
        // Strategy 1: Official KTX formula index row:
        // - 14-column: "1 | 2 | 3=2-1 | 4 | 5=4*3 | 6 | 7 | 8=7-6 | 9 | 10 | 11 | 12=11+5"
        // - 13-column: "1 | 2 | 3=2-1 | 5=4*3 | 6 | 7 | 8=7-6 | 9 | 10 | 11 | 12=11+5" (col 4 hidden/omitted)
        foreach (var (rowNum, cells) in grid.Where(kv => kv.Key <= 15))
        {
            var col3 = cells.FirstOrDefault(c => NormalizeCompact(c.Value.Text) is "3=2-1" or "321");
            var col8 = cells.FirstOrDefault(c => NormalizeCompact(c.Value.Text) is "8=7-6" or "876");
            if (col3.Value is not null && col8.Value is not null)
            {
                var elecConsCol = col3.Key;
                var formulaWaterOldCol = col8.Key - 2;
                var col4Cell = cells.FirstOrDefault(c => c.Key > elecConsCol && c.Key < formulaWaterOldCol && NormalizeCompact(c.Value.Text) == "4");
                var col5Cell = cells.FirstOrDefault(c => c.Key > elecConsCol && c.Key < formulaWaterOldCol && NormalizeCompact(c.Value.Text) is "5=4*3" or "5=3*4" or "543" or "5");

                int electricPriceCol;
                int electricAmountCol;
                if (col4Cell.Value is not null)
                {
                    electricPriceCol = col4Cell.Key;
                    electricAmountCol = col5Cell.Value is not null ? col5Cell.Key : electricPriceCol + 1;
                }
                else if (col5Cell.Value is not null && col5Cell.Key == elecConsCol + 1)
                {
                    electricPriceCol = -1;
                    electricAmountCol = col5Cell.Key;
                }
                else if (formulaWaterOldCol - elecConsCol == 2)
                {
                    electricPriceCol = -1;
                    electricAmountCol = elecConsCol + 1;
                }
                else
                {
                    electricPriceCol = elecConsCol + 1;
                    electricAmountCol = elecConsCol + 2;
                }

                return new GridColumnMap
                {
                    HeaderEndRow = rowNum,
                    BuildingCol = elecConsCol - 4,
                    RoomCol = elecConsCol - 3,
                    ElectricOldCol = elecConsCol - 2,
                    ElectricNewCol = elecConsCol - 1,
                    ElectricConsCol = elecConsCol,
                    ElectricPriceCol = electricPriceCol,
                    ElectricAmountCol = electricAmountCol,
                    WaterOldCol = formulaWaterOldCol,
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
                WaterSupplyCol = FindColInRange(colHeaders, chiSoCuoiCols[1] + 1, chiSoCuoiCols[1] + 8, "13400", "11800", "vat5", "nuocsach") ?? -1,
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

        var electricNoteMatch = ElectricRateHeaderRegex().Match(fullNormalized);
        if (electricNoteMatch.Success)
            result.ElectricHeaderNote = $"Giá {electricNoteMatch.Groups[1].Value}+VAT {electricNoteMatch.Groups[2].Value}%";
        else if (fullNormalized.Contains("2380", StringComparison.OrdinalIgnoreCase) && fullNormalized.Contains("vat 8%", StringComparison.OrdinalIgnoreCase))
            result.ElectricHeaderNote = "Giá 2380+VAT 8%";

        foreach (Match rateMatch in UtilityFormulaRateHeaderRegex().Matches(fullNormalized))
        {
            var lookbehindStart = Math.Max(0, rateMatch.Index - 45);
            var preceding = fullNormalized[lookbehindStart..rateMatch.Index];
            var rateVal = rateMatch.Groups[1].Value;
            var vatVal = rateMatch.Groups[2].Value;
            if (preceding.Contains("thoat nuoc", StringComparison.OrdinalIgnoreCase))
            {
                result.DrainageHeaderNote ??= $"DV thoát nước (Tiêu thụ*{rateVal}đ*VAT {vatVal}%)";
            }
            else
            {
                result.WaterHeaderNote ??= $"Tiêu thụ*{rateVal}*VAT {vatVal}%";
            }
        }

        if (result.WaterHeaderNote is null && fullNormalized.Contains("11800", StringComparison.OrdinalIgnoreCase))
            result.WaterHeaderNote = "Tiêu thụ*11800*VAT 5%";
        if (result.DrainageHeaderNote is null && fullNormalized.Contains("1500", StringComparison.OrdinalIgnoreCase) && fullNormalized.Contains("thoat nuoc", StringComparison.OrdinalIgnoreCase))
            result.DrainageHeaderNote = "DV thoát nước (Tiêu thụ*1500đ*VAT 8%)";

        // Detect whether column 4 (electric unit price) is present (14-col) or hidden/omitted (13-col)
        var pdfHasElectricPriceColumn = DetectPdfHasElectricPriceColumn(pdfLines, fullNormalized);

        // Parse each line matching either 14-column (11–12 numbers) or 13-column (10–11 numbers) KTX utility row structure
        var rowIndex = 0;
        var skippedSuspiciousLines = new List<string>();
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

            if (IsPdfNonDataLine(line))
                continue;

            // Tokenize while keeping compound room labels like "TH bé", "TH to", "TH1 A4", "P 1" together
            var tokens = TokenizePdfUtilityLine(line);
            if (tokens.Count == 0) continue;

            var idx = 0;
            // Handle optional leading STT before building code (e.g. "1 A1 P1 ...")
            if (tokens.Count >= 3 && int.TryParse(tokens[0], NumberStyles.None, CultureInfo.InvariantCulture, out _) && BuildingCodeRegex().IsMatch(tokens[1]))
            {
                idx = 1;
            }

            if (BuildingCodeRegex().IsMatch(tokens[idx]) && tokens.Count > idx + 1)
            {
                buildingLabels.Add((pdfLine.PageIndex, pdfLine.Y, tokens[idx].ToUpperInvariant()));
                idx++;
            }

            if (idx >= tokens.Count) continue;
            var roomLabel = tokens[idx];
            if (NormalizeCompact(roomLabel) is "1" && tokens.Count > idx + 2 && tokens.Skip(idx).Any(t => t.Contains('=')))
                continue; // skip formula row "1 2 3=2-1 ..."

            var rawRemaining = tokens.Skip(idx + 1).ToList();
            if (!IsPdfUtilityRowCandidate(roomLabel, rawRemaining)) continue;

            var numericTokens = rawRemaining.Where(token => TryParseNumber(token, false, out _)).ToList();
            var realDigitCount = rawRemaining.Count(IsRealNumericToken);
            if (realDigitCount < 4)
                continue;

            if (numericTokens.Count is < 10 or > 12)
            {
                if (IsLikelyRoomIdentifier(roomLabel) && realDigitCount >= 5)
                    skippedSuspiciousLines.Add($"{roomLabel} ({numericTokens.Count} cột số)");
                continue;
            }

            if (!TryParsePdfUtilityRowNumbers(
                numericTokens,
                pdfHasElectricPriceColumn,
                out var electricOldIndex,
                out var electricNewIndex,
                out var eConsDec,
                out var ePriceDec,
                out var eAmtDec,
                out var waterOldIndex,
                out var waterNewIndex,
                out var wConsDec,
                out var wSupplyDec,
                out var wDrainDec,
                out var wAmt,
                out var grandTotal))
            {
                if (IsLikelyRoomIdentifier(roomLabel))
                    skippedSuspiciousLines.Add($"{roomLabel} ({numericTokens.Count} cột số)");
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

        if (parsedRows.Count == 0)
            throw new InvalidDataException("Không trích xuất được dòng số liệu điện nước nào từ tệp PDF. Vui lòng tải tệp Excel (.xlsx/.csv) gốc hoặc PDF xuất trực tiếp từ bảng tính Excel.");

        if (skippedSuspiciousLines.Count > 0)
        {
            var sample = string.Join(", ", skippedSuspiciousLines.Take(5));
            var suffix = skippedSuspiciousLines.Count > 5 ? $" (+{skippedSuspiciousLines.Count - 5} dòng khác)" : string.Empty;
            result.ParserWarnings.Add($"Có {skippedSuspiciousLines.Count} dòng trong PDF không đủ 10–12 cột số liệu chuẩn đã được bỏ qua: {sample}{suffix}.");
        }

        AssignPdfBuildingCodes(parsedRows, buildingLabels);
        foreach (var parsedRow in parsedRows)
        {
            result.Rows.Add(parsedRow.Row);
        }

        return result;
    }

    private static void AssignPdfBuildingCodes(
        List<(ParsedUtilitySheetRow Row, int PageIndex, double Y)> parsedRows,
        List<(int PageIndex, double Y, string BuildingCode)> buildingLabels)
    {
        // Precompute split boundaries per page so unequal-height merged building blocks
        // (e.g. A7 with 27 rows followed by A8 with 13 rows) split at numeric room jumps
        // instead of misassigning bottom rows of the larger block to the smaller block below.
        var pageBoundaries = new Dictionary<int, (List<(double Y, string BuildingCode)> Labels, List<double> SplitYs)>();
        foreach (var pageGroup in buildingLabels.GroupBy(l => l.PageIndex))
        {
            var labels = pageGroup
                .OrderByDescending(l => l.Y)
                .Select(l => (l.Y, l.BuildingCode))
                .ToList();
            var pageRows = parsedRows
                .Where(r => r.PageIndex == pageGroup.Key)
                .OrderByDescending(r => r.Y)
                .ToList();

            var splitYs = new List<double>();
            for (var k = 0; k < labels.Count - 1; k++)
            {
                var upperY = labels[k].Y;
                var lowerY = labels[k + 1].Y;
                var midpointY = (upperY + lowerY) / 2.0;

                // Inspect rows vertically between upper label center and lower label center
                var betweenRows = pageRows
                    .Where(r => r.Y <= upperY + 4.0 && r.Y >= lowerY - 4.0)
                    .OrderByDescending(r => r.Y)
                    .ToList();

                double? jumpSplitY = null;
                int? prevNum = null;
                double prevY = 0;
                foreach (var row in betweenRows)
                {
                    if (TryExtractPureRoomNumber(row.Row.RawRoomLabel, out var currentNum))
                    {
                        if (prevNum.HasValue && (currentNum - prevNum.Value > 5 || currentNum < prevNum.Value))
                        {
                            // Strong building boundary signal (e.g. A7 ends at 114, A8 starts at 150)
                            jumpSplitY = (prevY + row.Y) / 2.0;
                            break;
                        }
                        prevNum = currentNum;
                        prevY = row.Y;
                    }
                }

                splitYs.Add(jumpSplitY ?? midpointY);
            }

            pageBoundaries[pageGroup.Key] = (labels, splitYs);
        }

        string? lastKnownBuilding = null;
        foreach (var parsedRow in parsedRows)
        {
            var isDormRoomCode = IsLikelyRoomIdentifier(parsedRow.Row.RawRoomLabel);
            if (!isDormRoomCode)
            {
                // Named non-student/warden rooms (e.g. "Dung" at the end of the sheet) do not belong
                // to the previous building unless a building label sits directly on the same row.
                var sameRowLabel = buildingLabels
                    .Where(l => l.PageIndex == parsedRow.PageIndex && Math.Abs(l.Y - parsedRow.Y) <= 6.0)
                    .Select(l => l.BuildingCode)
                    .FirstOrDefault();
                parsedRow.Row.RawBuildingCode = sameRowLabel ?? string.Empty;
                continue;
            }

            string? buildingCode = null;
            if (pageBoundaries.TryGetValue(parsedRow.PageIndex, out var pageInfo) && pageInfo.Labels.Count > 0)
            {
                var bandIndex = 0;
                while (bandIndex < pageInfo.SplitYs.Count && parsedRow.Y < pageInfo.SplitYs[bandIndex])
                {
                    bandIndex++;
                }
                buildingCode = pageInfo.Labels[bandIndex].BuildingCode;
            }

            if (!string.IsNullOrEmpty(buildingCode))
                lastKnownBuilding = buildingCode;
            else
                buildingCode = lastKnownBuilding;

            parsedRow.Row.RawBuildingCode = buildingCode ?? string.Empty;
        }
    }

    private static bool TryExtractPureRoomNumber(string roomLabel, out int number)
    {
        number = 0;
        var compact = NormalizeCompact(roomLabel);
        if (string.IsNullOrEmpty(compact)) return false;
        if (compact.StartsWith('p') && compact.Length > 1 && compact[1..].All(char.IsDigit))
            return int.TryParse(compact[1..], NumberStyles.None, CultureInfo.InvariantCulture, out number);
        if (compact.All(char.IsDigit))
            return int.TryParse(compact, NumberStyles.None, CultureInfo.InvariantCulture, out number);
        return false;
    }

    private static bool? DetectPdfHasElectricPriceColumn(IReadOnlyList<PdfTextLine> pdfLines, string fullNormalized)
    {
        foreach (var pdfLine in pdfLines.Take(50))
        {
            var collapsed = CollapseWhitespace(pdfLine.Text);
            if (!collapsed.Contains('=')) continue;

            var match = FormulaRowElectricSpanRegex().Match(collapsed);
            if (match.Success)
            {
                var between = match.Groups["between"].Value;
                return Regex.IsMatch(between, @"\b4\b", RegexOptions.CultureInvariant);
            }
        }

        if (ElectricRateHeaderRegex().IsMatch(fullNormalized))
            return true;

        return null;
    }

    private static bool TryParsePdfUtilityRowNumbers(
        IReadOnlyList<string> numericTokens,
        bool? pdfHasElectricPriceColumn,
        out int electricOldIndex,
        out int electricNewIndex,
        out decimal electricConsumption,
        out decimal? electricUnitPrice,
        out decimal electricAmount,
        out int waterOldIndex,
        out int waterNewIndex,
        out decimal waterConsumption,
        out decimal waterSupplyAmount,
        out decimal waterDrainageAmount,
        out decimal waterAmount,
        out decimal totalAmount)
    {
        electricOldIndex = 0;
        electricNewIndex = 0;
        electricConsumption = 0m;
        electricUnitPrice = null;
        electricAmount = 0m;
        waterOldIndex = 0;
        waterNewIndex = 0;
        waterConsumption = 0m;
        waterSupplyAmount = 0m;
        waterDrainageAmount = 0m;
        waterAmount = 0m;
        totalAmount = 0m;

        var count = numericTokens.Count;
        if (count is < 10 or > 12)
            return false;

        var nums = new decimal[count];
        for (var i = 0; i < count; i++)
        {
            if (!TryParseNumber(numericTokens[i], false, out nums[i]))
                return false;
        }

        if (count == 12)
        {
            // Standard 14-column KTX row:
            // [0] eOld, [1] eNew, [2] eCons, [3] ePrice, [4] eAmt,
            // [5] wOld, [6] wNew, [7] wCons, [8] wSup, [9] wDrain, [10] wAmt, [11] total
            if (!TryConvertPdfMeterIndex(nums[0], out electricOldIndex)
                || !TryConvertPdfMeterIndex(nums[1], out electricNewIndex)
                || !TryConvertPdfMeterIndex(nums[5], out waterOldIndex)
                || !TryConvertPdfMeterIndex(nums[6], out waterNewIndex))
            {
                return false;
            }

            electricConsumption = nums[2];
            electricUnitPrice = nums[3];
            electricAmount = nums[4];
            waterConsumption = nums[7];
            waterSupplyAmount = nums[8];
            waterDrainageAmount = nums[9];
            waterAmount = nums[10];
            totalAmount = nums[11];
            return true;
        }

        if (count == 10)
        {
            // 13-column KTX row (column 4 electric unit price omitted) with blank water total (e.g. negative water anomaly):
            // [0] eOld, [1] eNew, [2] eCons, [3] eAmt,
            // [4] wOld, [5] wNew, [6] wCons, [7] wSup, [8] wDrain, [9] total
            if (!TryConvertPdfMeterIndex(nums[0], out electricOldIndex)
                || !TryConvertPdfMeterIndex(nums[1], out electricNewIndex)
                || !TryConvertPdfMeterIndex(nums[4], out waterOldIndex)
                || !TryConvertPdfMeterIndex(nums[5], out waterNewIndex))
            {
                return false;
            }

            electricConsumption = nums[2];
            electricUnitPrice = null;
            electricAmount = nums[3];
            waterConsumption = nums[6];
            waterSupplyAmount = nums[7];
            waterDrainageAmount = nums[8];
            waterAmount = Math.Max(0m, waterSupplyAmount + waterDrainageAmount);
            totalAmount = nums[9];
            return true;
        }

        // count == 11: disambiguate between:
        // - Layout 13-col full row (no ePrice, includes wAmt):
        //   [0] eOld, [1] eNew, [2] eCons, [3] eAmt, [4] wOld, [5] wNew, [6] wCons, [7] wSup, [8] wDrain, [9] wAmt, [10] total
        // - Layout 14-col blank-wAmt row (has ePrice, omits wAmt):
        //   [0] eOld, [1] eNew, [2] eCons, [3] ePrice, [4] eAmt, [5] wOld, [6] wNew, [7] wCons, [8] wSup, [9] wDrain, [10] total
        int eOld13 = 0, eNew13 = 0, wOld13 = 0, wNew13 = 0;
        var valid13 = TryConvertPdfMeterIndex(nums[0], out eOld13)
            && TryConvertPdfMeterIndex(nums[1], out eNew13)
            && TryConvertPdfMeterIndex(nums[4], out wOld13)
            && TryConvertPdfMeterIndex(nums[5], out wNew13);

        int eOld14 = 0, eNew14 = 0, wOld14 = 0, wNew14 = 0;
        var valid14 = TryConvertPdfMeterIndex(nums[0], out eOld14)
            && TryConvertPdfMeterIndex(nums[1], out eNew14)
            && TryConvertPdfMeterIndex(nums[5], out wOld14)
            && TryConvertPdfMeterIndex(nums[6], out wNew14);

        if (!valid13 && !valid14)
            return false;

        var score13 = valid13 ? ScorePdf11As13ColumnLayout(nums, pdfHasElectricPriceColumn) : int.MinValue;
        var score14 = valid14 ? ScorePdf11As14ColumnBlankWaterLayout(nums, pdfHasElectricPriceColumn) : int.MinValue;

        var use13Col = score13 > score14 || (score13 == score14 && pdfHasElectricPriceColumn == false);
        if (use13Col && valid13)
        {
            electricOldIndex = eOld13;
            electricNewIndex = eNew13;
            electricConsumption = nums[2];
            electricUnitPrice = null;
            electricAmount = nums[3];
            waterOldIndex = wOld13;
            waterNewIndex = wNew13;
            waterConsumption = nums[6];
            waterSupplyAmount = nums[7];
            waterDrainageAmount = nums[8];
            waterAmount = nums[9];
            totalAmount = nums[10];
            return true;
        }

        if (!valid14)
            return false;

        electricOldIndex = eOld14;
        electricNewIndex = eNew14;
        electricConsumption = nums[2];
        electricUnitPrice = nums[3];
        electricAmount = nums[4];
        waterOldIndex = wOld14;
        waterNewIndex = wNew14;
        waterConsumption = nums[7];
        waterSupplyAmount = nums[8];
        waterDrainageAmount = nums[9];
        waterAmount = Math.Max(0m, waterSupplyAmount + waterDrainageAmount);
        totalAmount = nums[10];
        return true;
    }

    private static int ScorePdf11As13ColumnLayout(decimal[] nums, bool? pdfHasElectricPriceColumn)
    {
        var score = 0;
        var eCons = nums[2];
        var eAmt = nums[3];
        var wOld = nums[4];
        var wNew = nums[5];
        var wCons = nums[6];
        var wSup = nums[7];
        var wDrain = nums[8];
        var wAmt = nums[9];
        var total = nums[10];

        if (pdfHasElectricPriceColumn == false) score += 3;
        if (wNew - wOld == wCons) score += 4;
        if (Math.Abs((wSup + wDrain) - wAmt) <= 50m) score += 4;
        if (Math.Abs((eAmt + Math.Max(0m, wAmt)) - total) <= 50m) score += 4;

        if (eCons > 0m)
        {
            var impliedERate = eAmt / eCons;
            if (impliedERate is >= 500m and <= 15000m) score += 3;
        }
        else if (eCons == 0m && eAmt == 0m)
        {
            score += 2;
        }

        if (wCons != 0m)
        {
            var impliedWRate = Math.Abs(wSup / wCons);
            if (impliedWRate is >= 2000m and <= 50000m) score += 2;
        }

        return score;
    }

    private static int ScorePdf11As14ColumnBlankWaterLayout(decimal[] nums, bool? pdfHasElectricPriceColumn)
    {
        var score = 0;
        var eCons = nums[2];
        var ePrice = nums[3];
        var eAmt = nums[4];
        var wOld = nums[5];
        var wNew = nums[6];
        var wCons = nums[7];
        var wSup = nums[8];
        var wDrain = nums[9];
        var total = nums[10];

        if (pdfHasElectricPriceColumn == true) score += 3;
        if (ePrice is >= 500m and <= 15000m) score += 3;
        if (ePrice > 0m && Math.Abs(eCons * ePrice - eAmt) <= 50m) score += 5;
        if (wNew - wOld == wCons) score += 4;
        if (Math.Abs((eAmt + Math.Max(0m, wSup + wDrain)) - total) <= 50m) score += 4;

        if (wCons != 0m)
        {
            var impliedWRate = Math.Abs(wSup / wCons);
            if (impliedWRate is >= 2000m and <= 50000m) score += 2;
        }

        return score;
    }

    private static bool IsPdfNonDataLine(string line)
    {
        if (line.Contains('='))
            return true;

        var normalized = RemoveDiacritics(line).ToLowerInvariant();
        if (normalized.Contains("bang tong hop", StringComparison.Ordinal)
            || normalized.Contains("tien dien nuoc", StringComparison.Ordinal)
            || normalized.Contains("chi so dau", StringComparison.Ordinal)
            || normalized.Contains("chi so cuoi", StringComparison.Ordinal)
            || normalized.Contains("so tieu thu", StringComparison.Ordinal)
            || normalized.Contains("tong tien dien", StringComparison.Ordinal)
            || normalized.Contains("tong tien nuoc", StringComparison.Ordinal)
            || normalized.Contains("tong phai thu", StringComparison.Ordinal)
            || normalized.Contains("dv thoat nuoc", StringComparison.Ordinal)
            || normalized.Contains("thoat nuoc", StringComparison.Ordinal)
            || normalized.Contains("vat ", StringComparison.Ordinal)
            || normalized.Contains("vat%", StringComparison.Ordinal)
            || normalized.Contains("tong cong", StringComparison.Ordinal)
            || normalized.Contains("cong nha", StringComparison.Ordinal)
            || normalized.Contains("cong day", StringComparison.Ordinal)
            || normalized.Contains("cong toa", StringComparison.Ordinal)
            || normalized.Contains("cong khu", StringComparison.Ordinal)
            || normalized.Contains("truong dai hoc", StringComparison.Ordinal)
            || normalized.Contains("dai hoc thai nguyen", StringComparison.Ordinal)
            || normalized.Contains("cong hoa xa hoi", StringComparison.Ordinal)
            || normalized.Contains("doc lap", StringComparison.Ordinal)
            || normalized.Contains("ban quan ly", StringComparison.Ordinal)
            || normalized.Contains("nguoi lap", StringComparison.Ordinal)
            || normalized.Contains("ke toan", StringComparison.Ordinal)
            || normalized.Contains("bang chu", StringComparison.Ordinal))
            return true;

        return false;
    }

    private static bool IsRealNumericToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (!token.Any(char.IsDigit)) return false;
        if (token.Contains('/') || token.Contains('%') || token.Contains('=')) return false;
        return TryParseNumber(token, false, out _);
    }

    private static bool IsLikelyRoomIdentifier(string roomLabel)
    {
        var compact = NormalizeCompact(roomLabel);
        if (string.IsNullOrEmpty(compact) || compact.Length > 12) return false;
        if (compact.StartsWith("th", StringComparison.Ordinal)) return true;
        if (compact.StartsWith('p') && compact.Length > 1 && compact[1..].All(char.IsDigit)) return true;
        if (compact.All(char.IsDigit) && int.TryParse(compact, NumberStyles.None, CultureInfo.InvariantCulture, out var num) && num is >= 1 and <= 999)
            return true;
        return false;
    }

    private static bool IsPdfUtilityRowCandidate(string roomLabel, IReadOnlyCollection<string> valueTokens)
    {
        var room = NormalizeCompact(roomLabel);
        if (string.IsNullOrEmpty(room))
            return false;

        if (Regex.IsMatch($"{roomLabel} {string.Join(' ', valueTokens)}", @"^\s*\d+\s*/\s*\d+\s*$", RegexOptions.CultureInvariant))
            return false;

        if (room is "p" or "phong" or "tong" or "tongcong" or "cong" or "thang"
            or "page" or "pageno" or "trang" or "trangso" or "sotrang"
            or "chi" or "chisodau" or "chisocuoi" or "tieuthu" or "sotieuthu"
            or "dien" or "nuoc" or "gia" or "don" or "dongia" or "vat" or "tien" or "tongtien"
            or "d" or "day" or "toa" or "toanha" or "nha" or "ky" or "nam" or "ngay" or "so"
            or "stt" or "total" or "totalamount" or "subtotal" or "dv" or "bang" or "truong" or "ban" or "khu")
            return false;

        // Ignore prose/heading/footer lines that have many non-numeric text words.
        var nonNumericWordCount = valueTokens.Count(token => !TryParseNumber(token, false, out _) && token.Any(char.IsLetter));
        if (nonNumericWordCount >= 3)
            return false;

        // Require multiple real digit-bearing numeric values (lone hyphens like "A - B" do not count).
        var realNumericCount = valueTokens.Count(IsRealNumericToken);
        if (realNumericCount < 4)
            return false;

        if (valueTokens.Any(token => NormalizeCompact(token) is "page" or "pageno" or "trang" or "of"))
            return false;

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
        if (raw.Count == 0) return raw;

        // Split combined building-room tokens like "A1-P1" or "A1-101"
        var bldRoomSplit = Regex.Match(raw[0], @"^(A(?:[1-9]|1[0-9]|20))[-_](.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (bldRoomSplit.Success)
        {
            raw[0] = bldRoomSplit.Groups[1].Value.ToUpperInvariant();
            raw.Insert(1, bldRoomSplit.Groups[2].Value);
        }

        var mergeIdx = 0;
        if (raw.Count >= 3 && int.TryParse(raw[0], NumberStyles.None, CultureInfo.InvariantCulture, out _) && BuildingCodeRegex().IsMatch(raw[1]))
            mergeIdx = 2;
        else if (raw.Count >= 2 && BuildingCodeRegex().IsMatch(raw[0]))
            mergeIdx = 1;

        if (raw.Count > mergeIdx + 1)
        {
            var tok = raw[mergeIdx];
            var next = raw[mergeIdx + 1];

            // Merge "P 1" or "P. 101" -> "P1" / "P101"
            if ((tok.Equals("P", StringComparison.OrdinalIgnoreCase) || tok.Equals("P.", StringComparison.OrdinalIgnoreCase))
                && next.All(char.IsDigit))
            {
                raw[mergeIdx] = $"P{next}";
                raw.RemoveAt(mergeIdx + 1);
                return raw;
            }

            // Merge basement rooms: "TH bé", "TH to", "TH 1 A4", "TH A5", "TH1 A4", "TH2 A4"
            if (tok.Equals("TH", StringComparison.OrdinalIgnoreCase))
            {
                var nextNorm = NormalizeCompact(next);
                if (nextNorm is "be" or "nho" or "to")
                {
                    raw[mergeIdx] = $"{tok} {next}";
                    raw.RemoveAt(mergeIdx + 1);
                    if (raw.Count > mergeIdx + 1 && BuildingCodeRegex().IsMatch(raw[mergeIdx + 1]))
                        raw.RemoveAt(mergeIdx + 1);
                    return raw;
                }

                if (BuildingCodeRegex().IsMatch(next))
                {
                    raw[mergeIdx] = $"TH{next.ToUpperInvariant()}";
                    raw.RemoveAt(mergeIdx + 1);
                    return raw;
                }

                // Merge "TH 1" or "TH 2" only if at least 10 numeric tokens still remain after merging.
                if (nextNorm is "1" or "2" && raw.Skip(mergeIdx + 2).Count(token => TryParseNumber(token, false, out _)) >= 10)
                {
                    var merged = $"TH{nextNorm}";
                    raw.RemoveAt(mergeIdx + 1);
                    if (raw.Count > mergeIdx + 1 && BuildingCodeRegex().IsMatch(raw[mergeIdx + 1]))
                    {
                        merged += raw[mergeIdx + 1].ToUpperInvariant();
                        raw.RemoveAt(mergeIdx + 1);
                    }
                    raw[mergeIdx] = merged;
                    return raw;
                }
            }
            else if (Regex.IsMatch(tok, @"^TH[12]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                && BuildingCodeRegex().IsMatch(next))
            {
                raw[mergeIdx] = $"{tok.ToUpperInvariant()}{next.ToUpperInvariant()}";
                raw.RemoveAt(mergeIdx + 1);
                return raw;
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

    private sealed record PdfTextItem(double X, double Y, double FontSize, string Text);
    private sealed record PdfTextLine(int PageIndex, double Y, string Text);
    private sealed record PdfFontCMap(Dictionary<int, string> Map, int ByteWidth);

    private readonly record struct PdfMatrix(double A, double B, double C, double D, double E, double F)
    {
        public static PdfMatrix Identity => new(1d, 0d, 0d, 1d, 0d, 0d);

        public static PdfMatrix Translate(double tx, double ty) => new(1d, 0d, 0d, 1d, tx, ty);

        public static PdfMatrix Multiply(PdfMatrix m1, PdfMatrix m2) => new(
            m1.A * m2.A + m1.B * m2.C,
            m1.A * m2.B + m1.B * m2.D,
            m1.C * m2.A + m1.D * m2.C,
            m1.C * m2.B + m1.D * m2.D,
            m1.E * m2.A + m1.F * m2.C + m2.E,
            m1.E * m2.B + m1.F * m2.D + m2.F);
    }

    private static List<PdfTextLine> ExtractPdfLines(byte[] pdfBytes)
    {
        var latin1 = Encoding.Latin1.GetString(pdfBytes);
        var objects = ParsePdfIndirectObjects(pdfBytes, latin1);

        // 1. Expand PDF 1.5+ compressed object streams (/Type /ObjStm)
        ExpandPdfObjectStreams(objects);

        // 2. Build per-font-object ToUnicode CMap dictionary (avoids glyph ID collisions between bold/regular fonts!)
        var fontObjCMaps = new Dictionary<int, PdfFontCMap>();
        var fallbackMap = new Dictionary<int, string>();
        var fallbackByteWidth = 2;

        foreach (var obj in objects.Values)
        {
            if (obj.StreamBytes is not null)
            {
                var streamText = Encoding.Latin1.GetString(obj.StreamBytes);
                if (streamText.Contains("beginbfchar", StringComparison.Ordinal) || streamText.Contains("beginbfrange", StringComparison.Ordinal))
                {
                    var cmap = new Dictionary<int, string>();
                    var byteWidth = ParseToUnicodeCMap(streamText, cmap);
                    fontObjCMaps[obj.Number] = new PdfFontCMap(cmap, byteWidth);
                    foreach (var kv in cmap)
                        fallbackMap.TryAdd(kv.Key, kv.Value);
                }
            }
        }
        var fallbackCMap = new PdfFontCMap(fallbackMap, fallbackByteWidth);

        // Resolve font objects -> their ToUnicode stream object
        var resolvedFontCMaps = new Dictionary<int, PdfFontCMap>();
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

        // 3. Extract text page-by-page in true /Pages /Kids document order
        var pageObjects = ResolveOrderedPageObjects(objects);

        var allLines = new List<PdfTextLine>();
        if (pageObjects.Count > 0)
        {
            var pageIndex = 0;
            foreach (var page in pageObjects)
            {
                var currentPageIndex = pageIndex++;
                var resourcesText = ResolveEffectiveResourcesText(page, objects);
                var pageFontMap = ResolveFontCMapsFromResources(resourcesText, objects, resolvedFontCMaps);
                var pageXObjects = ResolveXObjectMapFromResources(resourcesText, objects);
                var contentStreams = ResolvePageContentStreams(page, objects);
                if (contentStreams.Count == 0) continue;

                var combinedStream = string.Join("\n", contentStreams);
                var items = ParsePdfContentStreamTextItems(
                    combinedStream,
                    pageFontMap,
                    fallbackCMap,
                    pageXObjects,
                    objects,
                    resolvedFontCMaps,
                    PdfMatrix.Identity,
                    depth: 0);
                AppendClusteredLines(items, allLines, currentPageIndex);
            }
        }

        // 4. Fallback for minimal synthetic PDFs without /Type /Page wrappers
        if (allLines.Count == 0)
        {
            var fallbackFontMap = new Dictionary<string, PdfFontCMap>(StringComparer.Ordinal);
            var emptyXObjects = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var obj in objects.Values)
            {
                if (obj.StreamBytes is null) continue;
                var text = Encoding.Latin1.GetString(obj.StreamBytes);
                if (text.Contains("beginbfchar", StringComparison.Ordinal) || text.Contains("beginbfrange", StringComparison.Ordinal))
                    continue;
                if (text.Contains("BT", StringComparison.Ordinal) && (text.Contains("Tj", StringComparison.Ordinal) || text.Contains("TJ", StringComparison.Ordinal)))
                {
                    var items = ParsePdfContentStreamTextItems(
                        text,
                        fallbackFontMap,
                        fallbackCMap,
                        emptyXObjects,
                        objects,
                        resolvedFontCMaps,
                        PdfMatrix.Identity,
                        depth: 0);
                    AppendClusteredLines(items, allLines, pageIndex: 0);
                }
            }
        }

        return allLines;
    }

    private static List<PdfIndirectObject> ResolveOrderedPageObjects(Dictionary<int, PdfIndirectObject> objects)
    {
        var ordered = new List<PdfIndirectObject>();
        var visited = new HashSet<int>();

        // Find root /Pages object(s) (no /Parent)
        var rootPages = objects.Values
            .Where(o => Regex.IsMatch(o.HeaderText, @"/Type\s*/Pages\b") && !Regex.IsMatch(o.HeaderText, @"/Parent\s+\d+\s+\d+\s+R"))
            .OrderBy(o => o.Number)
            .ToList();

        void Traverse(PdfIndirectObject node)
        {
            if (!visited.Add(node.Number)) return;
            if (Regex.IsMatch(node.HeaderText, @"/Type\s*/Page\b(?!s)"))
            {
                ordered.Add(node);
                return;
            }
            var kidsMatch = Regex.Match(node.HeaderText, @"/Kids\s*\[([\s\S]*?)\]");
            if (!kidsMatch.Success) return;
            foreach (Match m in Regex.Matches(kidsMatch.Groups[1].Value, @"(\d+)\s+\d+\s+R"))
            {
                if (int.TryParse(m.Groups[1].Value, out var kidNum) && objects.TryGetValue(kidNum, out var kid))
                    Traverse(kid);
            }
        }

        foreach (var root in rootPages)
            Traverse(root);

        // Append any /Type /Page objects not reachable from /Pages tree (e.g. minimal PDFs)
        foreach (var page in objects.Values
            .Where(o => Regex.IsMatch(o.HeaderText, @"/Type\s*/Page\b(?!s)") && !visited.Contains(o.Number))
            .OrderBy(o => o.Number))
        {
            ordered.Add(page);
        }

        return ordered;
    }

    private static Dictionary<int, PdfIndirectObject> ParsePdfIndirectObjects(byte[] pdfBytes, string latin1)
    {
        var objects = new Dictionary<int, PdfIndirectObject>();
        var objHeaderRegex = new Regex(@"(?:^|[\r\n\s])(\d+)\s+\d+\s+obj\b");
        var pos = 0;

        while (pos < latin1.Length)
        {
            var match = objHeaderRegex.Match(latin1, pos);
            if (!match.Success) break;

            var objNum = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var bodyStart = match.Index + match.Length;
            var endObjPos = latin1.IndexOf("endobj", bodyStart, StringComparison.Ordinal);
            if (endObjPos < 0) break;

            var streamPos = FindStreamKeyword(latin1, bodyStart, endObjPos);
            if (streamPos >= 0)
            {
                var headerText = latin1.Substring(bodyStart, streamPos - bodyStart);
                var dataStart = streamPos + 6;
                if (dataStart < pdfBytes.Length && pdfBytes[dataStart] == '\r') dataStart++;
                if (dataStart < pdfBytes.Length && pdfBytes[dataStart] == '\n') dataStart++;

                var endStreamPos = -1;
                var lenMatch = Regex.Match(headerText, @"/Length\s+(\d+)(?!\s+\d+\s+R)");
                if (lenMatch.Success
                    && int.TryParse(lenMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var declaredLen)
                    && declaredLen >= 0
                    && dataStart + declaredLen < latin1.Length)
                {
                    var probeStart = dataStart + declaredLen;
                    var probeWindow = Math.Min(32, latin1.Length - probeStart);
                    var probePos = latin1.IndexOf("endstream", probeStart, probeWindow, StringComparison.Ordinal);
                    if (probePos >= 0)
                        endStreamPos = probePos;
                }

                if (endStreamPos < 0)
                    endStreamPos = latin1.IndexOf("endstream", dataStart, StringComparison.Ordinal);

                if (endStreamPos < 0)
                {
                    pos = bodyStart;
                    continue;
                }

                var realEndObjPos = latin1.IndexOf("endobj", endStreamPos + 9, StringComparison.Ordinal);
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
                pos = realEndObjPos >= 0 ? realEndObjPos + 6 : endStreamPos + 9;
            }
            else
            {
                objects[objNum] = new PdfIndirectObject
                {
                    Number = objNum,
                    HeaderText = latin1.Substring(bodyStart, endObjPos - bodyStart)
                };
                pos = endObjPos + 6;
            }
        }

        return objects;
    }

    private static int FindStreamKeyword(string latin1, int start, int limit)
    {
        var searchPos = start;
        while (searchPos < limit)
        {
            var idx = latin1.IndexOf("stream", searchPos, limit - searchPos, StringComparison.Ordinal);
            if (idx < 0) return -1;
            var prevOk = idx == start || char.IsWhiteSpace(latin1[idx - 1]) || latin1[idx - 1] == '>';
            var afterIdx = idx + 6;
            var nextOk = afterIdx < latin1.Length && (latin1[afterIdx] == '\r' || latin1[afterIdx] == '\n');
            if (prevOk && nextOk) return idx;
            searchPos = idx + 6;
        }
        return -1;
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

    private static string ResolveEffectiveResourcesText(PdfIndirectObject obj, Dictionary<int, PdfIndirectObject> objects)
    {
        var current = obj;
        var visited = new HashSet<int>();
        while (current is not null && visited.Add(current.Number))
        {
            var resRef = Regex.Match(current.HeaderText, @"/Resources\s+(\d+)\s+\d+\s+R");
            if (resRef.Success && int.TryParse(resRef.Groups[1].Value, out var resObjNum) && objects.TryGetValue(resObjNum, out var resObj))
                return resObj.HeaderText;

            if (current.HeaderText.Contains("/Resources", StringComparison.Ordinal))
                return current.HeaderText;

            var parentRef = Regex.Match(current.HeaderText, @"/Parent\s+(\d+)\s+\d+\s+R");
            if (parentRef.Success && int.TryParse(parentRef.Groups[1].Value, out var parentObjNum) && objects.TryGetValue(parentObjNum, out var parentObj))
                current = parentObj;
            else
                break;
        }
        return obj.HeaderText;
    }

    private static Dictionary<string, PdfFontCMap> ResolveFontCMapsFromResources(
        string resourcesText,
        Dictionary<int, PdfIndirectObject> objects,
        Dictionary<int, PdfFontCMap> resolvedFontCMaps)
    {
        var map = new Dictionary<string, PdfFontCMap>(StringComparer.Ordinal);
        var fontDictText = ExtractSubDictionaryText(resourcesText, "/Font", objects) ?? resourcesText;

        foreach (Match m in Regex.Matches(fontDictText, @"/([A-Za-z0-9_\-\+\.]+)\s+(\d+)\s+\d+\s+R"))
        {
            var alias = m.Groups[1].Value;
            if (int.TryParse(m.Groups[2].Value, out var fObjNum) && resolvedFontCMaps.TryGetValue(fObjNum, out var cmap))
            {
                map[alias] = cmap;
            }
        }

        return map;
    }

    private static Dictionary<string, int> ResolveXObjectMapFromResources(
        string resourcesText,
        Dictionary<int, PdfIndirectObject> objects)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        var xObjText = ExtractSubDictionaryText(resourcesText, "/XObject", objects);
        if (string.IsNullOrEmpty(xObjText)) return map;

        foreach (Match m in Regex.Matches(xObjText, @"/([A-Za-z0-9_\-\+\.]+)\s+(\d+)\s+\d+\s+R"))
        {
            if (int.TryParse(m.Groups[2].Value, out var objNum))
                map[m.Groups[1].Value] = objNum;
        }
        return map;
    }

    private static string? ExtractSubDictionaryText(string dictText, string keyName, Dictionary<int, PdfIndirectObject> objects)
    {
        var refMatch = Regex.Match(dictText, $@"{Regex.Escape(keyName)}\s+(\d+)\s+\d+\s+R");
        if (refMatch.Success && int.TryParse(refMatch.Groups[1].Value, out var refNum) && objects.TryGetValue(refNum, out var refObj))
            return refObj.HeaderText;

        var inlineMatch = Regex.Match(dictText, $@"{Regex.Escape(keyName)}\s*<<");
        if (!inlineMatch.Success) return null;

        var start = inlineMatch.Index + inlineMatch.Length;
        var depth = 1;
        for (var i = start; i + 1 < dictText.Length; i++)
        {
            if (dictText[i] == '<' && dictText[i + 1] == '<') { depth++; i++; }
            else if (dictText[i] == '>' && dictText[i + 1] == '>')
            {
                depth--;
                if (depth == 0) return dictText.Substring(start, i - start);
                i++;
            }
        }
        return null;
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

    private static void AppendClusteredLines(List<PdfTextItem> items, List<PdfTextLine> targetLines, int pageIndex)
    {
        if (items.Count == 0) return;

        var typicalFontSize = EstimateTypicalFontSize(items);
        var lineTolerance = EstimateLineGroupingTolerance(items, typicalFontSize);
        var sorted = items.OrderByDescending(i => i.Y).ThenBy(i => i.X).ToList();
        var lineBuckets = new List<(double Y, List<PdfTextItem> Parts)>();

        foreach (var item in sorted)
        {
            var bucket = lineBuckets.FirstOrDefault(b => Math.Abs(b.Y - item.Y) <= lineTolerance);
            if (bucket.Parts is null)
            {
                lineBuckets.Add((item.Y, [item]));
            }
            else
            {
                bucket.Parts.Add(item);
            }
        }

        foreach (var bucket in lineBuckets.OrderByDescending(b => b.Y))
        {
            var orderedParts = bucket.Parts.OrderBy(p => p.X).ToList();
            var sb = new StringBuilder();
            double? previousEndX = null;
            double previousFontSize = typicalFontSize;
            foreach (var part in orderedParts)
            {
                if (previousEndX.HasValue && sb.Length > 0 && !char.IsWhiteSpace(sb[^1]))
                {
                    var minFont = Math.Min(previousFontSize, part.FontSize);
                    var spaceThreshold = Math.Max(0.05d, minFont * 0.20d);
                    if (part.X - previousEndX.Value > spaceThreshold)
                        sb.Append(' ');
                }
                sb.Append(part.Text);
                previousEndX = part.X + EstimateRenderedTextWidth(part.Text, part.FontSize);
                previousFontSize = part.FontSize;
            }
            var lineStr = CollapseWhitespace(sb.ToString());
            if (!string.IsNullOrWhiteSpace(lineStr))
                targetLines.Add(new PdfTextLine(pageIndex, bucket.Y, lineStr));
        }
    }

    private static double EstimateTypicalFontSize(List<PdfTextItem> items)
    {
        var sizes = items.Select(i => i.FontSize).Where(s => s > 0.05d).OrderBy(s => s).ToArray();
        if (sizes.Length == 0) return 10d;
        return sizes[sizes.Length / 2];
    }

    private static double EstimateRenderedTextWidth(string text, double fontSize)
    {
        if (string.IsNullOrEmpty(text) || fontSize <= 0d) return 0d;
        var units = 0d;
        foreach (var ch in text)
        {
            units += ch switch
            {
                ' ' => 0.25d,
                '.' or ',' or ':' or ';' or '!' or '|' or '\'' or '`' or 'i' or 'l' or 'I' => 0.24d,
                '-' or '–' or '(' or ')' or '/' or 't' or 'f' or 'r' or 'j' => 0.34d,
                >= '0' and <= '9' => 0.48d,
                >= 'A' and <= 'Z' => 0.58d,
                _ => 0.46d
            };
        }
        return units * fontSize;
    }

    private static double EstimateLineGroupingTolerance(List<PdfTextItem> items, double typicalFontSize)
    {
        var baselines = items.Select(item => item.Y).Distinct().OrderBy(y => y).ToArray();
        if (baselines.Length < 2)
            return Math.Clamp(typicalFontSize * 0.30d, 0.05d, 3.5d);

        // Ignore sub-line micro-jitter (e.g. bold vs regular font baseline offsets on the same table row).
        var microJitterFloor = typicalFontSize >= 2d
            ? Math.Max(1.0d, typicalFontSize * 0.35d)
            : Math.Max(0.05d, typicalFontSize * 0.35d);

        var rowGaps = new List<double>();
        for (var i = 0; i < baselines.Length - 1; i++)
        {
            var gap = baselines[i + 1] - baselines[i];
            if (gap >= microJitterFloor)
                rowGaps.Add(gap);
        }

        if (rowGaps.Count == 0)
            return Math.Clamp(typicalFontSize * 0.30d, 0.05d, 3.5d);

        rowGaps.Sort();
        var middle = rowGaps.Count / 2;
        var typicalRowPitch = rowGaps.Count % 2 == 0
            ? (rowGaps[middle - 1] + rowGaps[middle]) / 2d
            : rowGaps[middle];

        var minTol = typicalFontSize >= 2d ? Math.Min(1.5d, typicalFontSize * 0.25d) : 0.05d;
        var maxTol = Math.Max(3.5d, typicalFontSize * 0.55d);
        return Math.Clamp(typicalRowPitch * 0.35d, minTol, maxTol);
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

    private static int ParseToUnicodeCMap(string cmapText, Dictionary<int, string> map)
    {
        var maxSourceHexLen = 0;
        foreach (Match section in Regex.Matches(cmapText, @"begincodespacerange([\s\S]*?)endcodespacerange"))
        {
            foreach (Match m in Regex.Matches(section.Groups[1].Value, @"<([0-9A-Fa-f]+)>"))
                maxSourceHexLen = Math.Max(maxSourceHexLen, m.Groups[1].Value.Length);
        }

        var bfCharRegex = new Regex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>");
        foreach (Match section in Regex.Matches(cmapText, @"beginbfchar([\s\S]*?)endbfchar"))
        {
            foreach (Match m in bfCharRegex.Matches(section.Groups[1].Value))
            {
                maxSourceHexLen = Math.Max(maxSourceHexLen, m.Groups[1].Value.Length);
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
                maxSourceHexLen = Math.Max(maxSourceHexLen, m.Groups[1].Value.Length);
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
                maxSourceHexLen = Math.Max(maxSourceHexLen, m.Groups[1].Value.Length);
                var start = Convert.ToInt32(m.Groups[1].Value, 16);
                var end = Convert.ToInt32(m.Groups[2].Value, 16);
                var dstStart = Convert.ToInt32(m.Groups[3].Value, 16);
                for (var code = start; code <= end && code - start < 4096; code++)
                {
                    map[code] = char.ConvertFromUtf32(dstStart + (code - start));
                }
            }
        }

        return maxSourceHexLen <= 2 && maxSourceHexLen > 0 ? 1 : 2;
    }

    private static string DecodeUtf16Hex(string hex)
    {
        if (hex.Length % 2 != 0) hex = "0" + hex;
        var bytes = Convert.FromHexString(hex);
        return bytes.Length >= 2 ? Encoding.BigEndianUnicode.GetString(bytes) : Encoding.Latin1.GetString(bytes);
    }

    private enum PdfTokenKind { Number, Name, LiteralString, HexString, Array, Operator }
    private sealed record PdfToken(PdfTokenKind Kind, string Text, List<PdfToken>? ArrayItems = null);

    private static List<PdfTextItem> ParsePdfContentStreamTextItems(
        string stream,
        Dictionary<string, PdfFontCMap> pageFontCMaps,
        PdfFontCMap fallbackCMap,
        Dictionary<string, int> pageXObjects,
        Dictionary<int, PdfIndirectObject> allObjects,
        Dictionary<int, PdfFontCMap> resolvedFontCMaps,
        PdfMatrix initialCtm,
        int depth)
    {
        var items = new List<PdfTextItem>();
        if (depth > 5 || string.IsNullOrEmpty(stream)) return items;

        var tokens = TokenizePdfContentStream(stream);
        var ctmStack = new Stack<PdfMatrix>();
        var ctm = initialCtm;
        var inText = false;
        var tm = PdfMatrix.Identity;
        var tlm = PdfMatrix.Identity;
        var leading = 0d;
        var fontSize = 10d;
        var horizontalScale = 1d;
        var activeCMap = fallbackCMap;
        var operands = new List<PdfToken>(8);

        static double AsNumber(PdfToken token)
            => double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) ? val : 0d;

        void EmitText(string rawText)
        {
            var txt = rawText.Trim();
            if (string.IsNullOrEmpty(txt)) return;
            var render = PdfMatrix.Multiply(tm, ctm);
            var scaleX = Math.Sqrt(render.A * render.A + render.B * render.B) * horizontalScale;
            var effFontSize = Math.Max(0.1d, Math.Abs(fontSize) * (scaleX > 0.0001d ? scaleX : 1d));
            items.Add(new PdfTextItem(render.E, render.F, effFontSize, txt));
        }

        string DecodeToken(PdfToken token) => token.Kind switch
        {
            PdfTokenKind.LiteralString => DecodePdfLiteralString(token.Text, activeCMap),
            PdfTokenKind.HexString => DecodePdfHexString(token.Text, activeCMap),
            _ => string.Empty
        };

        foreach (var token in tokens)
        {
            if (token.Kind != PdfTokenKind.Operator)
            {
                operands.Add(token);
                continue;
            }

            switch (token.Text)
            {
                case "q":
                    ctmStack.Push(ctm);
                    break;
                case "Q":
                    if (ctmStack.Count > 0) ctm = ctmStack.Pop();
                    break;
                case "cm":
                    if (operands.Count >= 6)
                    {
                        var n = operands.Count;
                        var m = new PdfMatrix(
                            AsNumber(operands[n - 6]), AsNumber(operands[n - 5]),
                            AsNumber(operands[n - 4]), AsNumber(operands[n - 3]),
                            AsNumber(operands[n - 2]), AsNumber(operands[n - 1]));
                        ctm = PdfMatrix.Multiply(m, ctm);
                    }
                    break;
                case "BT":
                    inText = true;
                    tm = PdfMatrix.Identity;
                    tlm = PdfMatrix.Identity;
                    break;
                case "ET":
                    inText = false;
                    break;
                case "Tf":
                    if (operands.Count >= 2)
                    {
                        var fontAlias = operands[^2].Text.TrimStart('/');
                        fontSize = AsNumber(operands[^1]);
                        if (Math.Abs(fontSize) < 0.001d) fontSize = 10d;
                        activeCMap = pageFontCMaps.TryGetValue(fontAlias, out var specific) ? specific : fallbackCMap;
                    }
                    break;
                case "Tz":
                    if (operands.Count >= 1)
                    {
                        var pct = AsNumber(operands[^1]);
                        if (pct > 1d) horizontalScale = pct / 100d;
                    }
                    break;
                case "Tm":
                    if (operands.Count >= 6)
                    {
                        var n = operands.Count;
                        tm = tlm = new PdfMatrix(
                            AsNumber(operands[n - 6]), AsNumber(operands[n - 5]),
                            AsNumber(operands[n - 4]), AsNumber(operands[n - 3]),
                            AsNumber(operands[n - 2]), AsNumber(operands[n - 1]));
                    }
                    break;
                case "Td":
                case "TD":
                    if (operands.Count >= 2)
                    {
                        var tx = AsNumber(operands[^2]);
                        var ty = AsNumber(operands[^1]);
                        tlm = PdfMatrix.Multiply(PdfMatrix.Translate(tx, ty), tlm);
                        tm = tlm;
                        if (token.Text == "TD")
                            leading = -ty;
                    }
                    break;
                case "TL":
                    if (operands.Count >= 1)
                        leading = AsNumber(operands[^1]);
                    break;
                case "T*":
                    tlm = PdfMatrix.Multiply(PdfMatrix.Translate(0d, -leading), tlm);
                    tm = tlm;
                    break;
                case "Tj":
                    if (inText && operands.Count >= 1)
                        EmitText(DecodeToken(operands[^1]));
                    break;
                case "'":
                    if (inText && operands.Count >= 1)
                    {
                        tlm = PdfMatrix.Multiply(PdfMatrix.Translate(0d, -leading), tlm);
                        tm = tlm;
                        EmitText(DecodeToken(operands[^1]));
                    }
                    break;
                case "\"":
                    if (inText && operands.Count >= 1)
                    {
                        tlm = PdfMatrix.Multiply(PdfMatrix.Translate(0d, -leading), tlm);
                        tm = tlm;
                        EmitText(DecodeToken(operands[^1]));
                    }
                    break;
                case "TJ":
                    if (inText && operands.Count >= 1 && operands[^1].Kind == PdfTokenKind.Array && operands[^1].ArrayItems is { } arr)
                    {
                        var sb = new StringBuilder();
                        foreach (var piece in arr)
                        {
                            if (piece.Kind is PdfTokenKind.LiteralString or PdfTokenKind.HexString)
                                sb.Append(DecodeToken(piece));
                            else if (piece.Kind == PdfTokenKind.Number && AsNumber(piece) < -180d)
                                sb.Append(' ');
                        }
                        EmitText(sb.ToString());
                    }
                    break;
                case "Do":
                    if (operands.Count >= 1)
                    {
                        var xName = operands[^1].Text.TrimStart('/');
                        if (pageXObjects.TryGetValue(xName, out var xObjNum)
                            && allObjects.TryGetValue(xObjNum, out var xObj)
                            && xObj.StreamBytes is not null
                            && Regex.IsMatch(xObj.HeaderText, @"/Subtype\s*/Form\b"))
                        {
                            var formCtm = ctm;
                            var matMatch = Regex.Match(xObj.HeaderText, @"/Matrix\s*\[\s*(-?\d*\.?\d+)\s+(-?\d*\.?\d+)\s+(-?\d*\.?\d+)\s+(-?\d*\.?\d+)\s+(-?\d*\.?\d+)\s+(-?\d*\.?\d+)\s*\]");
                            if (matMatch.Success)
                            {
                                var formMatrix = new PdfMatrix(
                                    double.Parse(matMatch.Groups[1].Value, CultureInfo.InvariantCulture),
                                    double.Parse(matMatch.Groups[2].Value, CultureInfo.InvariantCulture),
                                    double.Parse(matMatch.Groups[3].Value, CultureInfo.InvariantCulture),
                                    double.Parse(matMatch.Groups[4].Value, CultureInfo.InvariantCulture),
                                    double.Parse(matMatch.Groups[5].Value, CultureInfo.InvariantCulture),
                                    double.Parse(matMatch.Groups[6].Value, CultureInfo.InvariantCulture));
                                formCtm = PdfMatrix.Multiply(formMatrix, ctm);
                            }

                            var formRes = ResolveEffectiveResourcesText(xObj, allObjects);
                            var formFonts = ResolveFontCMapsFromResources(formRes, allObjects, resolvedFontCMaps);
                            foreach (var kv in pageFontCMaps) formFonts.TryAdd(kv.Key, kv.Value);
                            var formXObjs = ResolveXObjectMapFromResources(formRes, allObjects);
                            var formItems = ParsePdfContentStreamTextItems(
                                Encoding.Latin1.GetString(xObj.StreamBytes),
                                formFonts,
                                fallbackCMap,
                                formXObjs,
                                allObjects,
                                resolvedFontCMaps,
                                formCtm,
                                depth + 1);
                            items.AddRange(formItems);
                        }
                    }
                    break;
            }

            operands.Clear();
        }

        return items;
    }

    private static List<PdfToken> TokenizePdfContentStream(string stream)
    {
        var tokens = new List<PdfToken>();
        var i = 0;
        var len = stream.Length;

        static bool IsDelimiter(char ch) => ch is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';

        PdfToken? ReadNext()
        {
            while (i < len)
            {
                var ch = stream[i];
                if (char.IsWhiteSpace(ch)) { i++; continue; }
                if (ch == '%')
                {
                    while (i < len && stream[i] != '\n' && stream[i] != '\r') i++;
                    continue;
                }
                break;
            }
            if (i >= len) return null;

            var c = stream[i];
            if (c == '(')
            {
                var start = i++;
                var depth = 1;
                while (i < len && depth > 0)
                {
                    if (stream[i] == '\\') { i += 2; continue; }
                    if (stream[i] == '(') depth++;
                    else if (stream[i] == ')') depth--;
                    i++;
                }
                return new PdfToken(PdfTokenKind.LiteralString, stream.Substring(start, i - start));
            }
            if (c == '<')
            {
                if (i + 1 < len && stream[i + 1] == '<')
                {
                    // Skip inline dictionary << ... >>
                    i += 2;
                    var d = 1;
                    while (i + 1 < len && d > 0)
                    {
                        if (stream[i] == '<' && stream[i + 1] == '<') { d++; i += 2; }
                        else if (stream[i] == '>' && stream[i + 1] == '>') { d--; i += 2; }
                        else i++;
                    }
                    return ReadNext();
                }
                var start = i++;
                while (i < len && stream[i] != '>') i++;
                if (i < len) i++;
                return new PdfToken(PdfTokenKind.HexString, stream.Substring(start, i - start));
            }
            if (c == '[')
            {
                i++;
                var arr = new List<PdfToken>();
                while (i < len)
                {
                    while (i < len && char.IsWhiteSpace(stream[i])) i++;
                    if (i < len && stream[i] == ']') { i++; break; }
                    var inner = ReadNext();
                    if (inner is null) break;
                    arr.Add(inner);
                }
                return new PdfToken(PdfTokenKind.Array, "[]", arr);
            }
            if (c == '/')
            {
                var start = i++;
                while (i < len && !char.IsWhiteSpace(stream[i]) && !IsDelimiter(stream[i])) i++;
                return new PdfToken(PdfTokenKind.Name, stream.Substring(start, i - start));
            }
            if (c is '>' or ']' or '{' or '}' or ')')
            {
                i++;
                return ReadNext();
            }

            var tokStart = i;
            while (i < len && !char.IsWhiteSpace(stream[i]) && !IsDelimiter(stream[i])) i++;
            var word = stream.Substring(tokStart, i - tokStart);
            if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                return new PdfToken(PdfTokenKind.Number, word);
            return new PdfToken(PdfTokenKind.Operator, word);
        }

        while (i < len)
        {
            var tok = ReadNext();
            if (tok is null) break;
            tokens.Add(tok);
        }

        return tokens;
    }

    private static string DecodePdfLiteralString(string literal, PdfFontCMap cmap)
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

    private static string DecodePdfHexString(string hexToken, PdfFontCMap cmap)
    {
        var hex = Regex.Replace(hexToken.Trim('<', '>'), @"\s+", "");
        if (hex.Length == 0) return string.Empty;
        if (hex.Length % 2 != 0) hex += "0";

        // Try 2-byte CID lookup first if CMap is 2-byte populated
        if (cmap.Map.Count > 0 && cmap.ByteWidth >= 2 && hex.Length % 4 == 0)
        {
            var sb = new StringBuilder();
            var matchedAny = false;
            for (var i = 0; i < hex.Length; i += 4)
            {
                var code = Convert.ToInt32(hex.Substring(i, 4), 16);
                if (cmap.Map.TryGetValue(code, out var mapped))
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
            if (cmap.Map.TryGetValue(b, out var mapped))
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
