using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using DormFix.Application.DTOs.Billing;
using DormFix.Application.DTOs.Common;
using DormFix.IntegrationTests.Infrastructure;
using FluentAssertions;
using Xunit;

namespace DormFix.IntegrationTests.Billing;

public sealed class UtilityImportControllerTests
{
    [Fact]
    public async Task Warden_bulk_imports_ktx_utility_csv_without_manual_pricing_and_student_receives_vietqr_invoice()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);
        using var student = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);

        // 1. Student is forbidden from downloading template or importing utility sheets
        var studentTplRes = await student.GetAsync("/api/utilities/import-template");
        studentTplRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. Warden downloads official Excel template (.xlsx)
        var wardenTplRes = await warden.GetAsync("/api/utilities/import-template?periodMonth=10&periodYear=2026");
        wardenTplRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var tplBytes = await wardenTplRes.Content.ReadAsByteArrayAsync();
        tplBytes.Length.Should().BeGreaterThan(500);

        // 3. Warden previews real KTX 14-column CSV with no manually entered tariff in DB yet
        var csv = string.Join("\n",
        [
            "BẢNG TỔNG HỢP TIỀN ĐIỆN NƯỚC PHẢI THU KTX,,,,,,,,,,,,,",
            "THÁNG 10/2026,,,,,,,,,,,,,",
            "D,P,Tiền điện,,,,,Tiền nước,,,,,,Tổng phải thu",
            "D,P,Chỉ số đầu,Chỉ số cuối,Số tiêu thụ,Giá 2380+VAT 8%,Tổng tiền điện,Chỉ số đầu,Chỉ số cuối,Số tiêu thụ,Tiêu thụ*11800*VAT 5%,DV thoát nước (Tiêu thu*1500đ*VAT 8%),Tổng tiền nước,Tổng phải thu",
            ",,1,2,3=2-1,4,5=4*3,6,7,8=7-6,9,10,11,12=11+5",
            "A1,101,3264,3568,304,2570,781.280,190,206,16,198.240,25.920,224.160,1.005.440",
            "A11,Dung,17152,17681,529,2570,1.359.530,4580,4609,29,359.310,46.980,406.290,1.765.820"
        ]);

        using var previewForm = new MultipartFormDataContent();
        var previewFile = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        previewFile.Headers.ContentType = MediaTypeHeaderValue.Parse("text/csv");
        previewForm.Add(previewFile, "file", "BangDienNuoc-10-2026.csv");

        var previewRes = await warden.PostAsync("/api/utilities/import/preview", previewForm);
        previewRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var previewBody = await previewRes.Content.ReadFromJsonAsync<ApiResponse<UtilityImportPreviewDto>>();
        previewBody!.Data!.PeriodMonth.Should().Be(10);
        previewBody.Data.PeriodYear.Should().Be(2026);
        previewBody.Data.DetectedElectricUnitPrice.Should().Be(2570m);
        previewBody.Data.DetectedWaterUnitPrice.Should().Be(14010m);
        previewBody.Data.ReadyCount.Should().Be(1);
        previewBody.Data.UnmatchedRoomCount.Should().Be(1);
        previewBody.Data.TotalCollectibleAmount.Should().Be(1005440m);

        // 4. Warden commits batch import atomically
        using var commitForm = new MultipartFormDataContent();
        var commitFile = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        commitFile.Headers.ContentType = MediaTypeHeaderValue.Parse("text/csv");
        commitForm.Add(commitFile, "file", "BangDienNuoc-10-2026.csv");
        commitForm.Add(new StringContent("2026-11-15"), "dueDate");

        var commitRes = await warden.PostAsync("/api/utilities/import/commit", commitForm);
        commitRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var commitBody = await commitRes.Content.ReadFromJsonAsync<ApiResponse<UtilityImportCommitResultDto>>();
        commitBody!.Data!.IssuedBillsCount.Should().Be(1);
        commitBody.Data.SkippedUnmatchedCount.Should().Be(1);
        commitBody.Data.TotalCollectibleAmount.Should().Be(1005440m);

        // 5. Student immediately sees the imported 1,005,440 đ invoice with SePay VietQR "Phong A1 101 chuyen tien dien nuoc"
        var studentBillsRes = await student.GetAsync("/api/utilities/my-room/bills");
        studentBillsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var studentBills = await studentBillsRes.Content.ReadFromJsonAsync<ApiResponse<List<RoomUtilityBillDto>>>();
        studentBills!.Data.Should().ContainSingle(b =>
            b.PeriodMonth == 10
            && b.PeriodYear == 2026
            && b.ElectricAmount == 781280m
            && b.WaterAmount == 224160m
            && b.TotalAmount == 1005440m
            && b.SePayCode == "Phong A1 101 chuyen tien dien nuoc"
            && b.QrPayload != null);
    }
}
