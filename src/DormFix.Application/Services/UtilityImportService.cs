using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DormFix.Application.DTOs.Billing;
using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Application.Services;

/// <summary>
/// Previews, validates, and atomically imports bulk KTX utility spreadsheets (.xlsx/.csv/.pdf)
/// into approved tariffs, room meter records, and whole-room SePay bills without manual entry.
/// </summary>
public sealed class UtilityImportService(
    IDormFixDbContext context,
    IUtilityWorkbookReader workbookReader,
    ISePayService sePayService)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly IDormFixDbContext _context = context;
    private readonly IUtilityWorkbookReader _workbookReader = workbookReader;
    private readonly ISePayService _sePayService = sePayService;

    public async Task<UtilityImportPreviewDto> PreviewAsync(
        Stream fileStream,
        string fileName,
        int? overridePeriodMonth = null,
        int? overridePeriodYear = null,
        DateOnly? todayVietnamOverride = null,
        CancellationToken cancellationToken = default)
    {
        var parsed = await _workbookReader.ReadAsync(fileStream, fileName, cancellationToken);
        return await BuildPreviewInternalAsync(parsed, overridePeriodMonth, overridePeriodYear, todayVietnamOverride, cancellationToken);
    }

    public async Task<UtilityImportCommitResultDto> CommitAsync(
        Stream fileStream,
        string fileName,
        int wardenUserId,
        string wardenName,
        int? overridePeriodMonth = null,
        int? overridePeriodYear = null,
        DateOnly? dueDate = null,
        string? approvalReference = null,
        bool skipErrorRows = false,
        DateOnly? todayVietnamOverride = null,
        CancellationToken cancellationToken = default)
    {
        var parsed = await _workbookReader.ReadAsync(fileStream, fileName, cancellationToken);
        UtilityImportCommitResultDto? outcome = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var preview = await BuildPreviewInternalAsync(parsed, overridePeriodMonth, overridePeriodYear, todayVietnamOverride, ct);

            if (preview.DetectedElectricUnitPrice <= 0m && preview.DetectedWaterUnitPrice <= 0m)
                throw new InvalidOperationException("Tệp tải lên chưa chứa đơn giá/thành tiền điện nước và hệ thống chưa có biểu giá được phê duyệt cho kỳ này.");

            if (preview.ErrorCount > 0 && !skipErrorRows)
                throw new InvalidOperationException($"Tệp có {preview.ErrorCount} dòng dữ liệu phòng KTX bị lỗi chỉ số/công thức. Vui lòng kiểm tra lại hoặc chọn bỏ qua dòng lỗi để tiếp tục.");

            var readyRows = preview.Rows.Where(r => r.Status == UtilityImportRowStatus.Ready && r.MatchedRoomId.HasValue).ToList();
            if (readyRows.Count == 0)
                throw new InvalidOperationException("Không có phòng hợp lệ mới nào sẵn sàng phát hành hóa đơn trong tệp này (có thể tất cả đã phát hành trước đó).");

            var effectiveDueDate = dueDate ?? preview.SuggestedDueDate;
            var effectiveRef = string.IsNullOrWhiteSpace(approvalReference)
                ? preview.SuggestedApprovalReference
                : approvalReference.Trim();

            var tariff = await EnsureApprovedTariffForImportedPeriodAsync(
                preview.PeriodYear,
                preview.PeriodMonth,
                preview.DetectedElectricUnitPrice,
                preview.DetectedWaterUnitPrice,
                effectiveRef,
                wardenUserId,
                wardenName,
                ct);

            var todayVn = BillingService.GetVietnamToday(todayVietnamOverride);
            var nowUtc = DateTime.UtcNow;

            var roomIds = readyRows.Select(r => r.MatchedRoomId!.Value).Distinct().ToList();
            var roomsById = await _context.Rooms
                .Include(r => r.Building)
                .Where(r => roomIds.Contains(r.Id))
                .ToDictionaryAsync(r => r.Id, ct);

            var existingMeterRoomIds = await _context.UtilityMeterRecords
                .Where(m => m.PeriodYear == preview.PeriodYear && m.PeriodMonth == preview.PeriodMonth && roomIds.Contains(m.RoomId))
                .Select(m => m.RoomId)
                .ToListAsync(ct);
            var existingMeterSet = existingMeterRoomIds.ToHashSet();

            var existingBillRoomIds = await _context.RoomUtilityBills
                .Where(b => b.PeriodYear == preview.PeriodYear && b.PeriodMonth == preview.PeriodMonth && roomIds.Contains(b.RoomId))
                .Select(b => b.RoomId)
                .ToListAsync(ct);
            var existingBillSet = existingBillRoomIds.ToHashSet();

            var createdBills = new List<(RoomUtilityBill Bill, UtilityMeterRecord Meter, Room Room, int Occupancy)>();
            var skippedAlreadyIssued = preview.AlreadyIssuedCount;

            foreach (var row in readyRows)
            {
                var roomId = row.MatchedRoomId!.Value;
                if (existingBillSet.Contains(roomId))
                {
                    skippedAlreadyIssued++;
                    continue;
                }

                var room = roomsById[roomId];
                var buildingCode = room.Building?.Code ?? row.MatchedBuildingCode ?? "KTX";

                UtilityMeterRecord meterRecord;
                if (existingMeterSet.Contains(roomId))
                {
                    meterRecord = await _context.UtilityMeterRecords
                        .FirstAsync(m => m.RoomId == roomId && m.PeriodYear == preview.PeriodYear && m.PeriodMonth == preview.PeriodMonth, ct);
                }
                else
                {
                    meterRecord = new UtilityMeterRecord
                    {
                        RoomId = roomId,
                        PeriodMonth = preview.PeriodMonth,
                        PeriodYear = preview.PeriodYear,
                        ElectricOldIndex = row.ElectricOldIndex,
                        ElectricNewIndex = row.ElectricNewIndex,
                        WaterOldIndex = row.WaterOldIndex,
                        WaterNewIndex = row.WaterNewIndex,
                        RecordedBy = wardenUserId,
                        RecordedAt = nowUtc
                    };
                    await _context.AddAsync(meterRecord, ct);
                }

                var breakdownPayload = new
                {
                    tariffId = tariff.Id,
                    source = "BULK_IMPORT",
                    sourceFile = parsed.FileName,
                    sourceFormat = parsed.SourceFormat,
                    pricingModel = tariff.PricingModel.ToString(),
                    taxPolicy = tariff.TaxPolicy.ToString(),
                    approvalReference = effectiveRef,
                    electricUnitPrice = row.ElectricUnitPrice,
                    waterUnitPrice = row.WaterUnitPrice,
                    waterSupplyAmount = row.WaterSupplyAmount,
                    waterDrainageAmount = row.WaterDrainageAmount,
                    electricConsumption = row.ElectricConsumption,
                    waterConsumption = row.WaterConsumption,
                    electricAmount = row.ElectricAmount,
                    waterAmount = row.WaterAmount,
                    totalAmount = row.TotalAmount
                };

                var bill = new RoomUtilityBill
                {
                    RoomId = roomId,
                    UtilityMeterRecordId = meterRecord.Id,
                    PeriodMonth = preview.PeriodMonth,
                    PeriodYear = preview.PeriodYear,
                    ElectricConsumption = row.ElectricConsumption,
                    WaterConsumption = row.WaterConsumption,
                    ElectricAmount = row.ElectricAmount,
                    WaterAmount = row.WaterAmount,
                    TotalAmount = row.TotalAmount,
                    TariffBreakdownJson = JsonSerializer.Serialize(breakdownPayload, JsonOptions),
                    SePayCode = !string.IsNullOrWhiteSpace(row.SePayCode)
                        ? row.SePayCode
                        : _sePayService.FormatCanonicalKtxMemo(buildingCode, room.RoomNumber),
                    Status = effectiveDueDate < todayVn ? UtilityBillStatus.Overdue : UtilityBillStatus.Unpaid,
                    DueDate = effectiveDueDate,
                    CreatedAt = nowUtc,
                    UpdatedAt = nowUtc
                };

                await _context.AddAsync(bill, ct);
                createdBills.Add((bill, meterRecord, room, row.CurrentOccupancy));
            }

            await _context.SaveChangesAsync(ct);

            var billDtos = createdBills.Select(entry => MapBillDto(entry.Bill, entry.Meter, entry.Room, entry.Occupancy)).ToList();
            outcome = new UtilityImportCommitResultDto
            {
                PeriodMonth = preview.PeriodMonth,
                PeriodYear = preview.PeriodYear,
                DueDate = effectiveDueDate,
                AppliedTariffId = tariff.Id,
                AppliedElectricUnitPrice = tariff.ElectricRate,
                AppliedWaterUnitPrice = tariff.WaterRate,
                ApprovalReference = effectiveRef,
                IssuedBillsCount = billDtos.Count,
                SkippedAlreadyIssuedCount = skippedAlreadyIssued,
                SkippedUnmatchedCount = preview.UnmatchedRoomCount,
                SkippedErrorCount = preview.ErrorCount,
                TotalCollectibleAmount = billDtos.Sum(b => b.TotalAmount),
                IssuedBills = billDtos
            };
        }, cancellationToken);

        return outcome!;
    }

    public async Task<(byte[] Bytes, string FileName)> GenerateTemplateAsync(
        int? periodMonth = null,
        int? periodYear = null,
        CancellationToken cancellationToken = default)
    {
        var todayVn = BillingService.GetVietnamToday();
        var month = periodMonth is >= 1 and <= 12 ? periodMonth.Value : todayVn.Month;
        var year = periodYear is >= 2020 and <= 2100 ? periodYear.Value : todayVn.Year;

        var rooms = await _context.Rooms
            .AsNoTracking()
            .Include(r => r.Building)
            .OrderBy(r => r.Building!.Code.Length)
            .ThenBy(r => r.Building!.Code)
            .ThenBy(r => r.Floor)
            .ThenBy(r => r.RoomNumber.Length)
            .ThenBy(r => r.RoomNumber)
            .ToListAsync(cancellationToken);

        var latestMeters = await _context.UtilityMeterRecords
            .AsNoTracking()
            .OrderByDescending(m => m.PeriodYear)
            .ThenByDescending(m => m.PeriodMonth)
            .ToListAsync(cancellationToken);

        var latestByRoom = latestMeters
            .GroupBy(m => m.RoomId)
            .ToDictionary(g => g.Key, g => g.First());

        var items = rooms.Select(r =>
        {
            latestByRoom.TryGetValue(r.Id, out var last);
            return new UtilityTemplateRoomItem
            {
                BuildingCode = r.Building?.Code ?? "A1",
                RoomNumber = r.RoomNumber,
                LastElectricNewIndex = last?.ElectricNewIndex,
                LastWaterNewIndex = last?.WaterNewIndex
            };
        }).ToList();

        var bytes = _workbookReader.GenerateOfficialTemplateXlsx(items, month, year);
        return (bytes, $"Mau-Bang-Dien-Nuoc-KTX-{month:D2}-{year}.xlsx");
    }

    private async Task<UtilityImportPreviewDto> BuildPreviewInternalAsync(
        ParsedUtilityWorkbook parsed,
        int? overridePeriodMonth,
        int? overridePeriodYear,
        DateOnly? todayVietnamOverride,
        CancellationToken ct)
    {
        var todayVn = BillingService.GetVietnamToday(todayVietnamOverride);
        var periodDetected = parsed.DetectedPeriodMonth.HasValue && parsed.DetectedPeriodYear.HasValue;
        var periodMonth = overridePeriodMonth is >= 1 and <= 12
            ? overridePeriodMonth.Value
            : (parsed.DetectedPeriodMonth ?? todayVn.Month);
        var periodYear = overridePeriodYear is >= 2020 and <= 2100
            ? overridePeriodYear.Value
            : (parsed.DetectedPeriodYear ?? todayVn.Year);

        var nextMonthDate = new DateOnly(periodYear, periodMonth, 1).AddMonths(1);
        var suggestedDueDate = new DateOnly(nextMonthDate.Year, nextMonthDate.Month, Math.Min(15, DateTime.DaysInMonth(nextMonthDate.Year, nextMonthDate.Month)));

        // Load DB topology + current occupancies + existing period bills + approved tariffs
        var rooms = await _context.Rooms
            .AsNoTracking()
            .Include(r => r.Building)
            .ToListAsync(ct);

        var activeOccupancies = await _context.RoomAssignments
            .AsNoTracking()
            .Where(a => a.Status == RoomAssignmentStatus.Active)
            .GroupBy(a => a.RoomId)
            .Select(g => new { RoomId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RoomId, x => x.Count, ct);

        var existingBillRoomIds = (await _context.RoomUtilityBills
            .AsNoTracking()
            .Where(b => b.PeriodYear == periodYear && b.PeriodMonth == periodMonth)
            .Select(b => b.RoomId)
            .ToListAsync(ct)).ToHashSet();

        var periodStart = new DateOnly(periodYear, periodMonth, 1);
        var periodEnd = new DateOnly(periodYear, periodMonth, DateTime.DaysInMonth(periodYear, periodMonth));
        var existingTariff = await _context.UtilityTariffs
            .AsNoTracking()
            .Where(t => t.IsApproved && t.EffectiveFrom <= periodStart && (t.EffectiveTo == null || t.EffectiveTo >= periodEnd))
            .OrderByDescending(t => t.EffectiveFrom)
            .FirstOrDefaultAsync(ct);

        // Auto-detect effective unit prices from sheet rows (no manual price entry needed!)
        var detectedElectricPrice = DetectEffectiveElectricUnitPrice(parsed.Rows)
            ?? (existingTariff?.PricingModel == TariffPricingModel.FlatRate ? existingTariff.ElectricRate : 0m);
        var (detectedWaterPrice, detectedWaterSupplyPrice, detectedWaterDrainagePrice) = DetectEffectiveWaterUnitPrices(parsed.Rows);
        var finalWaterPrice = detectedWaterPrice
            ?? (existingTariff?.PricingModel == TariffPricingModel.FlatRate ? existingTariff.WaterRate : 0m);

        var pricingParts = new List<string>();
        if (detectedElectricPrice > 0m)
        {
            var eNote = !string.IsNullOrWhiteSpace(parsed.ElectricHeaderNote) ? $" ({parsed.ElectricHeaderNote})" : "";
            pricingParts.Add($"Điện: {detectedElectricPrice:N0} đ/kWh{eNote}");
        }
        if (finalWaterPrice > 0m)
        {
            if (detectedWaterSupplyPrice.HasValue && detectedWaterDrainagePrice.HasValue && detectedWaterDrainagePrice.Value > 0m)
            {
                pricingParts.Add($"Nước: {finalWaterPrice:N0} đ/m³ (Nước sạch {detectedWaterSupplyPrice.Value:N0} + Thoát nước {detectedWaterDrainagePrice.Value:N0})");
            }
            else
            {
                pricingParts.Add($"Nước: {finalWaterPrice:N0} đ/m³");
            }
        }

        var roomMatcher = new RoomLookupIndex(rooms);
        var duplicateRoomKeys = rooms
            .GroupBy(r => NormalizeRoomKey(r.RoomNumber), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var resolvedRooms = new Room?[parsed.Rows.Count];
        var pass1Claimed = new HashSet<int>();
        var isPdfSource = string.Equals(parsed.SourceFormat, "PDF", StringComparison.OrdinalIgnoreCase);

        // Pass 1: resolve explicit building+room matches and globally unique numeric rooms (e.g. 1..216 -> P1..P216)
        for (var i = 0; i < parsed.Rows.Count; i++)
        {
            var raw = parsed.Rows[i];
            var isBasementLabel = raw.RawRoomLabel.Trim().StartsWith("TH", StringComparison.OrdinalIgnoreCase);
            if (isPdfSource && isBasementLabel)
                continue; // Resolve PDF basement rows in Pass 2 using surrounding numeric rooms' authoritative buildings

            var match = roomMatcher.Resolve(raw.RawBuildingCode, raw.RawRoomLabel, pass1Claimed);
            if (match is not null)
            {
                resolvedRooms[i] = match;
                pass1Claimed.Add(match.Id);
            }
        }

        // Pass 2: resolve remaining rows (especially PDF basement rooms TH / TH bé / TH1 / TH2 where merged building label was vertically centered)
        for (var i = 0; i < parsed.Rows.Count; i++)
        {
            if (resolvedRooms[i] is not null) continue;
            var raw = parsed.Rows[i];

            string? prevBld = null;
            for (var p = i - 1; p >= 0; p--)
            {
                if (resolvedRooms[p]?.Building?.Code is { } code)
                {
                    prevBld = code;
                    break;
                }
            }

            string? nextBld = null;
            for (var n = i + 1; n < parsed.Rows.Count; n++)
            {
                if (resolvedRooms[n]?.Building?.Code is { } code)
                {
                    nextBld = code;
                    break;
                }
            }

            // Try stated building first (if not PDF), then prev building, then next building
            var candidateBuildings = new List<string>();
            if (!isPdfSource && !string.IsNullOrWhiteSpace(raw.RawBuildingCode))
                candidateBuildings.Add(raw.RawBuildingCode);
            if (!string.IsNullOrWhiteSpace(prevBld))
                candidateBuildings.Add(prevBld);
            if (!string.IsNullOrWhiteSpace(nextBld))
                candidateBuildings.Add(nextBld);
            if (isPdfSource && !string.IsNullOrWhiteSpace(raw.RawBuildingCode))
                candidateBuildings.Add(raw.RawBuildingCode);

            Room? match = null;
            foreach (var bld in candidateBuildings.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var candidate = roomMatcher.Resolve(bld, raw.RawRoomLabel, pass1Claimed);
                if (candidate is not null && !pass1Claimed.Contains(candidate.Id))
                {
                    match = candidate;
                    break;
                }
            }

            if (match is null)
                match = roomMatcher.Resolve(raw.RawBuildingCode, raw.RawRoomLabel, pass1Claimed);

            if (match is not null)
            {
                resolvedRooms[i] = match;
                pass1Claimed.Add(match.Id);
            }
        }

        // Pass 3: refine inferred building codes for unmatched PDF rows using surrounding matched DB rooms
        // (e.g. room 111 between A7-P110 and A7-P112 is guaranteed to belong to A7, never A8)
        var effectiveRawBuildings = new string[parsed.Rows.Count];
        for (var i = 0; i < parsed.Rows.Count; i++)
        {
            var raw = parsed.Rows[i];
            effectiveRawBuildings[i] = raw.RawBuildingCode;
            if (resolvedRooms[i] is not null || !isPdfSource) continue;

            if (!IsLikelyStudentDormRoomLabel(raw.RawRoomLabel))
            {
                // Named staff/warden rooms (e.g. "Dung") are standalone and should not inherit an adjacent student building
                effectiveRawBuildings[i] = string.Empty;
                continue;
            }

            Room? prevMatched = null;
            for (var p = i - 1; p >= 0; p--)
            {
                if (resolvedRooms[p] is not null)
                {
                    prevMatched = resolvedRooms[p];
                    break;
                }
            }

            Room? nextMatched = null;
            for (var n = i + 1; n < parsed.Rows.Count; n++)
            {
                if (resolvedRooms[n] is not null)
                {
                    nextMatched = resolvedRooms[n];
                    break;
                }
            }

            var prevBld = prevMatched?.Building?.Code;
            var nextBld = nextMatched?.Building?.Code;
            if (!string.IsNullOrWhiteSpace(prevBld)
                && !string.IsNullOrWhiteSpace(nextBld)
                && prevBld.Equals(nextBld, StringComparison.OrdinalIgnoreCase))
            {
                effectiveRawBuildings[i] = prevBld;
            }
            else if (TryExtractNumericRoom(raw.RawRoomLabel, out var currentNum))
            {
                var prevDist = prevMatched is not null && TryExtractNumericRoom(prevMatched.RoomNumber, out var prevNum)
                    ? Math.Abs(currentNum - prevNum)
                    : int.MaxValue;
                var nextDist = nextMatched is not null && TryExtractNumericRoom(nextMatched.RoomNumber, out var nextNum)
                    ? Math.Abs(nextNum - currentNum)
                    : int.MaxValue;

                if (prevDist <= 10 && prevDist < nextDist && !string.IsNullOrWhiteSpace(prevBld))
                    effectiveRawBuildings[i] = prevBld;
                else if (nextDist <= 10 && nextDist < prevDist && !string.IsNullOrWhiteSpace(nextBld))
                    effectiveRawBuildings[i] = nextBld;
            }
        }

        var claimedRoomIds = new HashSet<int>();
        var previewRows = new List<UtilityImportPreviewRowDto>();
        var warnings = new List<string>(parsed.ParserWarnings);

        if (detectedElectricPrice <= 0m && finalWaterPrice <= 0m)
            warnings.Add("Không tìm thấy đơn giá hoặc thành tiền điện nước trong tệp và chưa có biểu giá phê duyệt cho kỳ này.");

        for (var rowIdx = 0; rowIdx < parsed.Rows.Count; rowIdx++)
        {
            var raw = parsed.Rows[rowIdx];
            var matchedRoom = resolvedRooms[rowIdx];
            var effectiveRawBld = effectiveRawBuildings[rowIdx];

            var eOld = raw.ElectricOldIndex ?? 0;
            var eNew = raw.ElectricNewIndex ?? 0;
            var eCons = raw.ElectricConsumption ?? (eNew - eOld);
            var ePrice = raw.ElectricUnitPrice is > 0m ? raw.ElectricUnitPrice.Value : detectedElectricPrice;

            var wOld = raw.WaterOldIndex ?? 0;
            var wNew = raw.WaterNewIndex ?? 0;
            var wCons = raw.WaterConsumption ?? (wNew - wOld);
            var wPrice = raw.WaterUnitPrice is > 0m ? raw.WaterUnitPrice.Value : finalWaterPrice;

            var eAmount = raw.ElectricAmount.HasValue && raw.ElectricAmount.Value >= 0m
                ? Math.Round(raw.ElectricAmount.Value, 0, MidpointRounding.AwayFromZero)
                : Math.Round(Math.Max(0m, eCons) * ePrice, 0, MidpointRounding.AwayFromZero);

            decimal wSupply = raw.WaterSupplyAmount.HasValue && raw.WaterSupplyAmount.Value >= 0m
                ? Math.Round(raw.WaterSupplyAmount.Value, 0, MidpointRounding.AwayFromZero)
                : (detectedWaterSupplyPrice.HasValue ? Math.Round(Math.Max(0m, wCons) * detectedWaterSupplyPrice.Value, 0, MidpointRounding.AwayFromZero) : 0m);
            decimal wDrain = raw.WaterDrainageAmount.HasValue && raw.WaterDrainageAmount.Value >= 0m
                ? Math.Round(raw.WaterDrainageAmount.Value, 0, MidpointRounding.AwayFromZero)
                : (detectedWaterDrainagePrice.HasValue ? Math.Round(Math.Max(0m, wCons) * detectedWaterDrainagePrice.Value, 0, MidpointRounding.AwayFromZero) : 0m);

            decimal wAmount;
            if (raw.WaterAmount.HasValue && raw.WaterAmount.Value >= 0m)
            {
                wAmount = Math.Round(raw.WaterAmount.Value, 0, MidpointRounding.AwayFromZero);
            }
            else if (wSupply > 0m || wDrain > 0m)
            {
                wAmount = wSupply + wDrain;
            }
            else
            {
                wAmount = Math.Round(Math.Max(0m, wCons) * wPrice, 0, MidpointRounding.AwayFromZero);
            }

            var computedTotal = eAmount + wAmount;
            var notes = new List<string>();
            UtilityImportRowStatus status;

            if (matchedRoom is null)
            {
                status = UtilityImportRowStatus.UnmatchedRoom;
                if (!IsLikelyStudentDormRoomLabel(raw.RawRoomLabel))
                {
                    notes.Add($"Phòng quản sinh / cán bộ ('{raw.RawRoomLabel}') — không thuộc danh sách phát hành hóa đơn sinh viên, hệ thống tự động bỏ qua.");
                }
                else if (!string.IsNullOrWhiteSpace(effectiveRawBld))
                {
                    notes.Add($"Phòng '{raw.RawRoomLabel}' (Tòa {effectiveRawBld}) chưa nằm trong danh sách phòng sinh viên KTX — sẽ tự động bỏ qua.");
                }
                else
                {
                    notes.Add($"Phòng '{raw.RawRoomLabel}' chưa nằm trong danh sách phòng sinh viên KTX — sẽ tự động bỏ qua.");
                }
            }
            else if (!claimedRoomIds.Add(matchedRoom.Id))
            {
                status = UtilityImportRowStatus.Error;
                notes.Add($"Phòng {matchedRoom.Building?.Code}-{matchedRoom.RoomNumber} bị trùng lặp trong cùng tệp tải lên.");
            }
            else if (existingBillRoomIds.Contains(matchedRoom.Id))
            {
                status = UtilityImportRowStatus.AlreadyIssued;
                notes.Add($"Phòng đã phát hành hóa đơn kỳ {periodMonth:D2}/{periodYear} trước đó — sẽ giữ nguyên.");
            }
            else
            {
                var rowErrors = new List<string>();
                if (!raw.ElectricOldIndex.HasValue || !raw.ElectricNewIndex.HasValue)
                    rowErrors.Add("Thiếu chỉ số điện đầu/cuối");
                if (!raw.WaterOldIndex.HasValue || !raw.WaterNewIndex.HasValue)
                    rowErrors.Add("Thiếu chỉ số nước đầu/cuối");
                if (eNew < eOld || eCons < 0m)
                    rowErrors.Add($"Chỉ số/tiêu thụ điện âm ({eOld} → {eNew}, tiêu thụ {eCons})");
                if (wNew < wOld || wCons < 0m)
                    rowErrors.Add($"Chỉ số/tiêu thụ nước âm ({wOld} → {wNew}, tiêu thụ {wCons})");
                if (ePrice <= 0m && eCons > 0m && !raw.ElectricAmount.HasValue)
                    rowErrors.Add("Thiếu đơn giá điện");
                if (wPrice <= 0m && wCons > 0m && !raw.WaterAmount.HasValue)
                    rowErrors.Add("Thiếu đơn giá nước");

                if (raw.TotalAmount.HasValue && Math.Abs(Math.Round(raw.TotalAmount.Value, 0, MidpointRounding.AwayFromZero) - computedTotal) > 5m)
                {
                    notes.Add($"Tổng trên tệp ({raw.TotalAmount.Value:N0} đ) khác tổng cộng Điện+Nước ({computedTotal:N0} đ); hệ thống tính theo Điện+Nước.");
                }

                if (rowErrors.Count > 0)
                {
                    status = UtilityImportRowStatus.Error;
                    notes.AddRange(rowErrors);
                }
                else
                {
                    status = UtilityImportRowStatus.Ready;
                }
            }

            var bCode = matchedRoom?.Building?.Code ?? effectiveRawBld;
            var rNum = matchedRoom?.RoomNumber ?? raw.RawRoomLabel;
            string? sePayMemo = matchedRoom is not null
                ? _sePayService.FormatCanonicalKtxMemo(bCode, rNum, duplicateRoomKeys.Contains(NormalizeRoomKey(rNum)))
                : null;

            previewRows.Add(new UtilityImportPreviewRowDto
            {
                SourceRowNumber = raw.SourceRowNumber,
                RawBuildingCode = effectiveRawBld,
                RawRoomLabel = raw.RawRoomLabel,
                MatchedRoomId = matchedRoom?.Id,
                MatchedBuildingCode = matchedRoom?.Building?.Code,
                MatchedRoomNumber = matchedRoom?.RoomNumber,
                CurrentOccupancy = matchedRoom is not null && activeOccupancies.TryGetValue(matchedRoom.Id, out var occ) ? occ : 0,
                ElectricOldIndex = eOld,
                ElectricNewIndex = eNew,
                ElectricConsumption = eCons,
                ElectricUnitPrice = ePrice,
                ElectricAmount = eAmount,
                WaterOldIndex = wOld,
                WaterNewIndex = wNew,
                WaterConsumption = wCons,
                WaterSupplyAmount = wSupply,
                WaterDrainageAmount = wDrain,
                WaterUnitPrice = wPrice,
                WaterAmount = wAmount,
                TotalAmount = computedTotal,
                SePayCode = sePayMemo,
                Status = status,
                Note = notes.Count > 0 ? string.Join(" · ", notes) : null
            });
        }

        var readyList = previewRows.Where(r => r.Status == UtilityImportRowStatus.Ready).ToList();
        var errorCount = previewRows.Count(r => r.Status == UtilityImportRowStatus.Error);
        var unmatchedCount = previewRows.Count(r => r.Status == UtilityImportRowStatus.UnmatchedRoom);
        var alreadyCount = previewRows.Count(r => r.Status == UtilityImportRowStatus.AlreadyIssued);

        if (unmatchedCount > 0)
            warnings.Add($"Có {unmatchedCount} dòng không thuộc danh sách phát hành hóa đơn sinh viên KTX (phòng quản sinh / cán bộ hoặc phòng chưa có trong sơ đồ SV) sẽ tự động được bỏ qua.");
        if (errorCount > 0)
            warnings.Add($"Có {errorCount} dòng phòng sinh viên bị bất thường chỉ số (ví dụ tiêu thụ âm); vui lòng kiểm tra trước khi xác nhận.");

        return new UtilityImportPreviewDto
        {
            FileName = parsed.FileName,
            SourceFormat = parsed.SourceFormat,
            PeriodMonth = periodMonth,
            PeriodYear = periodYear,
            PeriodDetectedFromFile = periodDetected,
            SuggestedDueDate = suggestedDueDate,
            SuggestedApprovalReference = $"Bảng tổng hợp điện nước KTX T{periodMonth:D2}/{periodYear} ({Path.GetFileName(parsed.FileName)})",
            DetectedElectricUnitPrice = detectedElectricPrice,
            DetectedWaterUnitPrice = finalWaterPrice,
            DetectedWaterSupplyUnitPrice = detectedWaterSupplyPrice,
            DetectedWaterDrainageUnitPrice = detectedWaterDrainagePrice,
            PricingSummaryText = pricingParts.Count > 0 ? string.Join(" · ", pricingParts) : "Chưa nhận diện được đơn giá",
            TotalRows = previewRows.Count,
            ReadyCount = readyList.Count,
            AlreadyIssuedCount = alreadyCount,
            UnmatchedRoomCount = unmatchedCount,
            ErrorCount = errorCount,
            TotalElectricConsumption = readyList.Sum(r => r.ElectricConsumption),
            TotalWaterConsumption = readyList.Sum(r => r.WaterConsumption),
            TotalElectricAmount = readyList.Sum(r => r.ElectricAmount),
            TotalWaterAmount = readyList.Sum(r => r.WaterAmount),
            TotalCollectibleAmount = readyList.Sum(r => r.TotalAmount),
            CanCommit = readyList.Count > 0 && (detectedElectricPrice > 0m || finalWaterPrice > 0m),
            Warnings = warnings,
            Rows = previewRows
        };
    }

    private async Task<UtilityTariff> EnsureApprovedTariffForImportedPeriodAsync(
        int periodYear,
        int periodMonth,
        decimal electricUnitPrice,
        decimal waterUnitPrice,
        string approvalReference,
        int actorUserId,
        string actorName,
        CancellationToken ct)
    {
        var periodStart = new DateOnly(periodYear, periodMonth, 1);
        var periodEnd = new DateOnly(periodYear, periodMonth, DateTime.DaysInMonth(periodYear, periodMonth));

        var overlappingApproved = await _context.UtilityTariffs
            .Where(t => t.IsApproved
                && t.EffectiveFrom <= periodEnd
                && (t.EffectiveTo == null || t.EffectiveTo >= periodStart))
            .OrderByDescending(t => t.EffectiveFrom)
            .ToListAsync(ct);

        // Reuse if an approved flat VAT-included tariff with identical rates already covers this billing period
        var exactMatch = overlappingApproved.FirstOrDefault(t =>
            t.PricingModel == TariffPricingModel.FlatRate
            && t.TaxPolicy == TariffTaxPolicy.VatIncluded
            && t.ElectricRate == electricUnitPrice
            && t.WaterRate == waterUnitPrice
            && t.EffectiveFrom <= periodStart
            && (t.EffectiveTo == null || t.EffectiveTo >= periodEnd));
        if (exactMatch is not null)
            return exactMatch;

        // Close any previous open-ended tariff cleanly right before this billing period to preserve non-overlap invariant
        foreach (var existing in overlappingApproved)
        {
            if (existing.EffectiveFrom < periodStart && (!existing.EffectiveTo.HasValue || existing.EffectiveTo.Value >= periodStart))
            {
                existing.EffectiveTo = periodStart.AddDays(-1);
            }
            else if (existing.EffectiveFrom == periodStart && existing.EffectiveTo == periodEnd)
            {
                // Supersede older same-month imported tariff draft/rate by un-approving it as historical record
                existing.IsApproved = false;
            }
        }

        var now = DateTime.UtcNow;
        var created = new UtilityTariff
        {
            PricingModel = TariffPricingModel.FlatRate,
            TaxPolicy = TariffTaxPolicy.VatIncluded,
            VatRatePercent = 0m,
            ElectricRate = electricUnitPrice,
            WaterRate = waterUnitPrice,
            EffectiveFrom = periodStart,
            EffectiveTo = periodEnd,
            IsApproved = true,
            ApprovalReference = approvalReference.Length > 200 ? approvalReference[..200] : approvalReference,
            ApprovedBy = actorUserId > 0 ? actorUserId : null,
            ApprovedAt = now,
            CreatedBy = string.IsNullOrWhiteSpace(actorName) ? $"Warden#{actorUserId}" : actorName.Trim(),
            CreatedAt = now
        };

        await _context.AddAsync(created, ct);
        return created;
    }

    private static decimal? DetectEffectiveElectricUnitPrice(IReadOnlyList<ParsedUtilitySheetRow> rows)
    {
        var explicitPrices = rows
            .Where(r => r.ElectricUnitPrice is > 0m)
            .Select(r => Math.Round(r.ElectricUnitPrice!.Value, 2, MidpointRounding.AwayFromZero))
            .ToList();
        if (explicitPrices.Count > 0)
            return ModeOrFirst(explicitPrices);

        var derived = new List<decimal>();
        foreach (var r in rows)
        {
            var cons = r.ElectricConsumption ?? ((r.ElectricNewIndex ?? 0) - (r.ElectricOldIndex ?? 0));
            if (cons > 0m && r.ElectricAmount is > 0m)
                derived.Add(Math.Round(r.ElectricAmount.Value / cons, 2, MidpointRounding.AwayFromZero));
        }
        return derived.Count > 0 ? ModeOrFirst(derived) : null;
    }

    private static (decimal? TotalUnitPrice, decimal? SupplyUnitPrice, decimal? DrainageUnitPrice) DetectEffectiveWaterUnitPrices(IReadOnlyList<ParsedUtilitySheetRow> rows)
    {
        var explicitPrices = rows
            .Where(r => r.WaterUnitPrice is > 0m)
            .Select(r => Math.Round(r.WaterUnitPrice!.Value, 2, MidpointRounding.AwayFromZero))
            .ToList();

        var totalDerived = new List<decimal>();
        var supplyDerived = new List<decimal>();
        var drainageDerived = new List<decimal>();

        foreach (var r in rows)
        {
            var cons = r.WaterConsumption ?? ((r.WaterNewIndex ?? 0) - (r.WaterOldIndex ?? 0));
            if (cons <= 0m) continue;

            if (r.WaterSupplyAmount is > 0m)
                supplyDerived.Add(Math.Round(r.WaterSupplyAmount.Value / cons, 2, MidpointRounding.AwayFromZero));
            if (r.WaterDrainageAmount is > 0m)
                drainageDerived.Add(Math.Round(r.WaterDrainageAmount.Value / cons, 2, MidpointRounding.AwayFromZero));

            if (r.WaterAmount is > 0m)
                totalDerived.Add(Math.Round(r.WaterAmount.Value / cons, 2, MidpointRounding.AwayFromZero));
            else if (r.WaterSupplyAmount is > 0m || r.WaterDrainageAmount is > 0m)
                totalDerived.Add(Math.Round(((r.WaterSupplyAmount ?? 0m) + (r.WaterDrainageAmount ?? 0m)) / cons, 2, MidpointRounding.AwayFromZero));
        }

        var supply = supplyDerived.Count > 0 ? ModeOrFirst(supplyDerived) : (decimal?)null;
        var drainage = drainageDerived.Count > 0 ? ModeOrFirst(drainageDerived) : (decimal?)null;
        var total = explicitPrices.Count > 0
            ? ModeOrFirst(explicitPrices)
            : (totalDerived.Count > 0 ? ModeOrFirst(totalDerived) : (supply.HasValue ? supply.Value + (drainage ?? 0m) : (decimal?)null));

        return (total, supply, drainage);
    }

    private static decimal ModeOrFirst(List<decimal> values)
        => values.GroupBy(v => v).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;

    private static string NormalizeRoomKey(string? raw)
        => string.IsNullOrWhiteSpace(raw)
            ? string.Empty
            : new string(raw.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    private static bool IsLikelyStudentDormRoomLabel(string? raw)
    {
        var key = NormalizeRoomKey(raw);
        if (string.IsNullOrEmpty(key)) return false;
        if (key.StartsWith("TH", StringComparison.OrdinalIgnoreCase)) return true;
        return key.Any(char.IsDigit);
    }

    private static bool TryExtractNumericRoom(string? raw, out int number)
    {
        number = 0;
        var key = NormalizeRoomKey(raw);
        if (string.IsNullOrEmpty(key)) return false;
        if (key.StartsWith('P') && key.Length > 1 && key[1..].All(char.IsDigit))
            return int.TryParse(key[1..], NumberStyles.None, CultureInfo.InvariantCulture, out number);
        if (key.All(char.IsDigit))
            return int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out number);
        return false;
    }

    private RoomUtilityBillDto MapBillDto(RoomUtilityBill bill, UtilityMeterRecord meter, Room room, int occupancy)
    {
        var buildingCode = room.Building?.Code ?? string.Empty;
        SePayQrPayload? qr = null;
        if (bill.Status != UtilityBillStatus.Paid && _sePayService.IsKtxConfigured)
        {
            qr = _sePayService.GenerateKtxUtilityQr(buildingCode, room.RoomNumber, bill.TotalAmount, bill.SePayCode);
        }

        return new RoomUtilityBillDto
        {
            Id = bill.Id,
            RoomId = bill.RoomId,
            BuildingCode = buildingCode,
            BuildingName = room.Building?.Name ?? buildingCode,
            RoomNumber = room.RoomNumber,
            CurrentOccupancy = occupancy,
            UtilityMeterRecordId = bill.UtilityMeterRecordId,
            PeriodMonth = bill.PeriodMonth,
            PeriodYear = bill.PeriodYear,
            ElectricOldIndex = meter.ElectricOldIndex,
            ElectricNewIndex = meter.ElectricNewIndex,
            ElectricConsumption = meter.ElectricNewIndex - meter.ElectricOldIndex,
            WaterOldIndex = meter.WaterOldIndex,
            WaterNewIndex = meter.WaterNewIndex,
            WaterConsumption = meter.WaterNewIndex - meter.WaterOldIndex,
            ElectricMeterCode = meter.ElectricMeterCode,
            WaterMeterCode = meter.WaterMeterCode,
            ElectricAmount = bill.ElectricAmount,
            WaterAmount = bill.WaterAmount,
            TotalAmount = bill.TotalAmount,
            TariffBreakdownJson = bill.TariffBreakdownJson,
            SePayCode = bill.SePayCode,
            Status = bill.Status,
            DueDate = bill.DueDate,
            CreatedAt = bill.CreatedAt,
            UpdatedAt = bill.UpdatedAt,
            QrPayload = qr
        };
    }

    /// <summary>
    /// Resolves KTX spreadsheet building/room labels ("1" -> "P1", "TH1" -> "TH1A4", "TH bé" -> "TH", "101" -> "101")
    /// against the authoritative DB room topology.
    /// </summary>
    private sealed class RoomLookupIndex
    {
        private readonly Dictionary<string, List<Room>> _byBuilding;
        private readonly List<Room> _allRooms;

        public RoomLookupIndex(List<Room> rooms)
        {
            _allRooms = rooms;
            _byBuilding = rooms
                .Where(r => r.Building is not null)
                .GroupBy(r => r.Building!.Code.Trim().ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        }

        public Room? Resolve(string rawBuildingCode, string rawRoomLabel, HashSet<int> alreadyClaimedIds)
        {
            var bCode = NormalizeBuilding(rawBuildingCode);
            var candidates = BuildRoomAliases(bCode, rawRoomLabel);
            if (candidates.Count == 0) return null;

            // 1. Primary lookup inside the stated building
            if (!string.IsNullOrWhiteSpace(bCode) && _byBuilding.TryGetValue(bCode, out var bRooms))
            {
                var found = MatchInList(bRooms, candidates, alreadyClaimedIds);
                if (found is not null) return found;
            }

            // 2. Fallback for Excel-exported PDFs where vertically centered building label sits slightly mid-block:
            //    Only match globally if the numeric room code (e.g. "19" -> "P19") identifies a UNIQUE room across all buildings!
            var cleanRoom = NormalizeRoomToken(rawRoomLabel);
            if (cleanRoom.All(char.IsDigit) || (cleanRoom.StartsWith('P') && cleanRoom.Length > 1 && cleanRoom[1..].All(char.IsDigit)))
            {
                var numericDigits = cleanRoom.TrimStart('P');
                var globalMatches = _allRooms
                    .Where(r =>
                    {
                        var norm = NormalizeRoomToken(r.RoomNumber);
                        return norm == numericDigits || norm == $"P{numericDigits}";
                    })
                    .ToList();

                if (globalMatches.Count == 1)
                    return globalMatches[0];
            }

            return null;
        }

        private static Room? MatchInList(List<Room> rooms, List<string> aliases, HashSet<int> alreadyClaimedIds)
        {
            foreach (var alias in aliases)
            {
                var exact = rooms.FirstOrDefault(r =>
                    NormalizeRoomToken(r.RoomNumber).Equals(alias, StringComparison.OrdinalIgnoreCase)
                    && !alreadyClaimedIds.Contains(r.Id));
                if (exact is not null) return exact;
            }

            // If already claimed in same file, return it so caller flags duplicate cleanly
            foreach (var alias in aliases)
            {
                var dup = rooms.FirstOrDefault(r =>
                    NormalizeRoomToken(r.RoomNumber).Equals(alias, StringComparison.OrdinalIgnoreCase));
                if (dup is not null) return dup;
            }

            return null;
        }

        private static List<string> BuildRoomAliases(string buildingCode, string rawRoomLabel)
        {
            var aliases = new List<string>();
            if (string.IsNullOrWhiteSpace(rawRoomLabel)) return aliases;

            var compact = NormalizeRoomToken(rawRoomLabel);
            if (string.IsNullOrWhiteSpace(compact)) return aliases;

            aliases.Add(compact);

            // Numeric room "1" <-> "P1", "P.101" <-> "101"
            if (compact.All(char.IsDigit))
            {
                aliases.Add($"P{compact}");
            }
            else if (compact.StartsWith('P') && compact.Length > 1 && compact[1..].All(char.IsDigit))
            {
                aliases.Add(compact[1..]);
            }

            // KTX Basement room conventions ("TH1" -> "TH1A4", "TH2" -> "TH2A4", "TH" -> "THA5"/"TH BE", "TH bé" -> "TH BE"/"TH")
            if (compact.StartsWith("TH", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(buildingCode))
                    aliases.Add($"{compact}{buildingCode}");

                if (compact is "THBE" or "THNHO")
                {
                    aliases.Add("TH");
                    if (!string.IsNullOrWhiteSpace(buildingCode))
                        aliases.Add($"TH{buildingCode}");
                }
                else if (compact == "TH")
                {
                    aliases.Add("THBE");
                }
                else if (compact == "THTO")
                {
                    aliases.Add("TH");
                }
            }

            return aliases.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string NormalizeBuilding(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var cleaned = RemoveDiacritics(raw).ToUpperInvariant().Replace("TOA", "").Replace("DAY", "").Trim();
            return Regex.Replace(cleaned, @"[^A-Z0-9]", "");
        }

        private static string NormalizeRoomToken(string raw)
        {
            var noDia = RemoveDiacritics(raw).ToUpperInvariant();
            return Regex.Replace(noDia, @"[^A-Z0-9]", "");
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
    }
}
