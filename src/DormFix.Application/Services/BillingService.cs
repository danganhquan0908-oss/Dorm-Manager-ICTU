using System.Text.Json;
using DormFix.Application.DTOs.Billing;
using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Application.Services;

/// <summary>
/// Application use cases for approved utility tariffs, room meter recording/adjustments, and whole-room VietQR billing.
/// </summary>
public sealed class BillingService(IDormFixDbContext context, ISePayService sePayService)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly IDormFixDbContext _context = context;
    private readonly ISePayService _sePayService = sePayService;

    public static DateOnly GetVietnamToday(DateOnly? overrideToday = null)
        => overrideToday ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));

    public async Task<UtilityTariffDto> CreateTariffAsync(
        UpsertUtilityTariffRequest request,
        int actorUserId,
        string actorName,
        CancellationToken cancellationToken = default)
    {
        if (request.EffectiveTo.HasValue && request.EffectiveTo.Value < request.EffectiveFrom)
            throw new ArgumentException("Ngày kết thúc hiệu lực không được nhỏ hơn ngày bắt đầu hiệu lực.");
        if (request.ElectricRate < 0 || request.WaterRate < 0)
            throw new ArgumentException("Đơn giá điện và nước không được âm.");

        decimal vatPercent = 0m;
        if (request.TaxPolicy == TariffTaxPolicy.AddVatPercent)
        {
            if (request.VatRatePercent is <= 0m or > 100m)
                throw new ArgumentException("Khi chọn cộng thuế VAT riêng, thuế suất VAT phải lớn hơn 0% và tối đa 100%.");
            vatPercent = request.VatRatePercent;
        }

        string? tierJson = null;
        if (request.PricingModel == TariffPricingModel.Tiered)
        {
            ValidateTierSchedule(request.TierSchedule);
            tierJson = JsonSerializer.Serialize(request.TierSchedule, JsonOptions);
        }

        if (request.IsApproved && string.IsNullOrWhiteSpace(request.ApprovalReference))
            throw new ArgumentException("Biểu giá được phê duyệt bắt buộc phải có số quyết định/căn cứ phê duyệt của Quản sinh hoặc Tài chính.");

        var now = DateTime.UtcNow;
        var effectiveEnd = request.EffectiveTo ?? DateOnly.MaxValue;

        if (request.IsApproved)
        {
            var approvedTariffs = await _context.UtilityTariffs
                .Where(t => t.IsApproved)
                .ToListAsync(cancellationToken);

            var overlaps = approvedTariffs.Any(existing =>
                existing.EffectiveFrom <= effectiveEnd
                && (existing.EffectiveTo ?? DateOnly.MaxValue) >= request.EffectiveFrom);

            if (overlaps)
                throw new InvalidOperationException("Khoảng thời gian hiệu lực bị chồng lấn với một biểu giá đã phê duyệt khác. Vui lòng cập nhật ngày kết thúc biểu giá cũ trước.");
        }

        var entity = new UtilityTariff
        {
            PricingModel = request.PricingModel,
            TaxPolicy = request.TaxPolicy,
            VatRatePercent = vatPercent,
            ElectricRate = request.ElectricRate,
            WaterRate = request.WaterRate,
            TierScheduleJson = tierJson,
            EffectiveFrom = request.EffectiveFrom,
            EffectiveTo = request.EffectiveTo,
            IsApproved = request.IsApproved,
            ApprovalReference = string.IsNullOrWhiteSpace(request.ApprovalReference) ? null : request.ApprovalReference.Trim(),
            ApprovedBy = request.IsApproved && actorUserId > 0 ? actorUserId : null,
            ApprovedAt = request.IsApproved ? now : null,
            CreatedBy = string.IsNullOrWhiteSpace(actorName) ? $"User#{actorUserId}" : actorName.Trim(),
            CreatedAt = now
        };

        await _context.AddAsync(entity, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        return MapTariffToDto(entity);
    }

    public async Task<IReadOnlyList<UtilityTariffDto>> GetTariffsAsync(CancellationToken cancellationToken = default)
    {
        var tariffs = await _context.UtilityTariffs
            .AsNoTracking()
            .OrderByDescending(t => t.EffectiveFrom)
            .ThenByDescending(t => t.CreatedAt)
            .ToListAsync(cancellationToken);
        return tariffs.Select(MapTariffToDto).ToList();
    }

    public async Task<MeterRecordingOutcomeDto> RecordMeterReadingAsync(
        RecordMeterReadingRequest request,
        int wardenId,
        DateOnly? todayVietnamOverride = null,
        CancellationToken cancellationToken = default)
    {
        ValidatePeriod(request.PeriodMonth, request.PeriodYear);
        if (request.IssueInvoiceImmediately && !request.DueDate.HasValue)
            throw new ArgumentException("Vui lòng chọn hạn thanh toán khi phát hành hóa đơn ngay.");

        var todayVn = GetVietnamToday(todayVietnamOverride);
        UtilityMeterRecord? createdRecord = null;
        RoomUtilityBill? createdBill = null;
        Room? targetRoom = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            targetRoom = await _context.Rooms
                .Include(r => r.Building)
                .FirstOrDefaultAsync(r => r.Id == request.RoomId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy phòng cần chốt chỉ số.");

            var duplicateExists = await _context.UtilityMeterRecords.AnyAsync(r =>
                r.RoomId == request.RoomId
                && r.PeriodYear == request.PeriodYear
                && r.PeriodMonth == request.PeriodMonth, ct);
            if (duplicateExists)
                throw new InvalidOperationException($"Phòng {targetRoom.Building?.Code}-{targetRoom.RoomNumber} đã chốt chỉ số kỳ {request.PeriodMonth:D2}/{request.PeriodYear}. Vui lòng dùng chức năng Điều chỉnh chỉ số có lý do.");

            var previousRecord = await _context.UtilityMeterRecords
                .Where(r => r.RoomId == request.RoomId
                    && (r.PeriodYear < request.PeriodYear || (r.PeriodYear == request.PeriodYear && r.PeriodMonth < request.PeriodMonth)))
                .OrderByDescending(r => r.PeriodYear)
                .ThenByDescending(r => r.PeriodMonth)
                .FirstOrDefaultAsync(ct);

            var hasReason = !string.IsNullOrWhiteSpace(request.AdjustmentReason);
            var electricOld = request.ElectricOldIndex ?? previousRecord?.ElectricNewIndex ?? 0;
            var waterOld = request.WaterOldIndex ?? previousRecord?.WaterNewIndex ?? 0;

            if (!request.ElectricOldIndex.HasValue && request.ElectricNewIndex < electricOld && hasReason)
                electricOld = 0;
            if (!request.WaterOldIndex.HasValue && request.WaterNewIndex < waterOld && hasReason)
                waterOld = 0;

            if (electricOld < 0 || waterOld < 0)
                throw new InvalidMeterReadingException("Chỉ số đầu kỳ không được âm.");

            if (request.ElectricNewIndex < electricOld || request.WaterNewIndex < waterOld)
                throw new InvalidMeterReadingException("Chỉ số cuối kỳ không được nhỏ hơn chỉ số đầu kỳ. Nếu thay hoặc reset đồng hồ, hãy nhập lý do điều chỉnh và chỉ số đầu kỳ của đồng hồ mới.");

            var decreasedFromPrevious = previousRecord is not null
                && (electricOld < previousRecord.ElectricNewIndex || waterOld < previousRecord.WaterNewIndex);
            if (decreasedFromPrevious && !hasReason)
                throw new InvalidMeterReadingException("Chỉ số đầu kỳ nhỏ hơn chỉ số cuối kỳ trước. Bắt buộc nhập lý do thay/reset đồng hồ.");

            var now = DateTime.UtcNow;
            createdRecord = new UtilityMeterRecord
            {
                RoomId = targetRoom.Id,
                Room = targetRoom,
                PeriodMonth = request.PeriodMonth,
                PeriodYear = request.PeriodYear,
                ElectricOldIndex = electricOld,
                ElectricNewIndex = request.ElectricNewIndex,
                WaterOldIndex = waterOld,
                WaterNewIndex = request.WaterNewIndex,
                ElectricMeterCode = NullIfWhiteSpace(request.ElectricMeterCode) ?? previousRecord?.ElectricMeterCode,
                WaterMeterCode = NullIfWhiteSpace(request.WaterMeterCode) ?? previousRecord?.WaterMeterCode,
                RecordedBy = wardenId,
                RecordedAt = now
            };

            if (hasReason || (previousRecord is not null && (electricOld != previousRecord.ElectricNewIndex || waterOld != previousRecord.WaterNewIndex)))
            {
                createdRecord.Adjustments.Add(new MeterReadingAdjustment
                {
                    UtilityMeterRecordId = createdRecord.Id,
                    PreviousElectricNewIndex = previousRecord?.ElectricNewIndex,
                    NewElectricIndex = request.ElectricNewIndex,
                    PreviousWaterNewIndex = previousRecord?.WaterNewIndex,
                    NewWaterIndex = request.WaterNewIndex,
                    PreviousElectricMeterCode = previousRecord?.ElectricMeterCode,
                    NewElectricMeterCode = createdRecord.ElectricMeterCode,
                    PreviousWaterMeterCode = previousRecord?.WaterMeterCode,
                    NewWaterMeterCode = createdRecord.WaterMeterCode,
                    Reason = request.AdjustmentReason?.Trim() ?? "Điều chỉnh chỉ số đầu kỳ khi chốt số.",
                    AdjustedBy = wardenId,
                    AdjustedAt = now
                });
            }

            await _context.AddAsync(createdRecord, ct);

            if (request.IssueInvoiceImmediately)
            {
                createdBill = await CreateBillInTransactionAsync(targetRoom, createdRecord, request.DueDate!.Value, todayVn, ct);
            }
        }, cancellationToken);

        return new MeterRecordingOutcomeDto
        {
            MeterRecord = MapMeterRecordToDto(createdRecord!, targetRoom!),
            Bill = createdBill is null ? null : MapBillToDto(createdBill, targetRoom!, createdRecord!)
        };
    }

    public async Task<MeterRecordingOutcomeDto> AdjustMeterReadingAsync(
        Guid meterRecordId,
        AdjustMeterReadingRequest request,
        int wardenId,
        DateOnly? todayVietnamOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new ArgumentException("Lý do điều chỉnh chỉ số là bắt buộc.");

        var todayVn = GetVietnamToday(todayVietnamOverride);
        UtilityMeterRecord? record = null;
        RoomUtilityBill? existingBill = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            record = await _context.UtilityMeterRecords
                .Include(r => r.Room).ThenInclude(rm => rm!.Building)
                .Include(r => r.Adjustments)
                .FirstOrDefaultAsync(r => r.Id == meterRecordId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy bản ghi chỉ số điện nước.");

            if (request.NewElectricIndex < record.ElectricOldIndex || request.NewWaterIndex < record.WaterOldIndex)
                throw new InvalidMeterReadingException("Chỉ số sau điều chỉnh không được nhỏ hơn chỉ số đầu kỳ.");

            existingBill = await _context.RoomUtilityBills
                .Include(b => b.PaymentTransaction)
                .FirstOrDefaultAsync(b => b.UtilityMeterRecordId == record.Id, ct);

            if (existingBill is not null && existingBill.Status == UtilityBillStatus.Paid)
                throw new InvalidOperationException("Hóa đơn kỳ này đã được thanh toán (PAID), không thể ghi đè chỉ số đã lập hóa đơn.");

            var now = DateTime.UtcNow;
            var adjustment = new MeterReadingAdjustment
            {
                UtilityMeterRecordId = record.Id,
                PreviousElectricNewIndex = record.ElectricNewIndex,
                NewElectricIndex = request.NewElectricIndex,
                PreviousWaterNewIndex = record.WaterNewIndex,
                NewWaterIndex = request.NewWaterIndex,
                PreviousElectricMeterCode = record.ElectricMeterCode,
                NewElectricMeterCode = NullIfWhiteSpace(request.NewElectricMeterCode) ?? record.ElectricMeterCode,
                PreviousWaterMeterCode = record.WaterMeterCode,
                NewWaterMeterCode = NullIfWhiteSpace(request.NewWaterMeterCode) ?? record.WaterMeterCode,
                Reason = request.Reason.Trim(),
                AdjustedBy = wardenId,
                AdjustedAt = now
            };
            await _context.AddAsync(adjustment, ct);

            record.ElectricNewIndex = request.NewElectricIndex;
            record.WaterNewIndex = request.NewWaterIndex;
            if (!string.IsNullOrWhiteSpace(request.NewElectricMeterCode))
                record.ElectricMeterCode = request.NewElectricMeterCode.Trim();
            if (!string.IsNullOrWhiteSpace(request.NewWaterMeterCode))
                record.WaterMeterCode = request.NewWaterMeterCode.Trim();

            if (existingBill is not null)
            {
                var tariff = await ResolveApprovedTariffAsync(record.PeriodYear, record.PeriodMonth, ct);
                ApplyTariffCalculation(existingBill, record, tariff, todayVn);
            }
        }, cancellationToken);

        return new MeterRecordingOutcomeDto
        {
            MeterRecord = MapMeterRecordToDto(record!, record!.Room!),
            Bill = existingBill is null ? null : MapBillToDto(existingBill, record.Room!, record)
        };
    }

    public async Task<RoomUtilityBillDto> IssueRoomBillAsync(
        IssueRoomBillRequest request,
        int wardenId,
        DateOnly? todayVietnamOverride = null,
        CancellationToken cancellationToken = default)
    {
        ValidatePeriod(request.PeriodMonth, request.PeriodYear);
        var todayVn = GetVietnamToday(todayVietnamOverride);
        RoomUtilityBill? createdBill = null;
        UtilityMeterRecord? meterRecord = null;
        Room? room = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            room = await _context.Rooms
                .Include(r => r.Building)
                .FirstOrDefaultAsync(r => r.Id == request.RoomId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy phòng cần phát hành hóa đơn.");

            meterRecord = await _context.UtilityMeterRecords
                .Include(r => r.Adjustments)
                .FirstOrDefaultAsync(r =>
                    r.RoomId == request.RoomId
                    && r.PeriodYear == request.PeriodYear
                    && r.PeriodMonth == request.PeriodMonth, ct)
                ?? throw new InvalidOperationException("Chưa chốt chỉ số điện nước cho phòng ở kỳ này. Vui lòng chốt chỉ số trước khi phát hành hóa đơn.");

            var billExists = await _context.RoomUtilityBills.AnyAsync(b =>
                b.RoomId == request.RoomId
                && b.PeriodYear == request.PeriodYear
                && b.PeriodMonth == request.PeriodMonth, ct);
            if (billExists)
                throw new InvalidOperationException($"Phòng {room.Building?.Code}-{room.RoomNumber} đã có hóa đơn điện nước kỳ {request.PeriodMonth:D2}/{request.PeriodYear}.");

            createdBill = await CreateBillInTransactionAsync(room, meterRecord, request.DueDate, todayVn, ct);
        }, cancellationToken);

        return MapBillToDto(createdBill!, room!, meterRecord!);
    }

    public async Task<RoomUtilityBillDto> UpdateDueDateAsync(
        Guid billId,
        DateOnly newDueDate,
        DateOnly? todayVietnamOverride = null,
        CancellationToken cancellationToken = default)
    {
        var todayVn = GetVietnamToday(todayVietnamOverride);
        var bill = await _context.RoomUtilityBills
            .Include(b => b.Room).ThenInclude(r => r!.Building)
            .Include(b => b.MeterRecord).ThenInclude(m => m!.Adjustments)
            .Include(b => b.PaymentTransaction)
            .FirstOrDefaultAsync(b => b.Id == billId, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy hóa đơn điện nước.");

        bill.UpdateDueDate(newDueDate, todayVn);
        await _context.SaveChangesAsync(cancellationToken);
        return MapBillToDto(bill, bill.Room!, bill.MeterRecord!);
    }

    public async Task<IReadOnlyList<RoomUtilityBillDto>> GetWardenBillsAsync(
        string? buildingCode,
        int? periodYear,
        int? periodMonth,
        UtilityBillStatus? status,
        DateOnly? todayVietnamOverride = null,
        CancellationToken cancellationToken = default)
    {
        var todayVn = GetVietnamToday(todayVietnamOverride);
        var query = _context.RoomUtilityBills
            .Include(b => b.Room).ThenInclude(r => r!.Building)
            .Include(b => b.MeterRecord).ThenInclude(m => m!.Adjustments)
            .Include(b => b.PaymentTransaction)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(buildingCode) && !string.Equals(buildingCode, "all", StringComparison.OrdinalIgnoreCase))
        {
            var code = buildingCode.Trim().ToUpperInvariant();
            query = query.Where(b => b.Room != null && b.Room.Building != null && b.Room.Building.Code.ToUpper() == code);
        }

        if (periodYear.HasValue)
            query = query.Where(b => b.PeriodYear == periodYear.Value);

        if (periodMonth.HasValue)
            query = query.Where(b => b.PeriodMonth == periodMonth.Value);

        var bills = await query
            .OrderByDescending(b => b.PeriodYear)
            .ThenByDescending(b => b.PeriodMonth)
            .ThenBy(b => b.Room!.Building!.Code)
            .ThenBy(b => b.Room!.RoomNumber)
            .ToListAsync(cancellationToken);

        var anyChanged = false;
        foreach (var bill in bills)
            anyChanged |= bill.RefreshOverdueStatus(todayVn);
        if (anyChanged)
            await _context.SaveChangesAsync(cancellationToken);

        if (status.HasValue)
            bills = bills.Where(b => b.Status == status.Value).ToList();

        var roomIds = bills.Select(b => b.RoomId).Distinct().ToList();
        var activeOccupancies = roomIds.Count == 0
            ? new Dictionary<int, int>()
            : await _context.RoomAssignments
                .AsNoTracking()
                .Where(a => a.Status == RoomAssignmentStatus.Active && roomIds.Contains(a.RoomId))
                .GroupBy(a => a.RoomId)
                .Select(g => new { RoomId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.RoomId, x => x.Count, cancellationToken);

        return bills
            .Select(b => MapBillToDto(b, b.Room!, b.MeterRecord!, activeOccupancies.GetValueOrDefault(b.RoomId, 0)))
            .ToList();
    }

    public async Task<IReadOnlyList<RoomUtilityBillDto>> GetStudentRoomBillsAsync(
        string studentCode,
        DateOnly? todayVietnamOverride = null,
        CancellationToken cancellationToken = default)
    {
        var assignment = await _context.RoomAssignments
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.StudentMssv == studentCode && a.Status == RoomAssignmentStatus.Active, cancellationToken)
            ?? throw new InvalidOperationException("Tài khoản sinh viên chưa có phân công phòng cư trú hiệu lực.");

        var todayVn = GetVietnamToday(todayVietnamOverride);
        var bills = await _context.RoomUtilityBills
            .Where(b => b.RoomId == assignment.RoomId)
            .Include(b => b.Room).ThenInclude(r => r!.Building)
            .Include(b => b.MeterRecord).ThenInclude(m => m!.Adjustments)
            .Include(b => b.PaymentTransaction)
            .OrderByDescending(b => b.PeriodYear)
            .ThenByDescending(b => b.PeriodMonth)
            .ToListAsync(cancellationToken);

        var anyChanged = false;
        foreach (var bill in bills)
            anyChanged |= bill.RefreshOverdueStatus(todayVn);
        if (anyChanged)
            await _context.SaveChangesAsync(cancellationToken);

        return bills.Select(b => MapBillToDto(b, b.Room!, b.MeterRecord!)).ToList();
    }

    public async Task<RoomUtilityBillDto?> GetRoomBillAsync(
        int roomId,
        int? periodYear,
        int? periodMonth,
        DateOnly? todayVietnamOverride = null,
        CancellationToken cancellationToken = default)
    {
        var todayVn = GetVietnamToday(todayVietnamOverride);
        var query = _context.RoomUtilityBills
            .Where(b => b.RoomId == roomId)
            .Include(b => b.Room).ThenInclude(r => r!.Building)
            .Include(b => b.MeterRecord).ThenInclude(m => m!.Adjustments)
            .Include(b => b.PaymentTransaction)
            .AsQueryable();

        if (periodYear.HasValue)
            query = query.Where(b => b.PeriodYear == periodYear.Value);
        if (periodMonth.HasValue)
            query = query.Where(b => b.PeriodMonth == periodMonth.Value);

        var bill = await query
            .OrderByDescending(b => b.PeriodYear)
            .ThenByDescending(b => b.PeriodMonth)
            .FirstOrDefaultAsync(cancellationToken);

        if (bill is null) return null;
        if (bill.RefreshOverdueStatus(todayVn))
            await _context.SaveChangesAsync(cancellationToken);

        return MapBillToDto(bill, bill.Room!, bill.MeterRecord!);
    }

    private async Task<RoomUtilityBill> CreateBillInTransactionAsync(
        Room room,
        UtilityMeterRecord meterRecord,
        DateOnly dueDate,
        DateOnly todayVn,
        CancellationToken ct)
    {
        if (!_sePayService.IsKtxConfigured)
            throw new InvalidOperationException("Chưa cấu hình tài khoản ngân hàng SePay thụ hưởng của KTX. Không thể phát hành mã VietQR hóa đơn.");

        var tariff = await ResolveApprovedTariffAsync(meterRecord.PeriodYear, meterRecord.PeriodMonth, ct);
        var buildingCode = room.Building?.Code ?? throw new InvalidOperationException("Phòng chưa gắn với tòa nhà hợp lệ.");
        var normalizedRoomKey = NormalizeRoomKey(room.RoomNumber);
        var allRoomNumbers = await _context.Rooms
            .AsNoTracking()
            .Select(r => r.RoomNumber)
            .ToListAsync(ct);
        var hasDuplicateRoomNumber = allRoomNumbers.Count(rn =>
            string.Equals(NormalizeRoomKey(rn), normalizedRoomKey, StringComparison.OrdinalIgnoreCase)) > 1;
        var sePayCode = _sePayService.FormatCanonicalKtxMemo(buildingCode, room.RoomNumber, hasDuplicateRoomNumber);

        var now = DateTime.UtcNow;
        var bill = new RoomUtilityBill
        {
            RoomId = room.Id,
            Room = room,
            UtilityMeterRecordId = meterRecord.Id,
            MeterRecord = meterRecord,
            PeriodMonth = meterRecord.PeriodMonth,
            PeriodYear = meterRecord.PeriodYear,
            SePayCode = sePayCode,
            DueDate = dueDate,
            CreatedAt = now,
            UpdatedAt = now
        };

        ApplyTariffCalculation(bill, meterRecord, tariff, todayVn);
        await _context.AddAsync(bill, ct);
        return bill;
    }

    private async Task<UtilityTariff> ResolveApprovedTariffAsync(int periodYear, int periodMonth, CancellationToken ct)
    {
        var periodAnchor = new DateOnly(periodYear, periodMonth, 1);
        var approvedTariffs = await _context.UtilityTariffs
            .AsNoTracking()
            .Where(t => t.IsApproved)
            .OrderByDescending(t => t.EffectiveFrom)
            .ToListAsync(ct);

        var matched = approvedTariffs.FirstOrDefault(t =>
            t.EffectiveFrom <= periodAnchor
            && (!t.EffectiveTo.HasValue || t.EffectiveTo.Value >= periodAnchor));

        return matched ?? throw new InvalidOperationException(
            $"Chưa có biểu giá điện nước được phê duyệt cho kỳ {periodMonth:D2}/{periodYear}. Quản sinh/Tài chính phải phê duyệt biểu giá trước khi phát hành hóa đơn.");
    }

    private static void ApplyTariffCalculation(RoomUtilityBill bill, UtilityMeterRecord meterRecord, UtilityTariff tariff, DateOnly todayVn)
    {
        decimal electricConsumption = meterRecord.ElectricNewIndex - meterRecord.ElectricOldIndex;
        decimal waterConsumption = meterRecord.WaterNewIndex - meterRecord.WaterOldIndex;
        if (electricConsumption < 0 || waterConsumption < 0)
            throw new InvalidMeterReadingException("Lượng tiêu thụ điện hoặc nước không hợp lệ (< 0).");

        TariffTierScheduleDto? schedule = null;
        if (tariff.PricingModel == TariffPricingModel.Tiered && !string.IsNullOrWhiteSpace(tariff.TierScheduleJson))
        {
            schedule = JsonSerializer.Deserialize<TariffTierScheduleDto>(tariff.TierScheduleJson, JsonOptions);
        }

        var (rawElectric, roundedElectric) = CalculateComponentAmount(
            electricConsumption,
            tariff.ElectricRate,
            schedule?.ElectricTiers,
            tariff.PricingModel,
            tariff.TaxPolicy,
            tariff.VatRatePercent);

        var (rawWater, roundedWater) = CalculateComponentAmount(
            waterConsumption,
            tariff.WaterRate,
            schedule?.WaterTiers,
            tariff.PricingModel,
            tariff.TaxPolicy,
            tariff.VatRatePercent);

        bill.ElectricConsumption = electricConsumption;
        bill.WaterConsumption = waterConsumption;
        bill.ElectricAmount = roundedElectric;
        bill.WaterAmount = roundedWater;
        bill.TotalAmount = roundedElectric + roundedWater;
        bill.Status = todayVn > bill.DueDate ? UtilityBillStatus.Overdue : UtilityBillStatus.Unpaid;
        bill.UpdatedAt = DateTime.UtcNow;

        bill.TariffBreakdownJson = JsonSerializer.Serialize(new
        {
            tariffId = tariff.Id,
            approvalReference = tariff.ApprovalReference,
            pricingModel = tariff.PricingModel.ToString(),
            taxPolicy = tariff.TaxPolicy.ToString(),
            vatRatePercent = tariff.VatRatePercent,
            electricOldIndex = meterRecord.ElectricOldIndex,
            electricNewIndex = meterRecord.ElectricNewIndex,
            electricConsumption,
            electricUnitRate = tariff.ElectricRate,
            electricRawAmount = rawElectric,
            electricRoundedAmount = roundedElectric,
            waterOldIndex = meterRecord.WaterOldIndex,
            waterNewIndex = meterRecord.WaterNewIndex,
            waterConsumption,
            waterUnitRate = tariff.WaterRate,
            waterRawAmount = rawWater,
            waterRoundedAmount = roundedWater,
            totalWholeDong = bill.TotalAmount
        }, JsonOptions);
    }

    private static (decimal RawWithTax, decimal RoundedWholeDong) CalculateComponentAmount(
        decimal consumption,
        decimal flatRate,
        IReadOnlyList<TariffTierStepDto>? tiers,
        TariffPricingModel pricingModel,
        TariffTaxPolicy taxPolicy,
        decimal vatPercent)
    {
        if (consumption <= 0m) return (0m, 0m);

        decimal subtotal;
        if (pricingModel == TariffPricingModel.Tiered && tiers is { Count: > 0 })
        {
            subtotal = 0m;
            decimal previousCap = 0m;
            decimal remaining = consumption;
            foreach (var tier in tiers.OrderBy(t => t.UpToUnits))
            {
                if (remaining <= 0m) break;
                var slabWidth = Math.Max(0m, tier.UpToUnits - previousCap);
                var usedInSlab = Math.Min(remaining, slabWidth);
                subtotal += usedInSlab * tier.UnitPrice;
                remaining -= usedInSlab;
                previousCap = tier.UpToUnits;
            }
            if (remaining > 0m)
            {
                var topPrice = tiers.OrderBy(t => t.UpToUnits).Last().UnitPrice;
                subtotal += remaining * topPrice;
            }
        }
        else
        {
            subtotal = consumption * flatRate;
        }

        var withTax = taxPolicy == TariffTaxPolicy.AddVatPercent
            ? subtotal * (1m + vatPercent / 100m)
            : subtotal;

        var rounded = Math.Round(withTax, 0, MidpointRounding.AwayFromZero);
        return (withTax, rounded);
    }

    private static void ValidateTierSchedule(TariffTierScheduleDto? schedule)
    {
        if (schedule is null || schedule.ElectricTiers is not { Count: > 0 } || schedule.WaterTiers is not { Count: > 0 })
            throw new ArgumentException("Biểu giá bậc thang yêu cầu danh sách bậc điện và bậc nước không rỗng.");

        ValidateTiers(schedule.ElectricTiers, "điện");
        ValidateTiers(schedule.WaterTiers, "nước");
    }

    private static void ValidateTiers(IReadOnlyList<TariffTierStepDto> tiers, string label)
    {
        decimal prev = 0m;
        foreach (var step in tiers)
        {
            if (step.UpToUnits <= prev || step.UnitPrice < 0m)
                throw new ArgumentException($"Các bậc thang {label} phải có ngưỡng tăng dần dương và đơn giá không âm.");
            prev = step.UpToUnits;
        }
    }

    private static void ValidatePeriod(int month, int year)
    {
        if (month is < 1 or > 12)
            throw new ArgumentException("Tháng chốt số phải từ 1 đến 12.");
        if (year is < 2020 or > 2100)
            throw new ArgumentException("Năm chốt số không hợp lệ.");
    }

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NormalizeRoomKey(string? raw)
        => string.IsNullOrWhiteSpace(raw)
            ? string.Empty
            : new string(raw.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    private static UtilityTariffDto MapTariffToDto(UtilityTariff entity) => new()
    {
        Id = entity.Id,
        PricingModel = entity.PricingModel,
        TaxPolicy = entity.TaxPolicy,
        VatRatePercent = entity.VatRatePercent,
        ElectricRate = entity.ElectricRate,
        WaterRate = entity.WaterRate,
        TierSchedule = string.IsNullOrWhiteSpace(entity.TierScheduleJson)
            ? null
            : JsonSerializer.Deserialize<TariffTierScheduleDto>(entity.TierScheduleJson, JsonOptions),
        EffectiveFrom = entity.EffectiveFrom,
        EffectiveTo = entity.EffectiveTo,
        IsApproved = entity.IsApproved,
        ApprovalReference = entity.ApprovalReference,
        ApprovedBy = entity.ApprovedBy,
        ApprovedAt = entity.ApprovedAt,
        CreatedBy = entity.CreatedBy,
        CreatedAt = entity.CreatedAt
    };

    public static UtilityMeterRecordDto MapMeterRecordToDto(UtilityMeterRecord record, Room room) => new()
    {
        Id = record.Id,
        RoomId = record.RoomId,
        BuildingCode = room.Building?.Code ?? string.Empty,
        RoomNumber = room.RoomNumber,
        PeriodMonth = record.PeriodMonth,
        PeriodYear = record.PeriodYear,
        ElectricOldIndex = record.ElectricOldIndex,
        ElectricNewIndex = record.ElectricNewIndex,
        WaterOldIndex = record.WaterOldIndex,
        WaterNewIndex = record.WaterNewIndex,
        ElectricMeterCode = record.ElectricMeterCode,
        WaterMeterCode = record.WaterMeterCode,
        RecordedBy = record.RecordedBy,
        RecordedAt = record.RecordedAt,
        Adjustments = record.Adjustments
            .OrderByDescending(a => a.AdjustedAt)
            .Select(a => new MeterReadingAdjustmentDto
            {
                Id = a.Id,
                PreviousElectricNewIndex = a.PreviousElectricNewIndex,
                NewElectricIndex = a.NewElectricIndex,
                PreviousWaterNewIndex = a.PreviousWaterNewIndex,
                NewWaterIndex = a.NewWaterIndex,
                PreviousElectricMeterCode = a.PreviousElectricMeterCode,
                NewElectricMeterCode = a.NewElectricMeterCode,
                PreviousWaterMeterCode = a.PreviousWaterMeterCode,
                NewWaterMeterCode = a.NewWaterMeterCode,
                Reason = a.Reason,
                AdjustedBy = a.AdjustedBy,
                AdjustedAt = a.AdjustedAt
            })
            .ToList()
    };

    public RoomUtilityBillDto MapBillToDto(RoomUtilityBill bill, Room room, UtilityMeterRecord meterRecord, int? activeOccupancyOverride = null)
    {
        var buildingCode = room.Building?.Code ?? string.Empty;
        SePayQrPayload? qr = null;
        if (bill.Status != UtilityBillStatus.Paid && _sePayService.IsKtxConfigured && !string.IsNullOrWhiteSpace(buildingCode))
        {
            qr = _sePayService.GenerateKtxUtilityQr(buildingCode, room.RoomNumber, bill.TotalAmount, bill.SePayCode);
        }

        UtilityBillReceiptDto? receipt = null;
        if (bill.Status == UtilityBillStatus.Paid)
        {
            var paidByDisplay = !string.IsNullOrWhiteSpace(bill.PaidByStudentMssv)
                ? (!string.IsNullOrWhiteSpace(bill.PaidByStudentName)
                    ? $"{bill.PaidByStudentName} ({bill.PaidByStudentMssv})"
                    : bill.PaidByStudentMssv)
                : "Không xác định";

            receipt = new UtilityBillReceiptDto
            {
                TransactionId = bill.PaymentTransactionId ?? Guid.Empty,
                ReferenceCode = bill.PaymentTransaction?.ReferenceCode ?? string.Empty,
                SePayTransactionId = bill.PaymentTransaction?.SePayTransactionId ?? 0,
                Gateway = bill.PaymentTransaction?.Gateway ?? string.Empty,
                Amount = bill.PaymentTransaction?.Amount ?? bill.TotalAmount,
                PaidAt = bill.PaidAt ?? bill.UpdatedAt,
                PaidByStudentMssv = bill.PaidByStudentMssv,
                PaidByDisplay = paidByDisplay
            };
        }

        return new RoomUtilityBillDto
        {
            Id = bill.Id,
            RoomId = bill.RoomId,
            BuildingCode = buildingCode,
            BuildingName = room.Building?.Name ?? string.Empty,
            RoomNumber = room.RoomNumber,
            CurrentOccupancy = activeOccupancyOverride ?? room.CurrentOccupancy,
            UtilityMeterRecordId = bill.UtilityMeterRecordId,
            PeriodMonth = bill.PeriodMonth,
            PeriodYear = bill.PeriodYear,
            ElectricOldIndex = meterRecord.ElectricOldIndex,
            ElectricNewIndex = meterRecord.ElectricNewIndex,
            ElectricConsumption = bill.ElectricConsumption,
            WaterOldIndex = meterRecord.WaterOldIndex,
            WaterNewIndex = meterRecord.WaterNewIndex,
            WaterConsumption = bill.WaterConsumption,
            ElectricMeterCode = meterRecord.ElectricMeterCode,
            WaterMeterCode = meterRecord.WaterMeterCode,
            ElectricAmount = bill.ElectricAmount,
            WaterAmount = bill.WaterAmount,
            TotalAmount = bill.TotalAmount,
            TariffBreakdownJson = bill.TariffBreakdownJson,
            SePayCode = bill.SePayCode,
            Status = bill.Status,
            DueDate = bill.DueDate,
            CreatedAt = bill.CreatedAt,
            UpdatedAt = bill.UpdatedAt,
            QrPayload = qr,
            Receipt = receipt
        };
    }
}
