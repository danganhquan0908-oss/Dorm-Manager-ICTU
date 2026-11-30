using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DormFix.Application.DTOs.Billing;
using DormFix.Application.DTOs.Common;
using DormFix.Application.DTOs.Parking;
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

public sealed class MpsWebhookTests
{
    private static async Task<(int VehicleId, int ContractId)> SeedVehicleContractAndParkingStaffAsync(
        DormFixApiFactory factory,
        string licensePlate,
        DateOnly startDate,
        DateOnly endDate,
        string parkingPass,
        decimal monthlyFee = 80000m,
        string parkingCode = "PARK_MPS_01")
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();

        if (!await db.Users.AnyAsync(u => u.StudentCode == parkingCode))
        {
            db.Users.Add(new User
            {
                StudentCode = parkingCode,
                FullName = "Nhân viên nhà xe MPS",
                PasswordHash = new PasswordHasher().HashPassword(parkingPass),
                Role = UserRole.ParkingStaff,
                Status = UserStatus.Active,
                MustChangePassword = false,
                SecurityStamp = Guid.NewGuid().ToString("N")
            });
        }

        var vehicle = new Vehicle
        {
            StudentMssv = DormFixApiFactory.StudentCode,
            LicensePlate = licensePlate,
            VehicleType = "Honda Vision",
            RegistrationImageUrl = "/api/parking/evidence/seed",
            Status = (int)VehicleStatus.Approved
        };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var contract = new ParkingContract
        {
            VehicleId = vehicle.Id,
            StudentMssv = DormFixApiFactory.StudentCode,
            StartDate = startDate,
            EndDate = endDate,
            MonthlyFee = monthlyFee,
            SePayCode = $"MPS {licensePlate}",
            Status = ParkingContractStatuses.Active
        };
        db.ParkingContracts.Add(contract);
        await db.SaveChangesAsync();

        return (vehicle.Id, contract.Id);
    }

    [Fact]
    public async Task Valid_mps_webhook_extends_active_contract_once_broadcasts_realtime_and_deduplicates_retries()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        var initialEndDate = new DateOnly(2026, 12, 15);
        var parkingPass = DormFixApiFactory.CreateEphemeralPassword();
        var (_, contractId) = await SeedVehicleContractAndParkingStaffAsync(
            factory,
            "29M188888",
            new DateOnly(2026, 11, 15),
            initialEndDate,
            parkingPass,
            monthlyFee: 80000m);

        using var parkingStaff = await factory.CreateAuthenticatedClientAsync("PARK_MPS_01", parkingPass);
        using var student = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);

        // Approve MPS renewal policy (gate T058)
        var policyResp = await parkingStaff.PostAsJsonAsync("/api/parking/policy", new UpsertParkingRenewalPolicyRequest
        {
            MaxRenewalMonths = 6,
            MonthEndRule = MonthEndDateRule.ClampToEndOfTargetMonth,
            DefaultMonthlyFee = 80000m,
            IsApproved = true,
            ApprovalReference = "QĐ-MPS-TEST-2026"
        });
        policyResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // Student creates a 3-month renewal -> 3 * 80,000 = 240,000, MPS-only account
        var renewResp = await student.PostAsJsonAsync($"/api/parking/contracts/{contractId}/renewals", new CreateParkingRenewalRequest
        {
            Months = 3
        });
        renewResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var renewal = (await renewResp.Content.ReadFromJsonAsync<ApiResponse<ParkingRenewalRequestDto>>())!.Data!;
        renewal.ExpectedAmount.Should().Be(240000m);
        renewal.SePayCode.Should().Be("MPS 29M188888");
        renewal.QrPayload.Should().NotBeNull();
        renewal.QrPayload!.AccountNumber.Should().Be(DormFixApiFactory.MpsBankAccount);

        // Connect Student & ParkingStaff SignalR hubs
        var studentToken = student.DefaultRequestHeaders.Authorization!.Parameter!;
        var parkingToken = parkingStaff.DefaultRequestHeaders.Authorization!.Parameter!;
        var studentTcs = new TaskCompletionSource<ParkingRenewalSettledNotificationDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var parkingTcs = new TaskCompletionSource<ParkingRenewalSettledNotificationDto>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var studentHub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/dorm"), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(studentToken);
            })
            .Build();
        await using var parkingHub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/dorm"), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(parkingToken);
            })
            .Build();

        studentHub.On<ParkingRenewalSettledNotificationDto>("ParkingRenewalSettled", dto => studentTcs.TrySetResult(dto));
        parkingHub.On<ParkingRenewalSettledNotificationDto>("ParkingRenewalSettled", dto => parkingTcs.TrySetResult(dto));
        await studentHub.StartAsync();
        await parkingHub.StartAsync();

        // Send SePay webhook to MPS account
        using var webhookClient = factory.CreateClient();
        webhookClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Apikey", DormFixApiFactory.SePayWebhookApiKey);
        var payload = new SePayWebhookPayload
        {
            Id = 555001,
            Gateway = "MBBank",
            TransactionDate = "2026-11-27 10:00:00",
            AccountNumber = DormFixApiFactory.MpsBankAccount,
            TransferType = "in",
            TransferAmount = 240000m,
            ReferenceCode = "MB.MPS.555001",
            Content = "FT26331 MPS 29M188888"
        };

        var firstResp = await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", payload);
        firstResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstResult = (await firstResp.Content.ReadFromJsonAsync<SePayWebhookResultDto>())!;
        firstResult.Success.Should().BeTrue();
        firstResult.IsDuplicate.Should().BeFalse();
        firstResult.IsException.Should().BeFalse();
        firstResult.TransactionType.Should().Be("MPS_PARKING");
        firstResult.SettledRenewalId.Should().Be(renewal.Id);
        firstResult.ExtendedContractId.Should().Be(contractId);

        // Verify post-commit SignalR broadcasts to both Student and ParkingStaff
        var studentMsg = await studentTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var parkingMsg = await parkingTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        studentMsg.Contract.EndDate.Should().Be(new DateOnly(2027, 3, 15)); // 2026-12-15 + 3 months
        parkingMsg.Renewal.Status.Should().Be(ParkingRenewalStatus.Paid);

        // Duplicate retry with same referenceCode -> HTTP 200 idempotent, EndDate MUST NOT extend twice!
        var dupResp = await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", payload);
        dupResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await dupResp.Content.ReadFromJsonAsync<SePayWebhookResultDto>())!.IsDuplicate.Should().BeTrue();

        // Duplicate retry with same SePay transaction Id -> HTTP 200 idempotent!
        var dupTxIdResp = await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", new SePayWebhookPayload
        {
            Id = 555001,
            Gateway = "MBBank",
            TransactionDate = "2026-11-27 10:00:05",
            AccountNumber = DormFixApiFactory.MpsBankAccount,
            TransferType = "in",
            TransferAmount = 240000m,
            ReferenceCode = "MB.MPS.555001.RETRY",
            Content = "MPS 29M188888"
        });
        dupTxIdResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await dupTxIdResp.Content.ReadFromJsonAsync<SePayWebhookResultDto>())!.IsDuplicate.Should().BeTrue();

        using var verifyScope = factory.Services.CreateScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        var persistedContract = await db.ParkingContracts.FirstAsync(c => c.Id == contractId);
        persistedContract.EndDate.Should().Be(new DateOnly(2027, 3, 15));
        (await db.PaymentTransactions.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Expired_contract_renewal_extends_from_webhook_payment_date_and_wrong_account_or_amount_routes_to_mps_exceptions()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        var expiredEndDate = new DateOnly(2026, 10, 1);
        var parkingPass = DormFixApiFactory.CreateEphemeralPassword();
        var (_, contractId) = await SeedVehicleContractAndParkingStaffAsync(
            factory,
            "29M199999",
            new DateOnly(2026, 9, 1),
            expiredEndDate,
            parkingPass,
            monthlyFee: 80000m);

        using var parkingStaff = await factory.CreateAuthenticatedClientAsync("PARK_MPS_01", parkingPass);
        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);
        using var student = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);

        await parkingStaff.PostAsJsonAsync("/api/parking/policy", new UpsertParkingRenewalPolicyRequest
        {
            MaxRenewalMonths = 6,
            MonthEndRule = MonthEndDateRule.ClampToEndOfTargetMonth,
            DefaultMonthlyFee = 80000m,
            IsApproved = true,
            ApprovalReference = "QĐ-MPS-TEST-02"
        });

        // Student creates a 2-month renewal -> 160,000
        var renewResp = await student.PostAsJsonAsync($"/api/parking/contracts/{contractId}/renewals", new CreateParkingRenewalRequest
        {
            Months = 2
        });
        renewResp.StatusCode.Should().Be(HttpStatusCode.Created);

        using var webhookClient = factory.CreateClient();
        webhookClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Apikey", DormFixApiFactory.SePayWebhookApiKey);

        // 1. Sent to KTX utility account instead of MPS parking account -> MUST route to ParkingStaff exception!
        var wrongAccResp = await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", new SePayWebhookPayload
        {
            Id = 666001,
            Gateway = "Vietcombank",
            TransactionDate = "2026-11-27 11:00:00",
            AccountNumber = DormFixApiFactory.KtxBankAccount,
            TransferType = "in",
            TransferAmount = 160000m,
            ReferenceCode = "VCB.MPS.WRONGACC",
            Content = "MPS 29M199999"
        });
        wrongAccResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await wrongAccResp.Content.ReadFromJsonAsync<SePayWebhookResultDto>())!.IsException.Should().BeTrue();

        // 2. Underpayment to MPS account -> ParkingStaff exception!
        var underResp = await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", new SePayWebhookPayload
        {
            Id = 666002,
            Gateway = "MBBank",
            TransactionDate = "2026-11-27 11:05:00",
            AccountNumber = DormFixApiFactory.MpsBankAccount,
            TransferType = "in",
            TransferAmount = 100000m,
            ReferenceCode = "MB.MPS.UNDER",
            Content = "MPS 29M199999"
        });
        underResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await underResp.Content.ReadFromJsonAsync<SePayWebhookResultDto>())!.IsException.Should().BeTrue();

        // ParkingStaff sees MPS exceptions; Warden does NOT see MPS exceptions
        var mpsExceptions = (await (await parkingStaff.GetAsync("/api/parking/exceptions"))
            .Content.ReadFromJsonAsync<ApiResponse<List<PaymentExceptionDto>>>())!.Data!;
        mpsExceptions.Should().Contain(e => e.ReferenceCode == "VCB.MPS.WRONGACC");
        mpsExceptions.Should().Contain(e => e.ReferenceCode == "MB.MPS.UNDER");

        var wardenExceptions = (await (await warden.GetAsync("/api/utilities/exceptions"))
            .Content.ReadFromJsonAsync<ApiResponse<List<PaymentExceptionDto>>>())!.Data!;
        wardenExceptions.Should().NotContain(e => e.ReferenceCode == "VCB.MPS.WRONGACC");
        wardenExceptions.Should().NotContain(e => e.ReferenceCode == "MB.MPS.UNDER");

        // 3. Valid exact payment on 2026-11-27 (Vietnam date) for expired contract -> extends from 2026-11-27 + 2 months = 2027-01-27!
        var validResp = await webhookClient.PostAsJsonAsync("/api/webhooks/sepay", new SePayWebhookPayload
        {
            Id = 666003,
            Gateway = "MBBank",
            TransactionDate = "2026-11-27 11:10:00",
            AccountNumber = DormFixApiFactory.MpsBankAccount,
            TransferType = "in",
            TransferAmount = 160000m,
            ReferenceCode = "MB.MPS.VALID",
            Content = "MPS 29M1-999.99"
        });
        validResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var validResult = (await validResp.Content.ReadFromJsonAsync<SePayWebhookResultDto>())!;
        validResult.IsException.Should().BeFalse();
        validResult.TransactionType.Should().Be("MPS_PARKING");

        using var verifyScope = factory.Services.CreateScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        var contract = await db.ParkingContracts.FirstAsync(c => c.Id == contractId);
        contract.Status.Should().Be(ParkingContractStatuses.Active);
        contract.EndDate.Should().Be(new DateOnly(2027, 1, 27));
    }
}
