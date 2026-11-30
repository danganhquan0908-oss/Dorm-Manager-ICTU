using DormFix.Application.DTOs.Parking;
using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.UnitTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace DormFix.UnitTests.Application.Parking;

public sealed class ParkingServiceTests
{
    private static Mock<ISePayService> CreateSePayMock(bool mpsConfigured = true)
    {
        var mock = new Mock<ISePayService>(MockBehavior.Strict);
        mock.SetupGet(s => s.IsMpsConfigured).Returns(mpsConfigured);
        mock.Setup(s => s.FormatCanonicalMpsMemo(It.IsAny<string>()))
            .Returns((string plate) => $"MPS {ParkingService.NormalizeLicensePlate(plate)}");
        mock.Setup(s => s.GenerateMpsParkingQr(It.IsAny<string>(), It.IsAny<decimal>()))
            .Returns((string plate, decimal amt) =>
            {
                var normalized = ParkingService.NormalizeLicensePlate(plate);
                var memo = $"MPS {normalized}";
                return new SePayQrPayload(
                    "MB",
                    "MBBank",
                    "202000555666",
                    "NHA XE MPS",
                    amt,
                    memo,
                    $"https://qr.sepay.vn/img?acc=202000555666&bank=MB&amount={amt:0}&des={Uri.EscapeDataString(memo)}");
            });
        return mock;
    }

    private static async Task<int> AddParkingStaffAsync(UnitTestDatabase db, string code = "PARK-UNIT")
    {
        var staff = new User
        {
            StudentCode = code,
            FullName = "Nhân viên nhà xe kiểm thử",
            PasswordHash = "test-hash",
            Role = UserRole.ParkingStaff,
            Status = UserStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        db.Context.Users.Add(staff);
        await db.Context.SaveChangesAsync();
        return staff.Id;
    }

    [Theory]
    [InlineData("29M1-111.11", "29M111111")]
    [InlineData("  29m1 - 888.88  ", "29M188888")]
    [InlineData("30G1 999.99", "30G199999")]
    public void NormalizeLicensePlate_strips_spaces_dots_dashes_and_uppercases(string raw, string expected)
    {
        ParkingService.NormalizeLicensePlate(raw).Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("29-A")]
    public void NormalizeLicensePlate_rejects_empty_or_too_short_plates(string invalid)
    {
        var act = () => ParkingService.NormalizeLicensePlate(invalid);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task Plate_change_request_approves_updates_vehicle_and_contract_memo_while_rejection_preserves_old_plate()
    {
        await using var db = await UnitTestDatabase.CreateAsync();
        var staffId = await AddParkingStaffAsync(db);
        var student = await db.AddStudentAsync("20260101");
        var vehicle = new Vehicle
        {
            StudentMssv = student.StudentCode,
            LicensePlate = "29M111111",
            VehicleType = "Honda Wave",
            RegistrationImageUrl = "/api/parking/evidence/seed",
            Status = (int)VehicleStatus.Approved
        };
        db.Context.Vehicles.Add(vehicle);
        await db.Context.SaveChangesAsync();

        var contract = new ParkingContract
        {
            VehicleId = vehicle.Id,
            StudentMssv = student.StudentCode,
            StartDate = new DateOnly(2026, 11, 1),
            EndDate = new DateOnly(2026, 12, 1),
            MonthlyFee = 80000m,
            SePayCode = "MPS 29M111111",
            Status = ParkingContractStatuses.Active
        };
        db.Context.ParkingContracts.Add(contract);
        await db.Context.SaveChangesAsync();

        var service = new ParkingService(db.Context, CreateSePayMock().Object);

        // 1. Submit plate change request -> stays Pending; vehicle plate does NOT change yet
        var pendingReq = await service.SubmitPlateChangeAsync(
            student.StudentCode,
            vehicle.Id,
            "29M1-888.88",
            "Honda Vision",
            "/api/parking/evidence/cavet-1.jpg");

        pendingReq.Status.Should().Be(VehicleChangeRequestStatus.Pending);
        pendingReq.PreviousLicensePlate.Should().Be("29M111111");
        pendingReq.ProposedLicensePlate.Should().Be("29M188888");
        (await db.Context.Vehicles.FirstAsync(v => v.Id == vehicle.Id)).LicensePlate.Should().Be("29M111111");

        // Rejecting without review note must fail
        var rejectWithoutNote = () => service.ReviewChangeRequestAsync(
            pendingReq.Id,
            new ReviewVehicleChangeRequest { Approve = false, ReviewNote = "" },
            staffId);
        await rejectWithoutNote.Should().ThrowAsync<ArgumentException>();

        // 2. Reject first request -> preserves old plate and restores Approved status
        var rejected = await service.ReviewChangeRequestAsync(
            pendingReq.Id,
            new ReviewVehicleChangeRequest { Approve = false, ReviewNote = "Ảnh cà-vẹt bị mờ góc biển số" },
            staffId);
        rejected.Status.Should().Be(VehicleChangeRequestStatus.Rejected);
        rejected.ReviewedBy.Should().Be(staffId);
        var vehicleAfterReject = await db.Context.Vehicles.AsNoTracking().FirstAsync(v => v.Id == vehicle.Id);
        vehicleAfterReject.LicensePlate.Should().Be("29M111111");
        vehicleAfterReject.Status.Should().Be((int)VehicleStatus.Approved);

        // 3. Re-submit with clear photo and Approve -> updates plate, type, image, and contract SePayCode
        var secondReq = await service.SubmitPlateChangeAsync(
            student.StudentCode,
            vehicle.Id,
            "29M1-888.88",
            "Honda Vision",
            "/api/parking/evidence/cavet-2.jpg");

        var approved = await service.ReviewChangeRequestAsync(
            secondReq.Id,
            new ReviewVehicleChangeRequest { Approve = true, ReviewNote = "Đã đối chiếu bản gốc" },
            staffId);
        approved.Status.Should().Be(VehicleChangeRequestStatus.Approved);
        approved.ReviewedAt.Should().NotBeNull();

        var updatedVehicle = await db.Context.Vehicles.AsNoTracking().FirstAsync(v => v.Id == vehicle.Id);
        updatedVehicle.LicensePlate.Should().Be("29M188888");
        updatedVehicle.VehicleType.Should().Be("Honda Vision");
        updatedVehicle.Status.Should().Be((int)VehicleStatus.Approved);

        var updatedContract = await db.Context.ParkingContracts.AsNoTracking().FirstAsync(c => c.Id == contract.Id);
        updatedContract.SePayCode.Should().Be("MPS 29M188888");
    }

    [Fact]
    public async Task Renewal_is_blocked_without_approved_policy_enforces_max_months_and_applies_month_end_rules()
    {
        await using var db = await UnitTestDatabase.CreateAsync();
        var student = await db.AddStudentAsync("20260102");
        var vehicle = new Vehicle
        {
            StudentMssv = student.StudentCode,
            LicensePlate = "29M177777",
            VehicleType = "Wave Alpha",
            Status = (int)VehicleStatus.Approved
        };
        db.Context.Vehicles.Add(vehicle);
        await db.Context.SaveChangesAsync();

        var contract = new ParkingContract
        {
            VehicleId = vehicle.Id,
            StudentMssv = student.StudentCode,
            StartDate = new DateOnly(2026, 1, 1),
            EndDate = new DateOnly(2026, 1, 31),
            MonthlyFee = 80000m,
            SePayCode = "MPS 29M177777",
            Status = ParkingContractStatuses.Active
        };
        db.Context.ParkingContracts.Add(contract);
        await db.Context.SaveChangesAsync();

        var service = new ParkingService(db.Context, CreateSePayMock().Object);

        // No approved policy yet -> MUST block renewal & QR creation (FR-015, T058)
        var blocked = () => service.CreateRenewalRequestAsync(
            student.StudentCode,
            contract.Id,
            new CreateParkingRenewalRequest { Months = 2 },
            new DateOnly(2026, 1, 20));
        await blocked.Should().ThrowAsync<InvalidOperationException>().WithMessage("*chính sách*phê duyệt*");

        // Approve policy with MaxRenewalMonths = 6 (NOT hardcoded 12!) and ClampToEndOfTargetMonth
        await service.UpsertRenewalPolicyAsync(new UpsertParkingRenewalPolicyRequest
        {
            MaxRenewalMonths = 6,
            MonthEndRule = MonthEndDateRule.ClampToEndOfTargetMonth,
            DefaultMonthlyFee = 80000m,
            IsApproved = true,
            ApprovalReference = "QĐ-MPS-2026/01"
        }, db.WardenId, "Warden");

        // Exceeding MaxRenewalMonths = 6 must fail
        var overMax = () => service.CreateRenewalRequestAsync(
            student.StudentCode,
            contract.Id,
            new CreateParkingRenewalRequest { Months = 7 },
            new DateOnly(2026, 1, 20));
        await overMax.Should().ThrowAsync<ArgumentOutOfRangeException>();

        // Valid 3-month renewal persists expectedAmount = 240,000 BEFORE QR creation and uses MPS account
        var renewal = await service.CreateRenewalRequestAsync(
            student.StudentCode,
            contract.Id,
            new CreateParkingRenewalRequest { Months = 3 },
            new DateOnly(2026, 1, 20));

        renewal.Months.Should().Be(3);
        renewal.ExpectedAmount.Should().Be(240000m);
        renewal.SePayCode.Should().Be("MPS 29M177777");
        renewal.Status.Should().Be(ParkingRenewalStatus.PendingPayment);
        renewal.QrPayload.Should().NotBeNull();
        renewal.QrPayload!.AccountNumber.Should().Be("202000555666");
        renewal.QrPayload.Amount.Should().Be(240000m);
        renewal.QrPayload.TransferMemo.Should().Be("MPS 29M177777");

        (await db.Context.ParkingRenewalRequests.CountAsync()).Should().Be(1);

        // Month-end date arithmetic for both approved policies (Jan 31 + 1 month)
        ParkingService.CalculateExtendedEndDate(new DateOnly(2026, 1, 31), 1, MonthEndDateRule.ClampToEndOfTargetMonth)
            .Should().Be(new DateOnly(2026, 2, 28));
        ParkingService.CalculateExtendedEndDate(new DateOnly(2024, 1, 31), 1, MonthEndDateRule.ClampToEndOfTargetMonth)
            .Should().Be(new DateOnly(2024, 2, 29)); // leap year
        ParkingService.CalculateExtendedEndDate(new DateOnly(2026, 1, 31), 1, MonthEndDateRule.RolloverToFirstOfNextMonth)
            .Should().Be(new DateOnly(2026, 3, 1));
    }

    [Fact]
    public async Task Checkout_pending_refund_blocks_renewal_and_requires_card_return_before_cash_refund_audit()
    {
        await using var db = await UnitTestDatabase.CreateAsync();
        var staffId = await AddParkingStaffAsync(db);
        var student = await db.AddStudentAsync("20260103");
        var otherStudent = await db.AddStudentAsync("20260104");

        var vehicle = new Vehicle
        {
            StudentMssv = student.StudentCode,
            LicensePlate = "29M166666",
            VehicleType = "Exciter",
            Status = (int)VehicleStatus.Approved
        };
        db.Context.Vehicles.Add(vehicle);
        await db.Context.SaveChangesAsync();

        var contract = new ParkingContract
        {
            VehicleId = vehicle.Id,
            StudentMssv = student.StudentCode,
            StartDate = new DateOnly(2026, 11, 1),
            EndDate = new DateOnly(2026, 12, 1),
            MonthlyFee = 80000m,
            SePayCode = "MPS 29M166666",
            Status = ParkingContractStatuses.CheckoutPendingRefund
        };
        db.Context.ParkingContracts.Add(contract);
        await db.Context.SaveChangesAsync();

        var service = new ParkingService(db.Context, CreateSePayMock().Object);
        await service.UpsertRenewalPolicyAsync(new UpsertParkingRenewalPolicyRequest
        {
            MaxRenewalMonths = 6,
            MonthEndRule = MonthEndDateRule.ClampToEndOfTargetMonth,
            DefaultMonthlyFee = 80000m,
            IsApproved = true,
            ApprovalReference = "QĐ-MPS-02"
        }, db.WardenId, "Warden");

        // Other student cannot touch contract
        var wrongOwner = () => service.CreateRenewalRequestAsync(
            otherStudent.StudentCode,
            contract.Id,
            new CreateParkingRenewalRequest { Months = 1 },
            new DateOnly(2026, 11, 20));
        await wrongOwner.Should().ThrowAsync<UnauthorizedAccessException>();

        // Owner cannot renew CheckoutPendingRefund contract
        var renewCheckout = () => service.CreateRenewalRequestAsync(
            student.StudentCode,
            contract.Id,
            new CreateParkingRenewalRequest { Months = 1 },
            new DateOnly(2026, 11, 20));
        await renewCheckout.Should().ThrowAsync<InvalidOperationException>();

        // Cash refund before card/chip return must fail
        var refundTooEarly = () => service.RecordCashRefundAsync(contract.Id, 50000m, "Hoàn cọc", staffId);
        await refundTooEarly.Should().ThrowAsync<InvalidOperationException>();

        // Record card return then cash refund -> creates ParkingRefund audit & sets Refunded
        await service.RecordCardChipReturnAsync(contract.Id, true, "Thẻ nhựa còn nguyên vẹn", staffId);
        var refund = await service.RecordCashRefundAsync(contract.Id, 50000m, "Đã chi tiền mặt tại quầy nhà xe", staffId);

        refund.Amount.Should().Be(50000m);
        refund.RefundedBy.Should().Be(staffId);
        (await db.Context.ParkingRefunds.CountAsync()).Should().Be(1);
        var persistedContract = await db.Context.ParkingContracts.AsNoTracking().FirstAsync(c => c.Id == contract.Id);
        persistedContract.Status.Should().Be(ParkingContractStatuses.Refunded);
        persistedContract.RefundAmount.Should().Be(50000m);
    }

    [Fact]
    public async Task Expiry_reminder_sends_once_at_exact_three_days_before_end_date_and_retries_transient_failures()
    {
        await using var db = await UnitTestDatabase.CreateAsync();
        var s1 = await db.AddStudentAsync("20260201");
        var s2 = await db.AddStudentAsync("20260202");
        var s3 = await db.AddStudentAsync("20260203");

        var v1 = new Vehicle { StudentMssv = s1.StudentCode, LicensePlate = "29M100001", VehicleType = "Wave", Status = (int)VehicleStatus.Approved };
        var v2 = new Vehicle { StudentMssv = s2.StudentCode, LicensePlate = "29M100002", VehicleType = "Vision", Status = (int)VehicleStatus.Approved };
        var v3 = new Vehicle { StudentMssv = s3.StudentCode, LicensePlate = "29M100003", VehicleType = "Lead", Status = (int)VehicleStatus.Approved };
        db.Context.Vehicles.AddRange(v1, v2, v3);
        await db.Context.SaveChangesAsync();

        var today = new DateOnly(2026, 11, 27);
        var dueIn3Days = today.AddDays(3); // 2026-11-30
        var c1 = new ParkingContract { VehicleId = v1.Id, StudentMssv = s1.StudentCode, StartDate = new DateOnly(2026, 10, 30), EndDate = dueIn3Days, MonthlyFee = 80000m, SePayCode = "MPS 29M100001", Status = ParkingContractStatuses.Active };
        var c2 = new ParkingContract { VehicleId = v2.Id, StudentMssv = s2.StudentCode, StartDate = new DateOnly(2026, 10, 30), EndDate = dueIn3Days, MonthlyFee = 80000m, SePayCode = "MPS 29M100002", Status = ParkingContractStatuses.Active };
        var c3 = new ParkingContract { VehicleId = v3.Id, StudentMssv = s3.StudentCode, StartDate = new DateOnly(2026, 10, 30), EndDate = today.AddDays(4), MonthlyFee = 80000m, SePayCode = "MPS 29M100003", Status = ParkingContractStatuses.Active };
        db.Context.ParkingContracts.AddRange(c1, c2, c3);
        await db.Context.SaveChangesAsync();

        var failSecondOnce = true;
        var emailMock = new Mock<IParkingExpiryEmailSender>(MockBehavior.Strict);
        emailMock.SetupGet(e => e.IsConfigured).Returns(true);
        emailMock.Setup(e => e.SendParkingExpiryReminderAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string email, string code, string name, string plate, DateOnly endDate, decimal fee, string memo, CancellationToken _) =>
            {
                if (plate == "29M100002" && failSecondOnce)
                {
                    failSecondOnce = false;
                    return Task.FromException(new InvalidOperationException("SMTP transient timeout"));
                }
                return Task.CompletedTask;
            });

        var service = new ParkingService(db.Context, CreateSePayMock().Object, emailMock.Object);

        // Run 1: c1 succeeds, c2 transiently fails, c3 skipped (4 days out)
        var run1 = await service.SendDueExpiryRemindersAsync(today);
        run1.EligibleCount.Should().Be(2);
        run1.SentCount.Should().Be(1);
        run1.FailedCount.Should().Be(1);
        run1.SentContractIds.Should().Equal(c1.Id);
        run1.FailedContractIds.Should().Equal(c2.Id);

        // Run 2: c1 NOT duplicated, c2 retried and succeeds!
        var run2 = await service.SendDueExpiryRemindersAsync(today);
        run2.EligibleCount.Should().Be(1);
        run2.SentCount.Should().Be(1);
        run2.FailedCount.Should().Be(0);
        run2.SentContractIds.Should().Equal(c2.Id);

        // Run 3: idempotent -> 0 sent
        var run3 = await service.SendDueExpiryRemindersAsync(today);
        run3.EligibleCount.Should().Be(0);
        run3.SentCount.Should().Be(0);

        emailMock.Verify(e => e.SendParkingExpiryReminderAsync(
            s1.Email!, s1.StudentCode, s1.FullName, "29M100001", dueIn3Days, 80000m, "MPS 29M100001", It.IsAny<CancellationToken>()), Times.Once);
        emailMock.Verify(e => e.SendParkingExpiryReminderAsync(
            s2.Email!, s2.StudentCode, s2.FullName, "29M100002", dueIn3Days, 80000m, "MPS 29M100002", It.IsAny<CancellationToken>()), Times.Exactly(2));
    }
}
