using System.IO.Compression;
using System.Text;
using DormFix.Application.DTOs.Billing;
using DormFix.Application.Services;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace DormFix.UnitTests.Application.Billing;

public sealed class UtilityImportServiceTests
{
    private static IConfiguration CreateSePayConfig()
        => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SePay:QrBaseUrl"] = "https://qr.sepay.vn/img",
            ["SePay:WebhookApiKey"] = $"unit-test-{Guid.NewGuid():N}",
            ["SePay:KtxBankCode"] = "VCB",
            ["SePay:KtxBankName"] = "Vietcombank",
            ["SePay:KtxAccountNumber"] = "101000888999",
            ["SePay:KtxAccountHolderName"] = "BAN QUAN LY KTX",
            ["SePay:MpsBankCode"] = "MB",
            ["SePay:MpsAccountNumber"] = "202000555666",
            ["SePay:MpsAccountHolderName"] = "NHA XE MPS"
        }).Build();

    private static async Task<(SqliteConnection Connection, DormFixDbContext Context, int WardenId)> CreateSeededDbAsync()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(conn).Options;
        var ctx = new DormFixDbContext(options);
        await ctx.Database.EnsureCreatedAsync();

        var warden = new User
        {
            StudentCode = "QS001",
            FullName = "Quản sinh UnitTest",
            PasswordHash = "hash",
            Role = UserRole.Warden,
            Status = UserStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        ctx.Users.Add(warden);

        var a1 = new Building { Code = "A1", Name = "Tòa A1", Area = BuildingArea.South, DesignatedGender = Gender.Male, TotalRooms = 2, Capacity = 14 };
        var a4 = new Building { Code = "A4", Name = "Tòa A4", Area = BuildingArea.South, DesignatedGender = Gender.Male, TotalRooms = 2, Capacity = 10 };
        var a5 = new Building { Code = "A5", Name = "Tòa A5", Area = BuildingArea.North, DesignatedGender = Gender.Male, TotalRooms = 2, Capacity = 10 };
        var a11 = new Building { Code = "A11", Name = "Tòa A11", Area = BuildingArea.North, DesignatedGender = Gender.Male, TotalRooms = 1, Capacity = 6 };
        ctx.Buildings.AddRange(a1, a4, a5, a11);
        await ctx.SaveChangesAsync();

        ctx.Rooms.AddRange(
            new Room { BuildingId = a1.Id, RoomNumber = "P1", Floor = 1, Capacity = 7, QrToken = "t-a1-p1" },
            new Room { BuildingId = a1.Id, RoomNumber = "P2", Floor = 1, Capacity = 7, QrToken = "t-a1-p2" },
            new Room { BuildingId = a4.Id, RoomNumber = "TH1A4", Floor = 0, Capacity = 5, QrToken = "t-a4-th1" },
            new Room { BuildingId = a4.Id, RoomNumber = "TH", Floor = 0, Capacity = 5, QrToken = "t-a4-th" },
            new Room { BuildingId = a5.Id, RoomNumber = "THA5", Floor = 0, Capacity = 5, QrToken = "t-a5-th" },
            new Room { BuildingId = a11.Id, RoomNumber = "P216", Floor = 3, Capacity = 6, QrToken = "t-a11-p216" }
        );
        await ctx.SaveChangesAsync();
        return (conn, ctx, warden.Id);
    }

    [Fact]
    public async Task Official_ktx_14_column_xlsx_with_merged_buildings_and_drainage_auto_detects_prices_and_commits_cleanly()
    {
        var (conn, ctx, wardenId) = await CreateSeededDbAsync();
        await using var _ = conn;
        await using var __ = ctx;

        var reader = new UtilityWorkbookReader();
        var service = new UtilityImportService(ctx, reader, new SePayService(CreateSePayConfig()));

        // Build an exact replica of the real KTX Excel workbook ("BẢNG TỔNG HỢP TIỀN ĐIỆN NƯỚC PHẢI THU KTX THÁNG 10/2026")
        var xlsxBytes = BuildOfficialKtxXlsx(
            periodTitle: "THÁNG 10/2026",
            rows:
            [
                // A1 merged across P1 and P2 (Col A blank on second row, covered by <mergeCell ref="A6:A7"/>)
                ("A1", "1", 3264, 3568, 304, 2570, 781280, 190, 206, 16, 198240, 25920, 224160, 1005440),
                ("",   "2", 30539, 31180, 641, 2570, 1647370, 253, 296, 43, 532770, 69660, 602430, 2249800),
                // A4 basement aliases: "TH bé" -> TH, "TH1" -> TH1A4
                ("A4", "TH bé", 27925, 28452, 527, 2570, 1354390, 243, 246, 3, 37170, 4860, 42030, 1396420),
                ("",   "TH1", 41341, 41745, 404, 2570, 1038280, 260, 272, 12, 148680, 19440, 168120, 1206400),
                // A5 basement alias: "TH" -> THA5
                ("A5", "TH", 14393, 14629, 236, 2570, 606520, 1070, 1085, 15, 185850, 24300, 210150, 816670),
                // A11: room 216 + non-student row "Dung" (must be flagged UnmatchedRoom and skipped without crashing!)
                ("A11", "216", 30711, 30925, 214, 2570, 549980, 2880, 2892, 12, 148680, 19440, 168120, 718100),
                ("",    "Dung", 17152, 17681, 529, 2570, 1359530, 4580, 4609, 29, 359310, 46980, 406290, 1765820)
            ],
            merges: ["A6:A7", "A8:A9", "A11:A12"]);

        using var previewStream = new MemoryStream(xlsxBytes);
        var preview = await service.PreviewAsync(previewStream, "DienNuoc-10-2026.xlsx", todayVietnamOverride: new DateOnly(2026, 11, 1));

        preview.PeriodDetectedFromFile.Should().BeTrue();
        preview.PeriodMonth.Should().Be(10);
        preview.PeriodYear.Should().Be(2026);
        preview.DetectedElectricUnitPrice.Should().Be(2570m);
        preview.DetectedWaterUnitPrice.Should().Be(14010m);
        preview.DetectedWaterSupplyUnitPrice.Should().Be(12390m);
        preview.DetectedWaterDrainageUnitPrice.Should().Be(1620m);
        preview.ReadyCount.Should().Be(6);
        preview.UnmatchedRoomCount.Should().Be(1);
        preview.ErrorCount.Should().Be(0);
        preview.CanCommit.Should().BeTrue();

        var p1Row = preview.Rows.Single(r => r.MatchedBuildingCode == "A1" && r.MatchedRoomNumber == "P1");
        p1Row.ElectricAmount.Should().Be(781280m);
        p1Row.WaterSupplyAmount.Should().Be(198240m);
        p1Row.WaterDrainageAmount.Should().Be(25920m);
        p1Row.WaterAmount.Should().Be(224160m);
        p1Row.TotalAmount.Should().Be(1005440m);
        p1Row.SePayCode.Should().Be("Phong P1 chuyen tien dien nuoc");

        preview.Rows.Should().Contain(r => r.RawRoomLabel == "Dung" && r.Status == UtilityImportRowStatus.UnmatchedRoom);
        preview.Rows.Should().Contain(r => r.MatchedBuildingCode == "A4" && r.MatchedRoomNumber == "TH1A4");
        preview.Rows.Should().Contain(r => r.MatchedBuildingCode == "A5" && r.MatchedRoomNumber == "THA5");

        // Commit atomically without manually entering any tariff first!
        using var commitStream = new MemoryStream(xlsxBytes);
        var committed = await service.CommitAsync(
            commitStream,
            "DienNuoc-10-2026.xlsx",
            wardenUserId: wardenId,
            wardenName: "QS001",
            dueDate: new DateOnly(2026, 11, 15),
            todayVietnamOverride: new DateOnly(2026, 11, 1));

        committed.IssuedBillsCount.Should().Be(6);
        committed.SkippedUnmatchedCount.Should().Be(1);
        committed.AppliedElectricUnitPrice.Should().Be(2570m);
        committed.AppliedWaterUnitPrice.Should().Be(14010m);
        committed.TotalCollectibleAmount.Should().Be(1005440m + 2249800m + 1396420m + 1206400m + 816670m + 718100m);

        (await ctx.UtilityTariffs.CountAsync(t => t.IsApproved)).Should().Be(1);
        (await ctx.RoomUtilityBills.CountAsync()).Should().Be(6);

        // Re-previewing same file marks all 6 rooms as AlreadyIssued (idempotent, no overwrite!)
        using var secondPreviewStream = new MemoryStream(xlsxBytes);
        var secondPreview = await service.PreviewAsync(secondPreviewStream, "DienNuoc-10-2026.xlsx");
        secondPreview.ReadyCount.Should().Be(0);
        secondPreview.AlreadyIssuedCount.Should().Be(6);
    }

    [Fact]
    public async Task Csv_with_vietnamese_thousands_and_negative_water_anomaly_blocks_commit_until_skip_errors_enabled()
    {
        var (conn, ctx, wardenId) = await CreateSeededDbAsync();
        await using var _ = conn;
        await using var __ = ctx;

        var service = new UtilityImportService(ctx, new UtilityWorkbookReader(), new SePayService(CreateSePayConfig()));

        var csv = string.Join("\n",
        [
            "BẢNG TỔNG HỢP TIỀN ĐIỆN NƯỚC PHẢI THU KTX,,,,,,,,,,,,,",
            "THÁNG 10/2026,,,,,,,,,,,,,",
            "D,P,Tiền điện,,,,,Tiền nước,,,,,,Tổng phải thu",
            "D,P,Chỉ số đầu,Chỉ số cuối,Số tiêu thụ,Giá 2380+VAT 8%,Tổng tiền điện,Chỉ số đầu,Chỉ số cuối,Số tiêu thụ,Tiêu thụ*11800*VAT 5%,DV thoát nước (1500*VAT 8%),Tổng tiền nước,Tổng phải thu",
            ",,1,2,3=2-1,4,5=4*3,6,7,8=7-6,9,10,11,12=11+5",
            "A1,1,3264,3568,304,2570,781.280,190,206,16,198.240,25.920,224.160,1.005.440",
            "A1,2,30539,31180,641,2570,1.647.370,4875,4875,-6,(74.340),-9.720,0,1.647.370"
        ]);

        var bytes = Encoding.UTF8.GetBytes(csv);
        using var previewMs = new MemoryStream(bytes);
        var preview = await service.PreviewAsync(previewMs, "diennuoc.csv");

        preview.ReadyCount.Should().Be(1);
        preview.ErrorCount.Should().Be(1);

        using var blockedMs = new MemoryStream(bytes);
        var act = () => service.CommitAsync(blockedMs, "diennuoc.csv", wardenId, "QS001", skipErrorRows: false);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*lỗi*");

        using var allowedMs = new MemoryStream(bytes);
        var committed = await service.CommitAsync(allowedMs, "diennuoc.csv", wardenId, "QS001", skipErrorRows: true);
        committed.IssuedBillsCount.Should().Be(1);
        committed.SkippedErrorCount.Should().Be(1);
        committed.TotalCollectibleAmount.Should().Be(1005440m);
    }

    [Fact]
    public async Task Pdf_flatedecode_table_and_generated_xlsx_template_parse_accurately()
    {
        var (conn, ctx, _) = await CreateSeededDbAsync();
        await using var _ = conn;
        await using var __ = ctx;

        var reader = new UtilityWorkbookReader();
        var service = new UtilityImportService(ctx, reader, new SePayService(CreateSePayConfig()));

        // 1. Verify official Excel template generation produces valid OpenXML archive readable back by UtilityWorkbookReader
        var (templateBytes, fileName) = await service.GenerateTemplateAsync(11, 2026);
        fileName.Should().Be("Mau-Bang-Dien-Nuoc-KTX-11-2026.xlsx");
        using var tplMs = new MemoryStream(templateBytes);
        var parsedTpl = await reader.ReadAsync(tplMs, fileName);
        parsedTpl.DetectedPeriodMonth.Should().Be(11);
        parsedTpl.DetectedPeriodYear.Should().Be(2026);
        parsedTpl.Rows.Count.Should().Be(6);

        // 2. Verify minimal FlateDecode PDF containing KTX utility table parses accurately
        var pdfContent = """
BT
/F1 12 Tf
1 0 0 1 100 760 Tm (BANG TONG HOP TIEN DIEN NUOC PHAI THU KTX) Tj
1 0 0 1 200 740 Tm (THANG 10/2026) Tj
1 0 0 1 30 700 Tm (A1) Tj
1 0 0 1 60 700 Tm (1 3264 3568 304 2570 781.280 190 206 16 198.240 25.920 224.160 1.005.440) Tj
ET
""";
        var pdfBytes = BuildMinimalFlatePdf(pdfContent);
        using var pdfMs = new MemoryStream(pdfBytes);
        var preview = await service.PreviewAsync(pdfMs, "BangDienNuoc-10-2026.pdf");

        preview.SourceFormat.Should().Be("PDF");
        preview.PeriodMonth.Should().Be(10);
        preview.PeriodYear.Should().Be(2026);
        preview.DetectedElectricUnitPrice.Should().Be(2570m);
        preview.DetectedWaterUnitPrice.Should().Be(14010m);
        preview.ReadyCount.Should().Be(1);
        preview.TotalCollectibleAmount.Should().Be(1005440m);
    }

    [Fact]
    public async Task Multi_font_excel_style_pdf_with_separate_tounicode_cmaps_and_array_bfrange_decodes_without_collision()
    {
        var (conn, ctx, _) = await CreateSeededDbAsync();
        await using var _ = conn;
        await using var __ = ctx;

        var service = new UtilityImportService(ctx, new UtilityWorkbookReader(), new SePayService(CreateSePayConfig()));

        // Font F1 (regular) maps 0x0001='1', 0x0002='2', ...; Font F2 (bold total column) maps 0x0001='9' (intentionally conflicting CID!)
        var cmapF1 = """
/CIDInit /ProcSet findresource begin
1 beginbfrange
<0001> <000B> [<0030> <0031> <0032> <0033> <0034> <0035> <0036> <0037> <0038> <0039> <002E>]
endbfrange
end
""";
        var cmapF2 = """
/CIDInit /ProcSet findresource begin
1 beginbfrange
<0001> <000B> [<0039> <0038> <0037> <0036> <0035> <0034> <0033> <0032> <0031> <0030> <002E>]
endbfrange
end
""";
        // Encode string using F1 (0='0001', 1='0002', ..., 9='000A', '.'='000B')
        static string HexF1(string s) => string.Concat(s.Select(c => c == '.' ? "000B" : $"{(c - '0' + 1):X4}"));
        // Encode string using F2 (9='0001', 8='0002', ..., 0='000A', '.'='000B')
        static string HexF2(string s) => string.Concat(s.Select(c => c == '.' ? "000B" : $"{('9' - c + 1):X4}"));

        var pageStream = $"""
BT
/F1 10 Tf
1 0 0 1 60 700 Tm <{HexF1("1")}> Tj
1 0 0 1 90 700 Tm <{HexF1("3264")}> Tj
1 0 0 1 130 700 Tm <{HexF1("3568")}> Tj
1 0 0 1 170 700 Tm <{HexF1("304")}> Tj
1 0 0 1 210 700 Tm <{HexF1("2570")}> Tj
1 0 0 1 250 700 Tm <{HexF1("781.280")}> Tj
1 0 0 1 300 700 Tm <{HexF1("190")}> Tj
1 0 0 1 340 700 Tm <{HexF1("206")}> Tj
1 0 0 1 380 700 Tm <{HexF1("16")}> Tj
1 0 0 1 420 700 Tm <{HexF1("198.240")}> Tj
1 0 0 1 470 700 Tm <{HexF1("25.920")}> Tj
1 0 0 1 520 700 Tm <{HexF1("224.160")}> Tj
/F2 10 Tf
1 0 0 1 570 700 Tm <{HexF2("1.005.440")}> Tj
ET
""";

        var pdfBytes = BuildMultiFontPdf(cmapF1, cmapF2, pageStream);
        using var ms = new MemoryStream(pdfBytes);
        var preview = await service.PreviewAsync(ms, "KTX điện nước T10.2026.pdf");

        preview.PeriodMonth.Should().Be(10);
        preview.PeriodYear.Should().Be(2026);
        preview.DetectedElectricUnitPrice.Should().Be(2570m);
        preview.DetectedWaterUnitPrice.Should().Be(14010m);
        preview.ReadyCount.Should().Be(1);
        preview.Rows.Single().MatchedBuildingCode.Should().Be("A1");
        preview.Rows.Single().MatchedRoomNumber.Should().Be("P1");
        preview.Rows.Single().TotalAmount.Should().Be(1005440m);
    }

    private static byte[] BuildMultiFontPdf(string cmapF1, string cmapF2, string pageContent)
    {
        static byte[] Deflate(string s)
        {
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                var b = Encoding.ASCII.GetBytes(s);
                z.Write(b, 0, b.Length);
            }
            return ms.ToArray();
        }

        var c1 = Deflate(cmapF1);
        var c2 = Deflate(cmapF2);
        var ps = Deflate(pageContent);

        using var pdf = new MemoryStream();
        void W(string s) => pdf.Write(Encoding.ASCII.GetBytes(s));
        W("%PDF-1.7\n");
        W("1 0 obj\n<< /Type /Page /Resources << /Font << /F1 2 0 R /F2 3 0 R >> >> /Contents 6 0 R >>\nendobj\n");
        W("2 0 obj\n<< /Type /Font /Subtype /Type0 /ToUnicode 4 0 R >>\nendobj\n");
        W("3 0 obj\n<< /Type /Font /Subtype /Type0 /ToUnicode 5 0 R >>\nendobj\n");
        W($"4 0 obj\n<< /Length {c1.Length} /Filter /FlateDecode >>\nstream\n"); pdf.Write(c1); W("\nendstream\nendobj\n");
        W($"5 0 obj\n<< /Length {c2.Length} /Filter /FlateDecode >>\nstream\n"); pdf.Write(c2); W("\nendstream\nendobj\n");
        W($"6 0 obj\n<< /Length {ps.Length} /Filter /FlateDecode >>\nstream\n"); pdf.Write(ps); W("\nendstream\nendobj\n");
        W("%%EOF");
        return pdf.ToArray();
    }

    private static byte[] BuildOfficialKtxXlsx(
        string periodTitle,
        (string Bld, string Room, int EOld, int ENew, int ECons, decimal EPrice, decimal EAmt, int WOld, int WNew, int WCons, decimal WSup, decimal WDrain, decimal WAmt, decimal Total)[] rows,
        string[] merges)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string content)
            {
                var entry = archive.CreateEntry(name);
                using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                w.Write(content);
            }

            Add("[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>""");
            Add("_rels/.rels", """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            Add("xl/workbook.xml", """<?xml version="1.0" encoding="UTF-8"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Sheet1" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            Add("xl/_rels/workbook.xml.rels", """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>""");

            var sb = new StringBuilder();
            sb.Append("""<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
            sb.Append("""<row r="1"><c r="A1" t="inlineStr"><is><t>BẢNG TỔNG HỢP TIỀN ĐIỆN NƯỚC PHẢI THU KTX</t></is></c></row>""");
            sb.Append($"""<row r="2"><c r="A2" t="inlineStr"><is><t>{periodTitle}</t></is></c></row>""");
            sb.Append("""<row r="3"><c r="A3" t="inlineStr"><is><t>D</t></is></c><c r="B3" t="inlineStr"><is><t>P</t></is></c><c r="C3" t="inlineStr"><is><t>Tiền điện</t></is></c><c r="H3" t="inlineStr"><is><t>Tiền nước</t></is></c><c r="N3" t="inlineStr"><is><t>Tổng phải thu</t></is></c></row>""");
            sb.Append("""<row r="4"><c r="C4" t="inlineStr"><is><t>Chỉ số đầu</t></is></c><c r="D4" t="inlineStr"><is><t>Chỉ số cuối</t></is></c><c r="E4" t="inlineStr"><is><t>Số tiêu thụ</t></is></c><c r="F4" t="inlineStr"><is><t>Giá 2380+VAT 8%</t></is></c><c r="G4" t="inlineStr"><is><t>Tổng tiền điện</t></is></c><c r="H4" t="inlineStr"><is><t>Chỉ số đầu</t></is></c><c r="I4" t="inlineStr"><is><t>Chỉ số cuối</t></is></c><c r="J4" t="inlineStr"><is><t>Số tiêu thụ</t></is></c><c r="K4" t="inlineStr"><is><t>Tiêu thụ*11800*VAT 5%</t></is></c><c r="L4" t="inlineStr"><is><t>DV thoát nước (Tiêu thu*1500đ*VAT 8%)</t></is></c><c r="M4" t="inlineStr"><is><t>Tổng tiền nước</t></is></c></row>""");
            sb.Append("""<row r="5"><c r="C5" t="inlineStr"><is><t>1</t></is></c><c r="D5" t="inlineStr"><is><t>2</t></is></c><c r="E5" t="inlineStr"><is><t>3=2-1</t></is></c><c r="F5" t="inlineStr"><is><t>4</t></is></c><c r="G5" t="inlineStr"><is><t>5=4*3</t></is></c><c r="H5" t="inlineStr"><is><t>6</t></is></c><c r="I5" t="inlineStr"><is><t>7</t></is></c><c r="J5" t="inlineStr"><is><t>8=7-6</t></is></c><c r="K5" t="inlineStr"><is><t>9</t></is></c><c r="L5" t="inlineStr"><is><t>10</t></is></c><c r="M5" t="inlineStr"><is><t>11</t></is></c><c r="N5" t="inlineStr"><is><t>12=11+5</t></is></c></row>""");

            for (var i = 0; i < rows.Length; i++)
            {
                var r = 6 + i;
                var d = rows[i];
                sb.Append($"<row r=\"{r}\">");
                if (!string.IsNullOrEmpty(d.Bld))
                    sb.Append($"<c r=\"A{r}\" t=\"inlineStr\"><is><t>{d.Bld}</t></is></c>");
                sb.Append($"<c r=\"B{r}\" t=\"inlineStr\"><is><t>{d.Room}</t></is></c>");
                sb.Append($"<c r=\"C{r}\"><v>{d.EOld}</v></c>");
                sb.Append($"<c r=\"D{r}\"><v>{d.ENew}</v></c>");
                sb.Append($"<c r=\"E{r}\"><v>{d.ECons}</v></c>");
                sb.Append($"<c r=\"F{r}\"><v>{d.EPrice}</v></c>");
                sb.Append($"<c r=\"G{r}\"><v>{d.EAmt}</v></c>");
                sb.Append($"<c r=\"H{r}\"><v>{d.WOld}</v></c>");
                sb.Append($"<c r=\"I{r}\"><v>{d.WNew}</v></c>");
                sb.Append($"<c r=\"J{r}\"><v>{d.WCons}</v></c>");
                sb.Append($"<c r=\"K{r}\"><v>{d.WSup}</v></c>");
                sb.Append($"<c r=\"L{r}\"><v>{d.WDrain}</v></c>");
                sb.Append($"<c r=\"M{r}\"><v>{d.WAmt}</v></c>");
                sb.Append($"<c r=\"N{r}\"><v>{d.Total}</v></c>");
                sb.Append("</row>");
            }

            sb.Append("</sheetData>");
            if (merges.Length > 0)
            {
                sb.Append($"<mergeCells count=\"{merges.Length}\">");
                foreach (var m in merges) sb.Append($"<mergeCell ref=\"{m}\"/>");
                sb.Append("</mergeCells>");
            }
            sb.Append("</worksheet>");
            Add("xl/worksheets/sheet1.xml", sb.ToString());
        }
        return ms.ToArray();
    }

    private static byte[] BuildMinimalFlatePdf(string contentStreamText)
    {
        byte[] compressed;
        using (var outMs = new MemoryStream())
        {
            using (var zlib = new ZLibStream(outMs, CompressionLevel.Optimal, leaveOpen: true))
            {
                var raw = Encoding.ASCII.GetBytes(contentStreamText);
                zlib.Write(raw, 0, raw.Length);
            }
            compressed = outMs.ToArray();
        }

        using var pdf = new MemoryStream();
        void WriteAscii(string s) => pdf.Write(Encoding.ASCII.GetBytes(s));
        WriteAscii("%PDF-1.4\n1 0 obj\n<< /Length ");
        WriteAscii(compressed.Length.ToString());
        WriteAscii(" /Filter /FlateDecode >>\nstream\n");
        pdf.Write(compressed, 0, compressed.Length);
        WriteAscii("\nendstream\nendobj\n%%EOF");
        return pdf.ToArray();
    }
}
