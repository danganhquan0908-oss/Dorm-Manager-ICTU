using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DormFix.Application.DTOs.Billing;
using DormFix.Application.DTOs.Common;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Services;
using DormFix.IntegrationTests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DormFix.IntegrationTests.Webhooks;

public sealed class SePayWebhookTests
{
    private static async Task<RoomUtilityBillDto> SetupApprovedTariffAndIssueBillAsync(HttpClient wardenClient, int roomId, int electricUsed = 50, int waterUsed = 4)
    {
        var tariffResp = await wardenClient.PostAsJsonAsync("/api/utilities/tariffs", new UpsertUtilityTariffRequest
        {
            PricingModel = TariffPricingModel.FlatRate,
            TaxPolicy = TariffTaxPolicy.VatIncluded,
            ElectricRate = 3000m,
            WaterRate = 12500m,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            IsApproved = true,
            ApprovalReference = "QĐ-KTX-TEST-2026"
        });
        tariffResp.StatusCode.Should().Be(HttpStatusCode.Created);

        var meterResp = await wardenClient.PostAsJsonAsync("/api/utilities/meter-readings", new RecordMeterReadingRequest
        {
            RoomId = roomId,
            PeriodMonth = 11,
            PeriodYear = 2026,
            ElectricOldIndex = 100,
            ElectricNewIndex = 100 + electricUsed,
            WaterOldIndex = 10,
            WaterNewIndex = 10 + waterUsed,
            IssueInvoiceImmediately = true,
            DueDate = new DateOnly(2026, 12, 15)
        });
        meterResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var payload = await meterResp.Content.ReadFromJsonAsync<ApiResponse<MeterRecordingOutcomeDto>>();
        payload!.Data!.Bill.Should().NotBeNull();
        return payload.Data.Bill!;
    }

    [Fact]
    public async Task Webhook_without_valid_sepay_api_key_returns_401_unauthorized()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        var missingAuth = await client.PostAsJsonAsync("/api/webhooks/sepay", new SePayWebhookPayload
        {
            Id = 90001,
            Gateway = "Vietcombank",
            TransactionDate = "2026-11-26 15:00:00",
            AccountNumber = DormFixApiFactory.KtxBankAccount,
            TransferType = "in",
            TransferAmount = 200000m,
            ReferenceCode = "VCB.AUTH.001",
            Content = "KTX A1 101"
        });
        missingAuth.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var wrongKeyRequest = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/sepay")
        {
            Content = JsonContent.Create(new SePayWebhookPayload
            {
                Id = 90002,
                Gateway = "Vietcombank",
                TransactionDate = "2026-11-26 15:01:00",
                AccountNumber = DormFixApiFactory.KtxBankAccount,
                TransferType = "in",
                TransferAmount = 200000m,
                ReferenceCode = "VCB.AUTH.002",
                Content = "KTX A1 101"
            })
        };
        wrongKeyRequest.Headers.Authorization = new AuthenticationHeaderValue("Apikey", "wrong-secret-key");
        var wrongAuth = await client.SendAsync(wrongKeyRequest);
        wrongAuth.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Valid_ktx_webhook_settles_bill_once_broadcasts_realtime_hides_qr_and_deduplicates_retries()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);
        using var student = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);

        var bill = await SetupApprovedTariffAndIssueBillAsync(warden, factory.StudentRoomId, electricUsed: 50, waterUsed: 4);
        bill.TotalAmount.Should().Be(200000m); // 50*3000 + 4*12500 = 200,000
        bill.SePayCode.Should().Be("Phong A1 101 chuyen tien dien nuoc");
        bill.QrPayload.Should().NotBeNull();

        // Connect both Warden and Student SignalR hubs to verify post-commit realtime broadcast
        var wardenToken = warden.DefaultRequestHeaders.Authorization!.Parameter!;
        var studentToken = student.DefaultRequestHeaders.Authorization!.Parameter!;
        var wardenSettledTcs = new TaskCompletionSource<RoomUtilityBillDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var studentSettledTcs = new TaskCompletionSource<RoomUtilityBillDto>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var wardenHub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/dorm"), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(wardenToken);
            })
            .Build();
        await using var studentHub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/dorm"), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(studentToken);
            })
            .Build();

        wardenHub.On<RoomUtilityBillDto>("UtilityBillSettled", dto => wardenSettledTcs.TrySetResult(dto));
        studentHub.On<RoomUtilityBillDto>("UtilityBillSettled", dto => studentSettledTcs.TrySetResult(dto));
        await wardenHub.StartAsync();
        await studentHub.StartAsync();

        using var webhookClient = factory.CreateClient();
        webhookClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Apikey", DormFixApiFactory.SePayWebhookApiKey);

        var webhookPayload = new SePayWebhookPayload
        {
            Id = 777001,
            Gateway = "Vietcombank",
            TransactionDate = "2026-11-26 16:00:00",
            AccountNumber = DormFixApiFactory.KtxBankAccount,
            TransferType = "in",
            TransferAmount = 200000m,
            ReferenceCode = "MBVCB.777001",
            Content = $"FT26330 Phong A1 101 chuyen tien dien nuoc {DormFixApiFactory.StudentCode}"
        };

        var firstResp = await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", webhookPayload);
        firstResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstResult = await firstResp.Content.ReadFromJsonAsync<SePayWebhookResultDto>();
        firstResult!.Success.Should().BeTrue();
        firstResult.IsDuplicate.Should().BeFalse();
        firstResult.IsException.Should().BeFalse();
        firstResult.TransactionType.Should().Be("KTX_UTILITY");

        var wardenBroadcast = await wardenSettledTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var studentBroadcast = await studentSettledTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        wardenBroadcast.Status.Should().Be(UtilityBillStatus.Paid);
        studentBroadcast.Status.Should().Be(UtilityBillStatus.Paid);
        studentBroadcast.QrPayload.Should().BeNull();
        studentBroadcast.Receipt.Should().NotBeNull();
        studentBroadcast.Receipt!.ReferenceCode.Should().Be("MBVCB.777001");
        studentBroadcast.Receipt.PaidByStudentMssv.Should().Be(DormFixApiFactory.StudentCode);

        // Retry with identical referenceCode -> HTTP 200 idempotent, no duplicate transaction
        var duplicateRefResp = await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", webhookPayload);
        duplicateRefResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var duplicateRefResult = await duplicateRefResp.Content.ReadFromJsonAsync<SePayWebhookResultDto>();
        duplicateRefResult!.IsDuplicate.Should().BeTrue();

        // Retry with different referenceCode but same SePay transaction Id -> also idempotent!
        var duplicateTxIdPayload = new SePayWebhookPayload
        {
            Id = 777001,
            Gateway = "Vietcombank",
            TransactionDate = "2026-11-26 16:00:05",
            AccountNumber = DormFixApiFactory.KtxBankAccount,
            TransferType = "in",
            TransferAmount = 200000m,
            ReferenceCode = "MBVCB.777001.RETRY",
            Content = "KTX A1 101"
        };
        var duplicateTxResp = await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", duplicateTxIdPayload);
        duplicateTxResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await duplicateTxResp.Content.ReadFromJsonAsync<SePayWebhookResultDto>())!.IsDuplicate.Should().BeTrue();

        // Student GET /api/utilities/my-room/bills hides QR and displays receipt
        var studentBillsResp = await student.GetAsync("/api/utilities/my-room/bills");
        studentBillsResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var studentBills = (await studentBillsResp.Content.ReadFromJsonAsync<ApiResponse<List<RoomUtilityBillDto>>>())!.Data!;
        studentBills.Should().ContainSingle();
        studentBills[0].Status.Should().Be(UtilityBillStatus.Paid);
        studentBills[0].QrPayload.Should().BeNull();
        studentBills[0].Receipt!.Amount.Should().Be(200000m);

        using var verifyScope = factory.Services.CreateScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        (await db.PaymentTransactions.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Mismatched_amount_invalid_memo_and_wrong_recipient_account_route_to_role_scoped_exceptions()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        var parkingPass = DormFixApiFactory.CreateEphemeralPassword();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            db.Users.Add(new User
            {
                StudentCode = "PARK01",
                FullName = "Nhân viên nhà xe",
                PasswordHash = new PasswordHasher().HashPassword(parkingPass),
                Role = UserRole.ParkingStaff,
                Status = UserStatus.Active,
                MustChangePassword = false,
                SecurityStamp = Guid.NewGuid().ToString("N")
            });
            await db.SaveChangesAsync();
        }

        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);
        using var parkingStaff = await factory.CreateAuthenticatedClientAsync("PARK01", parkingPass);
        var bill = await SetupApprovedTariffAndIssueBillAsync(warden, factory.StudentRoomId, electricUsed: 40, waterUsed: 2);
        // Expected total = 40*3000 + 2*12500 = 145,000

        using var webhookClient = factory.CreateClient();
        webhookClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Apikey", DormFixApiFactory.SePayWebhookApiKey);

        // 1. Underpayment on KTX account -> Warden exception, bill stays Unpaid
        var underpaid = await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", new SePayWebhookPayload
        {
            Id = 888001,
            Gateway = "Vietcombank",
            TransactionDate = "2026-11-26 16:10:00",
            AccountNumber = DormFixApiFactory.KtxBankAccount,
            TransferType = "in",
            TransferAmount = 100000m,
            ReferenceCode = "VCB.EX.UNDER",
            Content = "KTX A1 101"
        });
        underpaid.StatusCode.Should().Be(HttpStatusCode.OK);
        (await underpaid.Content.ReadFromJsonAsync<SePayWebhookResultDto>())!.IsException.Should().BeTrue();

        // 2. Invalid KTX memo missing building ("KTX Phong 101") -> Warden exception
        await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", new SePayWebhookPayload
        {
            Id = 888002,
            Gateway = "Vietcombank",
            TransactionDate = "2026-11-26 16:11:00",
            AccountNumber = DormFixApiFactory.KtxBankAccount,
            TransferType = "in",
            TransferAmount = 145000m,
            ReferenceCode = "VCB.EX.BADMEMO",
            Content = "KTX Phong 101"
        });

        // 3. Correct KTX memo & amount but sent to MPS Parking account -> account-separation exception!
        await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", new SePayWebhookPayload
        {
            Id = 888003,
            Gateway = "MBBank",
            TransactionDate = "2026-11-26 16:12:00",
            AccountNumber = DormFixApiFactory.MpsBankAccount,
            TransferType = "in",
            TransferAmount = 145000m,
            ReferenceCode = "MB.EX.WRONGACC",
            Content = "KTX A1 101"
        });

        // Bill must STILL be Unpaid!
        var checkBillResp = await warden.GetAsync($"/api/utilities/rooms/{factory.StudentRoomId}/bill");
        var checkBill = (await checkBillResp.Content.ReadFromJsonAsync<ApiResponse<RoomUtilityBillDto>>())!.Data!;
        checkBill.Status.Should().Be(UtilityBillStatus.Unpaid);

        // Role isolation: ParkingStaff cannot access Warden meter/bill endpoints (403) and only sees MPS exceptions
        (await parkingStaff.GetAsync("/api/utilities/bills")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var wardenExceptions = (await (await warden.GetAsync("/api/utilities/exceptions"))
            .Content.ReadFromJsonAsync<ApiResponse<List<PaymentExceptionDto>>>())!.Data!;
        wardenExceptions.Should().Contain(e => e.ReferenceCode == "VCB.EX.UNDER");
        wardenExceptions.Should().Contain(e => e.ReferenceCode == "VCB.EX.BADMEMO");

        var parkingExceptions = (await (await parkingStaff.GetAsync("/api/utilities/exceptions"))
            .Content.ReadFromJsonAsync<ApiResponse<List<PaymentExceptionDto>>>())!.Data!;
        parkingExceptions.Should().OnlyContain(e => e.AssignedRole == PaymentExceptionRole.ParkingStaff);
    }

    [Fact]
    public async Task Valid_ktx_webhook_matched_by_virtual_sub_account_settles_bill()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);

        var bill = await SetupApprovedTariffAndIssueBillAsync(warden, factory.StudentRoomId, electricUsed: 20, waterUsed: 2);
        // Expected total = 20*3000 + 2*12500 = 85,000
        bill.TotalAmount.Should().Be(85000m);

        using var webhookClient = factory.CreateClient();
        webhookClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Apikey", DormFixApiFactory.SePayWebhookApiKey);

        // Simulate Vietcombank VA webhook where accountNumber is main bank account and subAccount is the configured KTX VA
        // Also verifies accented Vietnamese transfer memo normalization ("Phòng ... chuyển tiền điện nước")
        var resp = await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", new SePayWebhookPayload
        {
            Id = 778001,
            Gateway = "Vietcombank",
            TransactionDate = "2026-11-27 04:05:00",
            AccountNumber = "0011009999999",
            SubAccount = DormFixApiFactory.KtxBankAccount,
            TransferType = "in",
            TransferAmount = 85000m,
            ReferenceCode = "MBVCB.VA.778001",
            Content = "QRGD Phòng A1 101 chuyển tiền điện nước"
        });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await resp.Content.ReadFromJsonAsync<SePayWebhookResultDto>();
        result!.Success.Should().BeTrue();
        result.IsException.Should().BeFalse();
        result.TransactionType.Should().Be("KTX_UTILITY");
        result.SettledBillId.Should().Be(bill.Id);

        var checkBillResp = await warden.GetAsync($"/api/utilities/rooms/{factory.StudentRoomId}/bill");
        var checkBill = (await checkBillResp.Content.ReadFromJsonAsync<ApiResponse<RoomUtilityBillDto>>())!.Data!;
        checkBill.Status.Should().Be(UtilityBillStatus.Paid);
    }

    [Fact]
    public async Task Unique_room_p6_generates_room_only_memo_and_settles_via_new_form()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();

        int p6RoomId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            var a1 = await db.Buildings.FirstAsync(b => b.Code == "A1");
            var p6 = new Room
            {
                BuildingId = a1.Id,
                RoomNumber = "P6",
                Floor = 1,
                Capacity = 4,
                CurrentOccupancy = 0
            };
            db.Rooms.Add(p6);
            await db.SaveChangesAsync();
            p6RoomId = p6.Id;
        }

        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);
        var bill = await SetupApprovedTariffAndIssueBillAsync(warden, p6RoomId, electricUsed: 10, waterUsed: 1);
        bill.TotalAmount.Should().Be(42500m);
        bill.SePayCode.Should().Be("Phong P6 chuyen tien dien nuoc");
        bill.QrPayload!.TransferMemo.Should().Be("Phong P6 chuyen tien dien nuoc");

        using var webhookClient = factory.CreateClient();
        webhookClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Apikey", DormFixApiFactory.SePayWebhookApiKey);

        var resp = await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", new SePayWebhookPayload
        {
            Id = 779001,
            Gateway = "Vietcombank",
            TransactionDate = "2026-11-27 04:25:00",
            AccountNumber = "0011009999999",
            SubAccount = DormFixApiFactory.KtxBankAccount,
            TransferType = "in",
            TransferAmount = 42500m,
            ReferenceCode = "MBVCB.P6.779001",
            Content = "MBVCB.779001 Phong P6 chuyen tien dien nuoc"
        });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await resp.Content.ReadFromJsonAsync<SePayWebhookResultDto>();
        result!.Success.Should().BeTrue();
        result.IsException.Should().BeFalse();
        result.SettledBillId.Should().Be(bill.Id);
    }
}
