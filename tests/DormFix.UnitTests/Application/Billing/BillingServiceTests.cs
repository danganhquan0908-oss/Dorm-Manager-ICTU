using DormFix.Application.DTOs.Billing;
using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;
using DormFix.UnitTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace DormFix.UnitTests.Application.Billing;

public sealed class BillingServiceTests
{
    private static Mock<ISePayService> CreateSePayMock()
    {
        var mock = new Mock<ISePayService>(MockBehavior.Strict);
        mock.SetupGet(s => s.IsKtxConfigured).Returns(true);
        mock.Setup(s => s.FormatCanonicalKtxMemo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()))
            .Returns((string bld, string rm, bool includeBld) => includeBld
                ? $"Phong {bld.Trim().ToUpperInvariant()} {rm.Trim().ToUpperInvariant()} chuyen tien dien nuoc"
                : $"Phong {rm.Trim().ToUpperInvariant()} chuyen tien dien nuoc");
        mock.Setup(s => s.GenerateKtxUtilityQr(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string?>()))
            .Returns((string bld, string rm, decimal amt, string? memoOverride) =>
            {
                var memo = !string.IsNullOrWhiteSpace(memoOverride)
                    ? memoOverride
                    : $"Phong {rm.Trim().ToUpperInvariant()} chuyen tien dien nuoc";
                return new SePayQrPayload(
                    "VCB",
                    "Vietcombank",
                    "101000888999",
                    "BAN QUAN LY KTX",
                    amt,
                    memo,
                    $"https://qr.sepay.vn/img?acc=101000888999&bank=VCB&amount={amt:0}&des={Uri.EscapeDataString(memo)}");
            });
        return mock;
    }

    [Fact]
    public async Task Decreasing_meter_index_without_reason_is_rejected_while_replacement_reason_creates_audit_adjustment()
    {
        await using var db = await UnitTestDatabase.CreateAsync();
        var room = await db.Context.Rooms.Include(r => r.Building)
            .FirstAsync(r => r.Building!.Code == "A1" && r.RoomNumber == "101");
        var service = new BillingService(db.Context, CreateSePayMock().Object);

        await service.RecordMeterReadingAsync(new RecordMeterReadingRequest
        {
            RoomId = room.Id,
            PeriodMonth = 10,
            PeriodYear = 2026,
            ElectricOldIndex = 100,
            ElectricNewIndex = 150,
            WaterOldIndex = 20,
            WaterNewIndex = 25,
            ElectricMeterCode = "EL-OLD-01",
            WaterMeterCode = "WA-OLD-01"
        }, db.WardenId);

        var rejectAct = () => service.RecordMeterReadingAsync(new RecordMeterReadingRequest
        {
            RoomId = room.Id,
            PeriodMonth = 11,
            PeriodYear = 2026,
            ElectricNewIndex = 120, // < previous 150 without reason
            WaterNewIndex = 28
        }, db.WardenId);

        await rejectAct.Should().ThrowAsync<InvalidMeterReadingException>();

        var replacementOutcome = await service.RecordMeterReadingAsync(new RecordMeterReadingRequest
        {
            RoomId = room.Id,
            PeriodMonth = 11,
            PeriodYear = 2026,
            ElectricOldIndex = 0,
            ElectricNewIndex = 35,
            WaterOldIndex = 25,
            WaterNewIndex = 30,
            ElectricMeterCode = "EL-NEW-02",
            AdjustmentReason = "Thay đồng hồ điện mới do cháy cuộn đo"
        }, db.WardenId);

        replacementOutcome.MeterRecord.ElectricOldIndex.Should().Be(0);
        replacementOutcome.MeterRecord.ElectricNewIndex.Should().Be(35);
        replacementOutcome.MeterRecord.Adjustments.Should().ContainSingle();
        replacementOutcome.MeterRecord.Adjustments[0].Reason.Should().Contain("Thay đồng hồ điện mới");
        (await db.Context.MeterReadingAdjustments.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Invoice_release_is_blocked_until_an_approved_tariff_covers_the_billing_period()
    {
        await using var db = await UnitTestDatabase.CreateAsync();
        var room = await db.Context.Rooms.FirstAsync();
        var service = new BillingService(db.Context, CreateSePayMock().Object);

        await service.RecordMeterReadingAsync(new RecordMeterReadingRequest
        {
            RoomId = room.Id,
            PeriodMonth = 11,
            PeriodYear = 2026,
            ElectricOldIndex = 100,
            ElectricNewIndex = 140,
            WaterOldIndex = 10,
            WaterNewIndex = 14
        }, db.WardenId);

        var blockedAct = () => service.IssueRoomBillAsync(new IssueRoomBillRequest
        {
            RoomId = room.Id,
            PeriodMonth = 11,
            PeriodYear = 2026,
            DueDate = new DateOnly(2026, 12, 5)
        }, db.WardenId, new DateOnly(2026, 11, 26));

        await blockedAct.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*biểu giá*phê duyệt*");

        // Unapproved draft tariff must still block invoice issuance
        await service.CreateTariffAsync(new UpsertUtilityTariffRequest
        {
            PricingModel = TariffPricingModel.FlatRate,
            TaxPolicy = TariffTaxPolicy.VatIncluded,
            ElectricRate = 2500m,
            WaterRate = 12000m,
            EffectiveFrom = new DateOnly(2026, 11, 1),
            IsApproved = false
        }, db.WardenId, "Warden");

        await blockedAct.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Bill_rounds_each_component_half_up_to_whole_dong_and_selects_tariff_matching_period_boundary()
    {
        await using var db = await UnitTestDatabase.CreateAsync();
        var room = await db.Context.Rooms.Include(r => r.Building)
            .FirstAsync(r => r.Building!.Code == "A3" && r.RoomNumber == "101");
        var sePayMock = CreateSePayMock();
        var service = new BillingService(db.Context, sePayMock.Object);

        // Older tariff (Oct 2026)
        await service.CreateTariffAsync(new UpsertUtilityTariffRequest
        {
            PricingModel = TariffPricingModel.FlatRate,
            TaxPolicy = TariffTaxPolicy.VatIncluded,
            ElectricRate = 2000m,
            WaterRate = 10000m,
            EffectiveFrom = new DateOnly(2026, 10, 1),
            EffectiveTo = new DateOnly(2026, 10, 31),
            IsApproved = true,
            ApprovalReference = "QĐ-10/2026"
        }, db.WardenId, "Warden");

        // Active tariff from Nov 2026 with fractional rates to verify mathematical half-up (0.5 -> 1) rounding
        // Electric: 1 kWh * 2500.5 = 2500.5 -> rounds half-up to 2501
        // Water: 1 m3 * 12000.5 = 12000.5 -> rounds half-up to 12001
        // Total = 2501 + 12001 = 14502 (whole đồng, NOT round(2500.5 + 12000.5) = 14501!)
        await service.CreateTariffAsync(new UpsertUtilityTariffRequest
        {
            PricingModel = TariffPricingModel.FlatRate,
            TaxPolicy = TariffTaxPolicy.VatIncluded,
            ElectricRate = 2500.5m,
            WaterRate = 12000.5m,
            EffectiveFrom = new DateOnly(2026, 11, 1),
            IsApproved = true,
            ApprovalReference = "QĐ-11/2026"
        }, db.WardenId, "Warden");

        var outcome = await service.RecordMeterReadingAsync(new RecordMeterReadingRequest
        {
            RoomId = room.Id,
            PeriodMonth = 11,
            PeriodYear = 2026,
            ElectricOldIndex = 100,
            ElectricNewIndex = 101,
            WaterOldIndex = 20,
            WaterNewIndex = 21,
            IssueInvoiceImmediately = true,
            DueDate = new DateOnly(2026, 12, 5)
        }, db.WardenId, new DateOnly(2026, 11, 26));

        outcome.Bill.Should().NotBeNull();
        outcome.Bill!.ElectricAmount.Should().Be(2501m);
        outcome.Bill.WaterAmount.Should().Be(12001m);
        outcome.Bill.TotalAmount.Should().Be(14502m);
        outcome.Bill.SePayCode.Should().Be("Phong A3 101 chuyen tien dien nuoc");
        outcome.Bill.DueDate.Should().Be(new DateOnly(2026, 12, 5));
        outcome.Bill.Status.Should().Be(UtilityBillStatus.Unpaid);
        outcome.Bill.QrPayload.Should().NotBeNull();
        outcome.Bill.QrPayload!.Amount.Should().Be(14502m);
        outcome.Bill.QrPayload.TransferMemo.Should().Be("Phong A3 101 chuyen tien dien nuoc");
    }

    [Fact]
    public async Task Warden_due_date_edits_toggle_overdue_status_and_vacant_room_bills_remain_room_scoped()
    {
        await using var db = await UnitTestDatabase.CreateAsync();
        // Room A2-102 has 0 students (vacant room!)
        var vacantRoom = await db.Context.Rooms.Include(r => r.Building)
            .FirstAsync(r => r.Building!.Code == "A2" && r.RoomNumber == "102");
        var service = new BillingService(db.Context, CreateSePayMock().Object);

        await service.CreateTariffAsync(new UpsertUtilityTariffRequest
        {
            PricingModel = TariffPricingModel.FlatRate,
            TaxPolicy = TariffTaxPolicy.AddVatPercent,
            VatRatePercent = 8m,
            ElectricRate = 2500m,
            WaterRate = 10000m,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            IsApproved = true,
            ApprovalReference = "QĐ-VAT8/2026"
        }, db.WardenId, "Warden");

        var recorded = await service.RecordMeterReadingAsync(new RecordMeterReadingRequest
        {
            RoomId = vacantRoom.Id,
            PeriodMonth = 11,
            PeriodYear = 2026,
            ElectricOldIndex = 10,
            ElectricNewIndex = 20, // 10 * 2500 * 1.08 = 27000
            WaterOldIndex = 5,
            WaterNewIndex = 7,    // 2 * 10000 * 1.08 = 21600
            IssueInvoiceImmediately = true,
            DueDate = new DateOnly(2026, 11, 20)
        }, db.WardenId, new DateOnly(2026, 11, 26));

        var bill = recorded.Bill!;
        bill.TotalAmount.Should().Be(48600m);
        bill.Status.Should().Be(UtilityBillStatus.Overdue); // 2026-11-26 > DueDate 2026-11-20

        // Warden extends DueDate -> becomes Unpaid again
        var extended = await service.UpdateDueDateAsync(bill.Id, new DateOnly(2026, 12, 10), new DateOnly(2026, 11, 26));
        extended.Status.Should().Be(UtilityBillStatus.Unpaid);
        extended.DueDate.Should().Be(new DateOnly(2026, 12, 10));

        // Adjusting meter reading recalculates unpaid bill and keeps audit trail
        var adjusted = await service.AdjustMeterReadingAsync(recorded.MeterRecord.Id, new AdjustMeterReadingRequest
        {
            NewElectricIndex = 30, // 20 * 2500 * 1.08 = 54000
            NewWaterIndex = 7,     // 21600
            Reason = "Đọc nhầm hàng chục trên công tơ điện"
        }, db.WardenId, new DateOnly(2026, 11, 26));

        adjusted.Bill!.TotalAmount.Should().Be(75600m);
        adjusted.MeterRecord.Adjustments.Should().ContainSingle();
    }
}
