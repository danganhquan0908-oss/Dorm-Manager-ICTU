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

    [Fact]
    public async Task Realistic_excel_exported_pdf_with_headers_hyphens_subtotals_split_numbers_bold_jitter_and_cm_transform_parses_cleanly()
    {
        var (conn, ctx, _) = await CreateSeededDbAsync();
        await using var _ = conn;
        await using var __ = ctx;

        var service = new UtilityImportService(ctx, new UtilityWorkbookReader(), new SePayService(CreateSePayConfig()));

        // Simulates real Microsoft Excel / Chrome Print-to-PDF quirks:
        // - Hyphenated school banner + title with year + wrapped VAT header + formula row
        // - Bold total column slightly offset in Y (699.3 vs 700.0)
        // - Kerning-split thousands number ("781" + ".280" and "1.005" + ".440")
        // - Subtotal row with 7 summed columns + Vietnamese date footer + page number
        // - Second row rendered inside a flipped/translated CTM ("q 1 0 0 1 0 -20 cm ... Q")
        var pdfContent = """
BT
/F1 10 Tf
1 0 0 1 40 780 Tm (DAI HOC THAI NGUYEN - KY TUC XA) Tj
1 0 0 1 40 764 Tm (BANG TONG HOP TIEN DIEN NUOC PHAI THU KTX THANG 10/2026) Tj
1 0 0 1 40 748 Tm (Gia 2380+VAT 8% Tieu thu*11800*VAT 5% DV thoat nuoc 1500d*VAT 8%) Tj
1 0 0 1 40 734 Tm (1 2 3=2-1 4 5=4*3 6 7 8=7-6 9 10 11 12=11+5) Tj
1 0 0 1 25 700 Tm (A1) Tj
1 0 0 1 55 700 Tm (P) Tj
1 0 0 1 65 700 Tm (1) Tj
1 0 0 1 95 700 Tm (3264) Tj
1 0 0 1 135 700 Tm (3568) Tj
1 0 0 1 175 700 Tm (304) Tj
1 0 0 1 210 700 Tm (2570) Tj
1 0 0 1 250 700 Tm (781) Tj
1 0 0 1 264.5 700 Tm (.280) Tj
1 0 0 1 305 700 Tm (190) Tj
1 0 0 1 340 700 Tm (206) Tj
1 0 0 1 375 700 Tm (16) Tj
1 0 0 1 410 700 Tm (198.240) Tj
1 0 0 1 465 700 Tm (25.920) Tj
1 0 0 1 515 700 Tm (224.160) Tj
1 0 0 1 570 699.3 Tm (1.005) Tj
1 0 0 1 592 699.3 Tm (.440) Tj
ET
q
1 0 0 1 0 -18 cm
BT
/F1 10 Tf
1 0 0 1 55 700 Tm (2 30539 31180 641 2570 1.647.370 253 296 43 532.770 69.660 602.430 2.249.800) Tj
ET
Q
BT
/F1 10 Tf
1 0 0 1 40 660 Tm (Cong nha A1 945 2.428.650 59 731.010 95.580 826.590 3.255.240) Tj
1 0 0 1 40 640 Tm (Thai Nguyen, ngay 02 thang 11 nam 2026) Tj
1 0 0 1 260 620 Tm (Trang 1 / 4) Tj
ET
""";

        var pdfBytes = BuildMinimalFlatePdf(pdfContent);
        using var ms = new MemoryStream(pdfBytes);
        var preview = await service.PreviewAsync(ms, "BangDienNuoc-10-2026.pdf");

        preview.SourceFormat.Should().Be("PDF");
        preview.PeriodMonth.Should().Be(10);
        preview.PeriodYear.Should().Be(2026);
        preview.ReadyCount.Should().Be(2);
        preview.ErrorCount.Should().Be(0);
        preview.Rows.Should().Contain(r => r.MatchedBuildingCode == "A1" && r.MatchedRoomNumber == "P1" && r.TotalAmount == 1005440m);
        preview.Rows.Should().Contain(r => r.MatchedBuildingCode == "A1" && r.MatchedRoomNumber == "P2" && r.TotalAmount == 2249800m);
        preview.TotalCollectibleAmount.Should().Be(1005440m + 2249800m);
    }

    [Fact]
    public async Task Official_ktx_13_column_november_2026_pdf_without_electric_price_column_parses_all_rows_and_auto_detects_rates()
    {
        var (conn, ctx, _) = await CreateSeededDbAsync();
        await using var _ = conn;
        await using var __ = ctx;

        var service = new UtilityImportService(ctx, new UtilityWorkbookReader(), new SePayService(CreateSePayConfig()));

        var pdfContent = """
BT
/F1 10 Tf
1 0 0 1 40 780 Tm (BANG TONG HOP TIEN DIEN NUOC PHAI THU KTX THANG 11/2026) Tj
1 0 0 1 40 764 Tm (Tieu thu*13400* VAT 5% DV thoat nuoc (Tieu thu*1500d* VAT 8%)) Tj
1 0 0 1 40 748 Tm (1 2 3=2-1 5=4*3 6 7 8=7-6 9 10 11 12=11+5) Tj
1 0 0 1 25 710 Tm (A1) Tj
1 0 0 1 55 710 Tm (1 3568 3911 343 881.510 206 227 21 295.470 34.020 329.490 1.211.000) Tj
1 0 0 1 55 692 Tm (2 26307 26510 203 521.710 3571 3571 0 - 0 0 521.710) Tj
1 0 0 1 25 660 Tm (A4) Tj
1 0 0 1 55 660 Tm (TH be 28452 28452 0 0 246 265 19 267.330 30.780 298.110 298.110) Tj
1 0 0 1 55 642 Tm (TH1 41745 42076 331 850.670 272 286 14 196.980 22.680 219.660 1.070.330) Tj
1 0 0 1 25 610 Tm (A5) Tj
1 0 0 1 55 610 Tm (TH 14629 14790 161 413.770 1085 1106 21 295.470 34.020 329.490 743.260) Tj
1 0 0 1 25 580 Tm (A11) Tj
1 0 0 1 55 580 Tm (216 51089 51314 125 321.250 4545 4545 -6 (84.420) -9.720 321.250) Tj
1 0 0 1 55 562 Tm (Dung 17681 18137 456 1.171.920 4609 4634 25 351.750 40.500 392.250 1.564.170) Tj
ET
""";

        var pdfBytes = BuildMinimalFlatePdf(pdfContent);
        using var ms = new MemoryStream(pdfBytes);
        var preview = await service.PreviewAsync(ms, "Dien_nuoc_KTX_T11.2026.pdf");

        preview.SourceFormat.Should().Be("PDF");
        preview.PeriodMonth.Should().Be(11);
        preview.PeriodYear.Should().Be(2026);
        preview.DetectedElectricUnitPrice.Should().Be(2570m);
        preview.DetectedWaterSupplyUnitPrice.Should().Be(14070m);
        preview.DetectedWaterDrainageUnitPrice.Should().Be(1620m);
        preview.DetectedWaterUnitPrice.Should().Be(15690m);
        preview.TotalRows.Should().Be(7);
        preview.ReadyCount.Should().Be(5);
        preview.ErrorCount.Should().Be(1);
        preview.UnmatchedRoomCount.Should().Be(1);
        preview.Warnings.Should().NotContain(w => w.Contains("không đủ", StringComparison.OrdinalIgnoreCase));

        var p1 = preview.Rows.Single(r => r.MatchedBuildingCode == "A1" && r.MatchedRoomNumber == "P1");
        p1.ElectricOldIndex.Should().Be(3568);
        p1.ElectricNewIndex.Should().Be(3911);
        p1.ElectricConsumption.Should().Be(343m);
        p1.ElectricUnitPrice.Should().Be(2570m);
        p1.ElectricAmount.Should().Be(881510m);
        p1.WaterOldIndex.Should().Be(206);
        p1.WaterNewIndex.Should().Be(227);
        p1.WaterConsumption.Should().Be(21m);
        p1.WaterSupplyAmount.Should().Be(295470m);
        p1.WaterDrainageAmount.Should().Be(34020m);
        p1.WaterAmount.Should().Be(329490m);
        p1.TotalAmount.Should().Be(1211000m);
        p1.Status.Should().Be(UtilityImportRowStatus.Ready);

        var p2 = preview.Rows.Single(r => r.MatchedBuildingCode == "A1" && r.MatchedRoomNumber == "P2");
        p2.WaterConsumption.Should().Be(0m);
        p2.WaterAmount.Should().Be(0m);
        p2.TotalAmount.Should().Be(521710m);
        p2.Status.Should().Be(UtilityImportRowStatus.Ready);

        var a4ThBe = preview.Rows.Single(r => r.MatchedBuildingCode == "A4" && r.MatchedRoomNumber == "TH");
        a4ThBe.ElectricConsumption.Should().Be(0m);
        a4ThBe.ElectricAmount.Should().Be(0m);
        a4ThBe.WaterConsumption.Should().Be(19m);
        a4ThBe.TotalAmount.Should().Be(298110m);
        a4ThBe.Status.Should().Be(UtilityImportRowStatus.Ready);

        var a11Anomaly = preview.Rows.Single(r => r.MatchedBuildingCode == "A11" && r.MatchedRoomNumber == "P216");
        a11Anomaly.WaterConsumption.Should().Be(-6m);
        a11Anomaly.Status.Should().Be(UtilityImportRowStatus.Error);

        preview.Rows.Should().Contain(r =>
            r.RawRoomLabel == "Dung"
            && r.RawBuildingCode == string.Empty
            && r.Status == UtilityImportRowStatus.UnmatchedRoom
            && r.Note != null
            && r.Note.StartsWith("Phòng quản sinh", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unequal_height_pdf_building_blocks_keep_room_111_in_A7_and_mark_Dung_as_warden_room()
    {
        var (conn, ctx, _) = await CreateSeededDbAsync();
        await using var _ = conn;
        await using var __ = ctx;

        var a7 = new Building { Code = "A7", Name = "Tòa A7", Area = BuildingArea.North, DesignatedGender = Gender.Male, TotalRooms = 3, Capacity = 18 };
        var a8 = new Building { Code = "A8", Name = "Tòa A8", Area = BuildingArea.North, DesignatedGender = Gender.Male, TotalRooms = 2, Capacity = 12 };
        ctx.Buildings.AddRange(a7, a8);
        await ctx.SaveChangesAsync();

        ctx.Rooms.AddRange(
            new Room { BuildingId = a7.Id, RoomNumber = "P109", Floor = 3, Capacity = 5, QrToken = "t-a7-p109" },
            new Room { BuildingId = a7.Id, RoomNumber = "P110", Floor = 3, Capacity = 4, QrToken = "t-a7-p110" },
            new Room { BuildingId = a7.Id, RoomNumber = "P112", Floor = 3, Capacity = 6, QrToken = "t-a7-p112" },
            new Room { BuildingId = a8.Id, RoomNumber = "P150", Floor = 1, Capacity = 4, QrToken = "t-a8-p150" },
            new Room { BuildingId = a8.Id, RoomNumber = "P151", Floor = 1, Capacity = 7, QrToken = "t-a8-p151" }
        );
        await ctx.SaveChangesAsync();

        var service = new UtilityImportService(ctx, new UtilityWorkbookReader(), new SePayService(CreateSePayConfig()));

        // A7 label is centered much higher (Y=720) than room 111 (Y=520), while A8 label sits closer (Y=450).
        // Room 111 must still be identified as Tòa A7 (NOT A8), and trailing "Dung" must be recognized as Phòng quản sinh (NOT A8).
        var pdfContent = """
BT
/F1 10 Tf
1 0 0 1 40 780 Tm (BANG TONG HOP TIEN DIEN NUOC PHAI THU KTX THANG 11/2026) Tj
1 0 0 1 40 760 Tm (1 2 3=2-1 5=4*3 6 7 8=7-6 9 10 11 12=11+5) Tj
1 0 0 1 25 720 Tm (A7) Tj
1 0 0 1 55 560 Tm (109 26407 26591 184 472.880 454 461 7 98.490 11.340 109.830 582.710) Tj
1 0 0 1 55 540 Tm (110 44820 45100 280 719.600 6769 6809 40 562.800 64.800 627.600 1.347.200) Tj
1 0 0 1 55 520 Tm (111 50571 51259 488 1.254.160 807 847 28 393.960 45.360 439.320 1.693.480) Tj
1 0 0 1 55 500 Tm (112 23161 23436 275 706.750 4209 4232 23 323.610 37.260 360.870 1.067.620) Tj
1 0 0 1 25 450 Tm (A8) Tj
1 0 0 1 55 460 Tm (150 15269 15378 109 280.130 83 99 16 225.120 25.920 251.040 531.170) Tj
1 0 0 1 55 440 Tm (151 24477 24650 173 444.610 2731 2740 9 126.630 14.580 141.210 585.820) Tj
1 0 0 1 55 420 Tm (Dung 17681 18137 456 1.171.920 4609 4634 25 351.750 40.500 392.250 1.564.170) Tj
ET
""";

        var pdfBytes = BuildMinimalFlatePdf(pdfContent);
        using var ms = new MemoryStream(pdfBytes);
        var preview = await service.PreviewAsync(ms, "Dien_nuoc_KTX_T11.2026.pdf");

        preview.ReadyCount.Should().Be(5);
        preview.UnmatchedRoomCount.Should().Be(2);

        var row111 = preview.Rows.Single(r => r.RawRoomLabel == "111");
        row111.Status.Should().Be(UtilityImportRowStatus.UnmatchedRoom);
        row111.RawBuildingCode.Should().Be("A7");
        row111.Note.Should().Contain("Tòa A7");

        var rowDung = preview.Rows.Single(r => r.RawRoomLabel == "Dung");
        rowDung.Status.Should().Be(UtilityImportRowStatus.UnmatchedRoom);
        rowDung.RawBuildingCode.Should().BeEmpty();
        rowDung.Note.Should().StartWith("Phòng quản sinh");
    }

    [Fact]
    public async Task Official_ktx_13_column_csv_without_electric_price_column_auto_derives_electric_price_and_imports_cleanly()
    {
        var (conn, ctx, _) = await CreateSeededDbAsync();
        await using var _ = conn;
        await using var __ = ctx;

        var service = new UtilityImportService(ctx, new UtilityWorkbookReader(), new SePayService(CreateSePayConfig()));

        var csv = string.Join("\n",
        [
            "BẢNG TỔNG HỢP TIỀN ĐIỆN NƯỚC PHẢI THU KTX,,,,,,,,,,,,",
            "THÁNG 11/2026,,,,,,,,,,,,",
            "D,P,Tiền điện,,,,Tiền nước,,,,,,Tổng phải thu",
            "D,P,Chỉ số đầu,Chỉ số cuối,Số tiêu thụ,Tổng tiền điện,Chỉ số đầu,Chỉ số cuối,Số tiêu thụ,Tiêu thụ*13400* VAT 5%,DV thoát nước (1500*VAT 8%),Tổng tiền nước,Tổng phải thu",
            ",,1,2,3=2-1,5=4*3,6,7,8=7-6,9,10,11,12=11+5",
            "A1,1,3568,3911,343,881.510,206,227,21,295.470,34.020,329.490,1.211.000",
            "A1,2,31180,31765,585,1.503.450,296,326,30,422.100,48.600,470.700,1.974.150"
        ]);

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var preview = await service.PreviewAsync(ms, "DienNuoc-11-2026.csv");

        preview.PeriodMonth.Should().Be(11);
        preview.PeriodYear.Should().Be(2026);
        preview.DetectedElectricUnitPrice.Should().Be(2570m);
        preview.DetectedWaterSupplyUnitPrice.Should().Be(14070m);
        preview.DetectedWaterDrainageUnitPrice.Should().Be(1620m);
        preview.DetectedWaterUnitPrice.Should().Be(15690m);
        preview.ReadyCount.Should().Be(2);
        preview.ErrorCount.Should().Be(0);
        preview.TotalCollectibleAmount.Should().Be(1211000m + 1974150m);
    }

    [Fact]
    public async Task Official_ktx_14_column_pdf_with_11_number_negative_water_row_preserves_14_column_alignment()
    {
        var (conn, ctx, _) = await CreateSeededDbAsync();
        await using var _ = conn;
        await using var __ = ctx;

        var service = new UtilityImportService(ctx, new UtilityWorkbookReader(), new SePayService(CreateSePayConfig()));

        var pdfContent = """
BT
/F1 10 Tf
1 0 0 1 40 780 Tm (BANG TONG HOP TIEN DIEN NUOC PHAI THU KTX THANG 10/2026) Tj
1 0 0 1 40 760 Tm (1 2 3=2-1 4 5=4*3 6 7 8=7-6 9 10 11 12=11+5) Tj
1 0 0 1 25 720 Tm (A1) Tj
1 0 0 1 55 720 Tm (1 3264 3568 304 2570 781.280 190 206 16 198.240 25.920 224.160 1.005.440) Tj
1 0 0 1 55 700 Tm (2 500 550 50 2570 128.500 900 890 -10 (123.900) -16.200 128.500) Tj
ET
""";

        var pdfBytes = BuildMinimalFlatePdf(pdfContent);
        using var ms = new MemoryStream(pdfBytes);
        var preview = await service.PreviewAsync(ms, "DienNuoc-10-2026.pdf");

        preview.ReadyCount.Should().Be(1);
        preview.ErrorCount.Should().Be(1);

        var p2 = preview.Rows.Single(r => r.MatchedBuildingCode == "A1" && r.MatchedRoomNumber == "P2");
        p2.ElectricUnitPrice.Should().Be(2570m);
        p2.ElectricAmount.Should().Be(128500m);
        p2.WaterOldIndex.Should().Be(900);
        p2.WaterNewIndex.Should().Be(890);
        p2.WaterConsumption.Should().Be(-10m);
        p2.Status.Should().Be(UtilityImportRowStatus.Error);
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
