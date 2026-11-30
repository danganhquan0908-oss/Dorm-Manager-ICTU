using System.Text.RegularExpressions;
using DormFix.Application.DTOs.Parking;
using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Application.Services;

/// <summary>
/// Application service for Monthly Parking System (MPS / US4):
/// vehicle registration and plate-change approvals, normalized plate lookup,
/// approved renewal policy gate, month-count renewal + SePay MPS QR generation,
/// checkout card/chip & cash refund audit, and 3-day pre-expiry email reminders.
/// </summary>
public sealed partial class ParkingService(
    IDormFixDbContext context,
    ISePayService sePayService,
    IParkingExpiryEmailSender? expiryEmailSender = null,
    INotificationDispatcher? notifications = null)
{
    private readonly IDormFixDbContext _context = context;
    private readonly ISePayService _sePayService = sePayService;
    private readonly IParkingExpiryEmailSender? _expiryEmailSender = expiryEmailSender;
    private readonly INotificationDispatcher? _notifications = notifications;

    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    [GeneratedRegex(@"[^A-Za-z0-9]", RegexOptions.CultureInvariant)]
    private static partial Regex NonAlphanumericRegex();

    public static DateOnly GetVietnamToday()
        => DateOnly.FromDateTime(DateTime.UtcNow.Add(VietnamOffset));

    /// <summary>
    /// Normalizes a vehicle license plate to uppercase alphanumeric characters without spaces, dots, or hyphens (FR-015).
    /// </summary>
    public static string NormalizeLicensePlate(string? rawPlate)
    {
        if (string.IsNullOrWhiteSpace(rawPlate))
            throw new ArgumentException("Biển số xe không được để trống.", nameof(rawPlate));

        var normalized = NonAlphanumericRegex().Replace(rawPlate.Trim(), string.Empty).ToUpperInvariant();
        if (normalized.Length is < 5 or > 20)
            throw new ArgumentException("Biển số xe sau khi chuẩn hóa phải dài từ 5 đến 20 ký tự chữ/số (ví dụ: 29M1-888.88).", nameof(rawPlate));

        return normalized;
    }

    /// <summary>
    /// Extends an anchor date by a positive number of calendar months using the Warden/MPS-approved month-end rule (FR-015, T058).
    /// </summary>
    public static DateOnly CalculateExtendedEndDate(DateOnly anchorDate, int months, MonthEndDateRule rule)
    {
        if (months <= 0)
            throw new ArgumentOutOfRangeException(nameof(months), "Số tháng gia hạn phải là số nguyên dương.");

        var totalMonths = (anchorDate.Year * 12) + (anchorDate.Month - 1) + months;
        var targetYear = totalMonths / 12;
        var targetMonth = (totalMonths % 12) + 1;
        if (targetYear is < 1 or > 9999)
            throw new OverflowException("Ngày hết hạn sau khi cộng tháng vượt quá giới hạn hợp lệ.");

        var daysInTargetMonth = DateTime.DaysInMonth(targetYear, targetMonth);
        if (anchorDate.Day <= daysInTargetMonth)
            return new DateOnly(targetYear, targetMonth, anchorDate.Day);

        return rule switch
        {
            MonthEndDateRule.ClampToEndOfTargetMonth => new DateOnly(targetYear, targetMonth, daysInTargetMonth),
            MonthEndDateRule.RolloverToFirstOfNextMonth => new DateOnly(targetYear, targetMonth, 1).AddMonths(1),
            _ => throw new ArgumentOutOfRangeException(nameof(rule), "Quy tắc tính ngày cuối tháng không hợp lệ.")
        };
    }

    public static string ResolveEffectiveContractStatus(ParkingContract contract, DateOnly todayVn)
    {
        if (string.Equals(contract.Status, ParkingContractStatuses.CheckoutPendingRefund, StringComparison.OrdinalIgnoreCase))
            return ParkingContractStatuses.CheckoutPendingRefund;
        if (string.Equals(contract.Status, ParkingContractStatuses.Refunded, StringComparison.OrdinalIgnoreCase))
            return ParkingContractStatuses.Refunded;

        return contract.EndDate < todayVn
            ? ParkingContractStatuses.Expired
            : ParkingContractStatuses.Active;
    }

    public async Task<ParkingRenewalPolicyDto?> GetLatestPolicyAsync(CancellationToken cancellationToken = default)
    {
        var policy = await _context.ParkingRenewalPolicies
            .AsNoTracking()
            .OrderByDescending(p => p.IsApproved)
            .ThenByDescending(p => p.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return policy is null ? null : MapPolicyToDto(policy);
    }

    public async Task<ParkingRenewalPolicy?> GetApprovedPolicyEntityAsync(CancellationToken cancellationToken = default)
    {
        return await _context.ParkingRenewalPolicies
            .AsNoTracking()
            .Where(p => p.IsApproved && p.MaxRenewalMonths > 0 && p.ApprovalReference != null && p.ApprovalReference != "")
            .OrderByDescending(p => p.ApprovedAt ?? p.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<ParkingRenewalPolicyDto> UpsertRenewalPolicyAsync(
        UpsertParkingRenewalPolicyRequest request,
        int actorUserId,
        string actorName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MaxRenewalMonths is <= 0 or > 60)
            throw new ArgumentOutOfRangeException(nameof(request.MaxRenewalMonths), "Số tháng gia hạn tối đa phải nằm trong khoảng 1 đến 60 tháng.");
        if (!Enum.IsDefined(request.MonthEndRule))
            throw new ArgumentException("Quy tắc tính ngày cuối tháng không hợp lệ.");
        if (request.DefaultMonthlyFee < 0)
            throw new ArgumentOutOfRangeException(nameof(request.DefaultMonthlyFee), "Mức phí tháng tham chiếu không được âm.");
        if (request.IsApproved && string.IsNullOrWhiteSpace(request.ApprovalReference))
            throw new ArgumentException("Cần nhập số văn bản hoặc căn cứ phê duyệt khi kích hoạt chính sách gia hạn MPS.");

        var nowUtc = DateTime.UtcNow;
        var entity = new ParkingRenewalPolicy
        {
            MaxRenewalMonths = request.MaxRenewalMonths,
            MonthEndRule = request.MonthEndRule,
            DefaultMonthlyFee = decimal.Round(request.DefaultMonthlyFee, 2, MidpointRounding.AwayFromZero),
            IsApproved = request.IsApproved,
            ApprovalReference = string.IsNullOrWhiteSpace(request.ApprovalReference) ? null : request.ApprovalReference.Trim(),
            ApprovedBy = request.IsApproved && actorUserId > 0 ? actorUserId : null,
            ApprovedAt = request.IsApproved ? nowUtc : null,
            UpdatedBy = string.IsNullOrWhiteSpace(actorName) ? $"User#{actorUserId}" : actorName.Trim(),
            UpdatedAt = nowUtc
        };

        await _context.AddAsync(entity, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        return MapPolicyToDto(entity);
    }

    public async Task<StudentParkingOverviewDto> GetStudentOverviewAsync(
        string studentCode,
        DateOnly? todayVn = null,
        CancellationToken cancellationToken = default)
    {
        var code = studentCode.Trim();
        var today = todayVn ?? GetVietnamToday();

        var student = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Role == UserRole.Student && u.StudentCode == code, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy hồ sơ sinh viên.");

        var activeAssignment = await _context.RoomAssignments
            .AsNoTracking()
            .Include(a => a.Room).ThenInclude(r => r!.Building)
            .FirstOrDefaultAsync(a => a.StudentMssv == code && a.Status == RoomAssignmentStatus.Active, cancellationToken);

        var vehicles = await _context.Vehicles
            .AsNoTracking()
            .Where(v => v.StudentMssv == code)
            .OrderByDescending(v => v.Id)
            .ToListAsync(cancellationToken);

        var contracts = await _context.ParkingContracts
            .AsNoTracking()
            .Include(c => c.Vehicle)
            .Include(c => c.RenewalRequests).ThenInclude(r => r.PaymentTransaction)
            .Where(c => c.StudentMssv == code)
            .OrderByDescending(c => c.Id)
            .ToListAsync(cancellationToken);

        var changeRequests = await _context.VehicleChangeRequests
            .AsNoTracking()
            .Include(r => r.Reviewer)
            .Where(r => r.StudentMssv == code)
            .OrderByDescending(r => r.SubmittedAt)
            .ToListAsync(cancellationToken);

        var approvedPolicy = await GetApprovedPolicyEntityAsync(cancellationToken);

        var contractDtos = contracts
            .Select(c => MapContractToDto(c, student, activeAssignment, today, includeQrForPending: true))
            .ToList();

        var renewalHistory = contracts
            .SelectMany(c => c.RenewalRequests.Select(r => MapRenewalToDto(r, c, includeQr: r.Status == ParkingRenewalStatus.PendingPayment)))
            .OrderByDescending(r => r.CreatedAt)
            .ToList();

        return new StudentParkingOverviewDto
        {
            StudentMssv = student.StudentCode,
            StudentFullName = student.FullName,
            BuildingCode = activeAssignment?.Room?.Building?.Code,
            RoomNumber = activeAssignment?.Room?.RoomNumber,
            IsMpsPaymentConfigured = _sePayService.IsMpsConfigured,
            ApprovedPolicy = approvedPolicy is null ? null : MapPolicyToDto(approvedPolicy),
            Vehicles = vehicles.Select(MapVehicleToDto).ToList(),
            Contracts = contractDtos,
            ChangeRequests = changeRequests.Select(r => MapChangeRequestToDto(r, student, activeAssignment)).ToList(),
            RenewalHistory = renewalHistory
        };
    }

    public async Task<VehicleChangeRequestDto> SubmitVehicleRegistrationAsync(
        string studentCode,
        string rawLicensePlate,
        string vehicleType,
        string registrationImageUrl,
        string? storageKey = null,
        string? mediaType = null,
        CancellationToken cancellationToken = default)
    {
        var code = studentCode.Trim();
        var normalizedPlate = NormalizeLicensePlate(rawLicensePlate);
        var cleanType = (vehicleType ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanType) || cleanType.Length > 50)
            throw new ArgumentException("Loại xe là bắt buộc và không vượt quá 50 ký tự.");
        if (string.IsNullOrWhiteSpace(registrationImageUrl))
            throw new ArgumentException("Bắt buộc đính kèm ảnh giấy tờ đăng ký xe (cà-vẹt).");

        VehicleChangeRequestDto? createdDto = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var student = await _context.Users.FirstOrDefaultAsync(
                u => u.Role == UserRole.Student && u.StudentCode == code, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy hồ sơ sinh viên.");
            if (student.Status != UserStatus.Active)
                throw new InvalidOperationException("Chỉ sinh viên nội trú đang hoạt động mới được đăng ký xe.");

            var plateExists = await _context.Vehicles.AnyAsync(v => v.LicensePlate == normalizedPlate, ct);
            if (plateExists)
                throw new InvalidOperationException($"Biển số xe {normalizedPlate} đã tồn tại trong hệ thống.");

            var pendingSamePlate = await _context.VehicleChangeRequests.AnyAsync(
                r => r.Status == VehicleChangeRequestStatus.Pending && r.ProposedLicensePlate == normalizedPlate, ct);
            if (pendingSamePlate)
                throw new InvalidOperationException($"Biển số xe {normalizedPlate} đang có yêu cầu chờ duyệt.");

            var vehicle = new Vehicle
            {
                StudentMssv = code,
                LicensePlate = normalizedPlate,
                VehicleType = cleanType,
                RegistrationImageUrl = registrationImageUrl.Trim(),
                Status = (int)VehicleStatus.PendingChange
            };
            await _context.AddAsync(vehicle, ct);
            await _context.SaveChangesAsync(ct);

            var requestId = Guid.NewGuid();
            var finalImageUrl = !string.IsNullOrWhiteSpace(storageKey)
                ? $"/api/parking/evidence/{requestId}"
                : registrationImageUrl.Trim();
            vehicle.RegistrationImageUrl = finalImageUrl;
            _context.Update(vehicle);

            var changeRequest = new VehicleChangeRequest
            {
                Id = requestId,
                VehicleId = vehicle.Id,
                Vehicle = vehicle,
                StudentMssv = code,
                RequestType = VehicleChangeRequestType.Registration,
                PreviousLicensePlate = null,
                ProposedLicensePlate = normalizedPlate,
                ProposedVehicleType = cleanType,
                RegistrationImageUrl = finalImageUrl,
                StorageKey = storageKey,
                MediaType = mediaType,
                Status = VehicleChangeRequestStatus.Pending,
                SubmittedAt = DateTime.UtcNow
            };
            await _context.AddAsync(changeRequest, ct);

            var assignment = await _context.RoomAssignments
                .AsNoTracking()
                .Include(a => a.Room).ThenInclude(r => r!.Building)
                .FirstOrDefaultAsync(a => a.StudentMssv == code && a.Status == RoomAssignmentStatus.Active, ct);

            createdDto = MapChangeRequestToDto(changeRequest, student, assignment);
        }, cancellationToken);

        if (createdDto is not null && _notifications is not null)
        {
            await _notifications.DispatchVehicleChangeSubmittedAsync(createdDto, cancellationToken);
        }

        return createdDto!;
    }

    public async Task<VehicleChangeRequestDto> SubmitPlateChangeAsync(
        string studentCode,
        int vehicleId,
        string rawProposedPlate,
        string? proposedVehicleType,
        string registrationImageUrl,
        string? storageKey = null,
        string? mediaType = null,
        CancellationToken cancellationToken = default)
    {
        var code = studentCode.Trim();
        var normalizedPlate = NormalizeLicensePlate(rawProposedPlate);
        var cleanType = string.IsNullOrWhiteSpace(proposedVehicleType) ? null : proposedVehicleType.Trim();
        if (cleanType is { Length: > 50 })
            throw new ArgumentException("Loại xe đề xuất không vượt quá 50 ký tự.");
        if (string.IsNullOrWhiteSpace(registrationImageUrl))
            throw new ArgumentException("Bắt buộc đính kèm ảnh giấy tờ đăng ký xe (cà-vẹt) khi đổi biển số.");

        VehicleChangeRequestDto? createdDto = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var student = await _context.Users.FirstOrDefaultAsync(
                u => u.Role == UserRole.Student && u.StudentCode == code, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy hồ sơ sinh viên.");
            if (student.Status != UserStatus.Active)
                throw new InvalidOperationException("Chỉ sinh viên nội trú đang hoạt động mới được gửi yêu cầu đổi biển số.");

            var vehicle = await _context.Vehicles
                .Include(v => v.Contracts)
                .FirstOrDefaultAsync(v => v.Id == vehicleId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy phương tiện đăng ký.");

            if (!string.Equals(vehicle.StudentMssv, code, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Sinh viên chỉ được phép gửi yêu cầu đổi biển số cho xe của chính mình.");

            if (vehicle.Contracts.Any(c =>
                string.Equals(c.Status, ParkingContractStatuses.CheckoutPendingRefund, StringComparison.OrdinalIgnoreCase)
                || string.Equals(c.Status, ParkingContractStatuses.Refunded, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Hợp đồng gửi xe đang chờ hoàn cọc hoặc đã kết thúc, không thể đổi biển số.");
            }

            if (string.Equals(vehicle.LicensePlate, normalizedPlate, StringComparison.OrdinalIgnoreCase)
                && (cleanType is null || string.Equals(vehicle.VehicleType, cleanType, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Biển số mới trùng với biển số hiện tại của xe.");
            }

            var hasPendingForVehicle = await _context.VehicleChangeRequests.AnyAsync(
                r => r.VehicleId == vehicle.Id && r.Status == VehicleChangeRequestStatus.Pending, ct);
            if (hasPendingForVehicle)
                throw new InvalidOperationException("Xe này đang có một yêu cầu đổi thông tin chờ Nhà xe phê duyệt.");

            var plateUsedByOther = await _context.Vehicles.AnyAsync(
                v => v.Id != vehicle.Id && v.LicensePlate == normalizedPlate, ct);
            if (plateUsedByOther)
                throw new InvalidOperationException($"Biển số xe {normalizedPlate} đã được đăng ký cho phương tiện khác.");

            var pendingSamePlate = await _context.VehicleChangeRequests.AnyAsync(
                r => r.Status == VehicleChangeRequestStatus.Pending && r.ProposedLicensePlate == normalizedPlate, ct);
            if (pendingSamePlate)
                throw new InvalidOperationException($"Biển số xe {normalizedPlate} đang chờ phê duyệt trong một yêu cầu khác.");

            var requestId = Guid.NewGuid();
            var finalImageUrl = !string.IsNullOrWhiteSpace(storageKey)
                ? $"/api/parking/evidence/{requestId}"
                : registrationImageUrl.Trim();

            vehicle.Status = (int)VehicleStatus.PendingChange;
            _context.Update(vehicle);

            var changeRequest = new VehicleChangeRequest
            {
                Id = requestId,
                VehicleId = vehicle.Id,
                Vehicle = vehicle,
                StudentMssv = code,
                RequestType = VehicleChangeRequestType.PlateChange,
                PreviousLicensePlate = vehicle.LicensePlate,
                ProposedLicensePlate = normalizedPlate,
                ProposedVehicleType = cleanType ?? vehicle.VehicleType,
                RegistrationImageUrl = finalImageUrl,
                StorageKey = storageKey,
                MediaType = mediaType,
                Status = VehicleChangeRequestStatus.Pending,
                SubmittedAt = DateTime.UtcNow
            };
            await _context.AddAsync(changeRequest, ct);

            var assignment = await _context.RoomAssignments
                .AsNoTracking()
                .Include(a => a.Room).ThenInclude(r => r!.Building)
                .FirstOrDefaultAsync(a => a.StudentMssv == code && a.Status == RoomAssignmentStatus.Active, ct);

            createdDto = MapChangeRequestToDto(changeRequest, student, assignment);
        }, cancellationToken);

        if (createdDto is not null && _notifications is not null)
        {
            await _notifications.DispatchVehicleChangeSubmittedAsync(createdDto, cancellationToken);
        }

        return createdDto!;
    }

    public async Task<IReadOnlyList<VehicleChangeRequestDto>> GetChangeRequestsAsync(
        VehicleChangeRequestStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var query = _context.VehicleChangeRequests
            .AsNoTracking()
            .Include(r => r.Reviewer)
            .AsQueryable();

        if (status.HasValue)
            query = query.Where(r => r.Status == status.Value);

        var items = await query
            .OrderBy(r => r.Status)
            .ThenByDescending(r => r.SubmittedAt)
            .ToListAsync(cancellationToken);

        var codes = items.Select(i => i.StudentMssv).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var usersByCode = (await _context.Users.AsNoTracking()
            .Where(u => codes.Contains(u.StudentCode))
            .ToListAsync(cancellationToken))
            .ToDictionary(u => u.StudentCode, StringComparer.OrdinalIgnoreCase);

        var assignmentsByCode = (await _context.RoomAssignments.AsNoTracking()
            .Include(a => a.Room).ThenInclude(r => r!.Building)
            .Where(a => codes.Contains(a.StudentMssv) && a.Status == RoomAssignmentStatus.Active)
            .ToListAsync(cancellationToken))
            .GroupBy(a => a.StudentMssv, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        return items.Select(item =>
        {
            usersByCode.TryGetValue(item.StudentMssv, out var student);
            assignmentsByCode.TryGetValue(item.StudentMssv, out var assignment);
            return MapChangeRequestToDto(item, student, assignment);
        }).ToList();
    }

    public async Task<VehicleChangeRequestDto> ReviewChangeRequestAsync(
        Guid requestId,
        ReviewVehicleChangeRequest request,
        int actorUserId,
        DateOnly? todayVn = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Approve && string.IsNullOrWhiteSpace(request.ReviewNote))
            throw new ArgumentException("Bắt buộc nhập lý do khi từ chối yêu cầu đăng ký/đổi biển số xe.");

        var today = todayVn ?? GetVietnamToday();
        VehicleChangeRequestDto? reviewedDto = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var changeRequest = await _context.VehicleChangeRequests
                .Include(r => r.Vehicle).ThenInclude(v => v!.Contracts)
                .FirstOrDefaultAsync(r => r.Id == requestId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy yêu cầu đăng ký/đổi biển số xe.");

            if (changeRequest.Status != VehicleChangeRequestStatus.Pending)
                throw new InvalidOperationException("Yêu cầu này đã được xử lý trước đó.");

            var vehicle = changeRequest.Vehicle
                ?? throw new InvalidOperationException("Không tìm thấy phương tiện gắn với yêu cầu.");

            var nowUtc = DateTime.UtcNow;
            var actor = actorUserId > 0
                ? await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == actorUserId, ct)
                : null;

            changeRequest.ReviewedBy = actorUserId > 0 ? actorUserId : null;
            changeRequest.ReviewedAt = nowUtc;
            changeRequest.ReviewNote = string.IsNullOrWhiteSpace(request.ReviewNote) ? null : request.ReviewNote.Trim();

            if (request.Approve)
            {
                var duplicatePlate = await _context.Vehicles.AnyAsync(
                    v => v.Id != vehicle.Id && v.LicensePlate == changeRequest.ProposedLicensePlate, ct);
                if (duplicatePlate)
                    throw new InvalidOperationException($"Không thể duyệt: biển số {changeRequest.ProposedLicensePlate} đã thuộc phương tiện khác.");

                vehicle.LicensePlate = changeRequest.ProposedLicensePlate;
                if (!string.IsNullOrWhiteSpace(changeRequest.ProposedVehicleType))
                    vehicle.VehicleType = changeRequest.ProposedVehicleType.Trim();
                vehicle.RegistrationImageUrl = changeRequest.RegistrationImageUrl;
                vehicle.Status = (int)VehicleStatus.Approved;
                _context.Update(vehicle);

                var canonicalMemo = _sePayService.FormatCanonicalMpsMemo(vehicle.LicensePlate);
                foreach (var contract in vehicle.Contracts.Where(c =>
                    !string.Equals(c.Status, ParkingContractStatuses.Refunded, StringComparison.OrdinalIgnoreCase)))
                {
                    contract.SePayCode = canonicalMemo;
                    _context.Update(contract);
                }

                // Update any still-pending renewal requests to keep memo consistent with approved plate
                var contractIds = vehicle.Contracts.Select(c => c.Id).ToList();
                if (contractIds.Count > 0)
                {
                    var pendingRenewals = await _context.ParkingRenewalRequests
                        .Where(r => contractIds.Contains(r.ParkingContractId) && r.Status == ParkingRenewalStatus.PendingPayment)
                        .ToListAsync(ct);
                    foreach (var pendingRenewal in pendingRenewals)
                    {
                        pendingRenewal.SePayCode = canonicalMemo;
                        _context.Update(pendingRenewal);
                    }
                }

                // If approving initial vehicle registration and fee is provided, optionally open initial contract
                if (changeRequest.RequestType == VehicleChangeRequestType.Registration
                    && vehicle.Contracts.Count == 0
                    && request.InitialMonthlyFee is > 0)
                {
                    var endDate = request.InitialEndDate ?? today.AddMonths(1);
                    if (endDate < today)
                        throw new ArgumentException("Ngày hết hạn hợp đồng khởi tạo không được nhỏ hơn ngày hiện tại.");

                    await _context.AddAsync(new ParkingContract
                    {
                        VehicleId = vehicle.Id,
                        StudentMssv = vehicle.StudentMssv,
                        StartDate = today,
                        EndDate = endDate,
                        MonthlyFee = decimal.Round(request.InitialMonthlyFee.Value, 2, MidpointRounding.AwayFromZero),
                        SePayCode = canonicalMemo,
                        Status = ParkingContractStatuses.Active
                    }, ct);
                }

                changeRequest.Status = VehicleChangeRequestStatus.Approved;
            }
            else
            {
                changeRequest.Status = VehicleChangeRequestStatus.Rejected;
                vehicle.Status = changeRequest.RequestType == VehicleChangeRequestType.Registration
                    ? (int)VehicleStatus.Rejected
                    : (int)VehicleStatus.Approved;
                _context.Update(vehicle);
            }

            _context.Update(changeRequest);

            var student = await _context.Users.AsNoTracking()
                .FirstOrDefaultAsync(u => u.StudentCode == changeRequest.StudentMssv, ct);
            var assignment = await _context.RoomAssignments.AsNoTracking()
                .Include(a => a.Room).ThenInclude(r => r!.Building)
                .FirstOrDefaultAsync(a => a.StudentMssv == changeRequest.StudentMssv && a.Status == RoomAssignmentStatus.Active, ct);

            changeRequest.Reviewer = actor;
            reviewedDto = MapChangeRequestToDto(changeRequest, student, assignment);
        }, cancellationToken);

        if (reviewedDto is not null && _notifications is not null)
        {
            await _notifications.DispatchVehicleChangeReviewedAsync(reviewedDto, cancellationToken);
        }

        return reviewedDto!;
    }

    public async Task<IReadOnlyList<VehicleLookupDto>> LookupByPlateAsync(
        string query,
        DateOnly? todayVn = null,
        CancellationToken cancellationToken = default)
    {
        var today = todayVn ?? GetVietnamToday();
        var cleaned = string.IsNullOrWhiteSpace(query)
            ? string.Empty
            : NonAlphanumericRegex().Replace(query.Trim(), string.Empty).ToUpperInvariant();

        if (string.IsNullOrWhiteSpace(cleaned))
            return [];

        var vehicles = await _context.Vehicles
            .AsNoTracking()
            .Include(v => v.Contracts)
            .Include(v => v.ChangeRequests).ThenInclude(r => r.Reviewer)
            .Where(v => v.LicensePlate.Contains(cleaned) || v.StudentMssv.Contains(cleaned))
            .OrderBy(v => v.LicensePlate)
            .Take(50)
            .ToListAsync(cancellationToken);

        if (vehicles.Count == 0)
            return [];

        var codes = vehicles.Select(v => v.StudentMssv).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var studentsByCode = (await _context.Users.AsNoTracking()
            .Where(u => codes.Contains(u.StudentCode))
            .ToListAsync(cancellationToken))
            .ToDictionary(u => u.StudentCode, StringComparer.OrdinalIgnoreCase);

        var assignmentsByCode = (await _context.RoomAssignments.AsNoTracking()
            .Include(a => a.Room).ThenInclude(r => r!.Building)
            .Where(a => codes.Contains(a.StudentMssv) && a.Status == RoomAssignmentStatus.Active)
            .ToListAsync(cancellationToken))
            .GroupBy(a => a.StudentMssv, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        return vehicles.Select(v =>
        {
            studentsByCode.TryGetValue(v.StudentMssv, out var student);
            assignmentsByCode.TryGetValue(v.StudentMssv, out var assignment);
            var primaryContract = v.Contracts.OrderByDescending(c => c.Id).FirstOrDefault();

            return new VehicleLookupDto
            {
                VehicleId = v.Id,
                LicensePlate = v.LicensePlate,
                VehicleType = v.VehicleType,
                VehicleStatus = (VehicleStatus)v.Status,
                RegistrationImageUrl = v.RegistrationImageUrl,
                StudentMssv = v.StudentMssv,
                StudentFullName = student?.FullName ?? "Không rõ",
                StudentPhone = student?.Phone,
                StudentEmail = student?.Email,
                ResidencyStatus = student?.Status.ToString() ?? "Unknown",
                BuildingCode = assignment?.Room?.Building?.Code,
                RoomNumber = assignment?.Room?.RoomNumber,
                ActiveContract = primaryContract is null ? null : new ParkingContractSummaryDto
                {
                    ContractId = primaryContract.Id,
                    StartDate = primaryContract.StartDate,
                    EndDate = primaryContract.EndDate,
                    MonthlyFee = primaryContract.MonthlyFee,
                    SePayCode = primaryContract.SePayCode,
                    EffectiveStatus = ResolveEffectiveContractStatus(primaryContract, today),
                    IsValidPass = ResolveEffectiveContractStatus(primaryContract, today) == ParkingContractStatuses.Active
                        && v.Status != (int)VehicleStatus.Rejected,
                    CardChipReturned = primaryContract.CardChipReturned,
                    CardChipReturnedAt = primaryContract.CardChipReturnedAt,
                    RefundAmount = primaryContract.RefundAmount,
                    RefundedAt = primaryContract.RefundedAt
                },
                RecentChangeRequests = v.ChangeRequests
                    .OrderByDescending(r => r.SubmittedAt)
                    .Take(5)
                    .Select(r => MapChangeRequestToDto(r, student, assignment))
                    .ToList()
            };
        }).ToList();
    }

    public async Task<IReadOnlyList<ParkingContractDto>> GetContractsAsync(
        string? statusFilter = null,
        string? searchQuery = null,
        DateOnly? todayVn = null,
        CancellationToken cancellationToken = default)
    {
        var today = todayVn ?? GetVietnamToday();
        var contracts = await _context.ParkingContracts
            .AsNoTracking()
            .Include(c => c.Vehicle)
            .Include(c => c.RenewalRequests).ThenInclude(r => r.PaymentTransaction)
            .OrderByDescending(c => c.Id)
            .ToListAsync(cancellationToken);

        var codes = contracts.Select(c => c.StudentMssv).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var studentsByCode = (await _context.Users.AsNoTracking()
            .Where(u => codes.Contains(u.StudentCode))
            .ToListAsync(cancellationToken))
            .ToDictionary(u => u.StudentCode, StringComparer.OrdinalIgnoreCase);

        var assignmentsByCode = (await _context.RoomAssignments.AsNoTracking()
            .Include(a => a.Room).ThenInclude(r => r!.Building)
            .Where(a => codes.Contains(a.StudentMssv) && a.Status == RoomAssignmentStatus.Active)
            .ToListAsync(cancellationToken))
            .GroupBy(a => a.StudentMssv, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var dtos = contracts.Select(c =>
        {
            studentsByCode.TryGetValue(c.StudentMssv, out var student);
            assignmentsByCode.TryGetValue(c.StudentMssv, out var assignment);
            return MapContractToDto(c, student, assignment, today, includeQrForPending: false);
        });

        if (!string.IsNullOrWhiteSpace(statusFilter) && !string.Equals(statusFilter, "all", StringComparison.OrdinalIgnoreCase))
        {
            dtos = dtos.Where(d => string.Equals(d.EffectiveStatus, statusFilter.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var raw = searchQuery.Trim();
            var normalized = NonAlphanumericRegex().Replace(raw, string.Empty).ToUpperInvariant();
            dtos = dtos.Where(d =>
                d.LicensePlate.Contains(normalized, StringComparison.OrdinalIgnoreCase)
                || d.StudentMssv.Contains(raw, StringComparison.OrdinalIgnoreCase)
                || d.StudentFullName.Contains(raw, StringComparison.OrdinalIgnoreCase));
        }

        return dtos.ToList();
    }

    public async Task<ParkingContractDto> CreateContractAsync(
        CreateParkingContractRequest request,
        int actorUserId,
        DateOnly? todayVn = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MonthlyFee <= 0)
            throw new ArgumentOutOfRangeException(nameof(request.MonthlyFee), "Phí gửi xe tháng phải lớn hơn 0.");
        if (request.EndDate < request.StartDate)
            throw new ArgumentException("Ngày hết hạn hợp đồng phải lớn hơn hoặc bằng ngày bắt đầu.");

        var today = todayVn ?? GetVietnamToday();
        ParkingContractDto? created = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var vehicle = await _context.Vehicles
                .Include(v => v.Contracts)
                .FirstOrDefaultAsync(v => v.Id == request.VehicleId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy xe để mở hợp đồng.");

            if (vehicle.Status == (int)VehicleStatus.Rejected)
                throw new InvalidOperationException("Không thể tạo hợp đồng cho phương tiện đã bị từ chối.");

            var student = await _context.Users.AsNoTracking()
                .FirstOrDefaultAsync(u => u.Role == UserRole.Student && u.StudentCode == vehicle.StudentMssv, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy sinh viên chủ xe.");
            if (student.Status != UserStatus.Active)
                throw new InvalidOperationException("Sinh viên chủ xe không còn ở trạng thái cư trú Active.");

            if (vehicle.Contracts.Any(c =>
                string.Equals(c.Status, ParkingContractStatuses.Active, StringComparison.OrdinalIgnoreCase)
                || string.Equals(c.Status, ParkingContractStatuses.CheckoutPendingRefund, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Phương tiện này đã có hợp đồng gửi xe đang hoạt động hoặc chờ hoàn cọc.");
            }

            var contract = new ParkingContract
            {
                VehicleId = vehicle.Id,
                Vehicle = vehicle,
                StudentMssv = vehicle.StudentMssv,
                StartDate = request.StartDate,
                EndDate = request.EndDate,
                MonthlyFee = decimal.Round(request.MonthlyFee, 2, MidpointRounding.AwayFromZero),
                SePayCode = _sePayService.FormatCanonicalMpsMemo(vehicle.LicensePlate),
                Status = ParkingContractStatuses.Active
            };
            await _context.AddAsync(contract, ct);
            await _context.SaveChangesAsync(ct);

            var assignment = await _context.RoomAssignments.AsNoTracking()
                .Include(a => a.Room).ThenInclude(r => r!.Building)
                .FirstOrDefaultAsync(a => a.StudentMssv == student.StudentCode && a.Status == RoomAssignmentStatus.Active, ct);

            created = MapContractToDto(contract, student, assignment, today, includeQrForPending: false);
        }, cancellationToken);

        return created!;
    }

    /// <summary>
    /// Persists a positive month-count renewal request and expected amount BEFORE creating the MPS-only SePay VietQR payload (FR-015, T058).
    /// Blocked until Warden/MPS approves a ParkingRenewalPolicy.
    /// </summary>
    public async Task<ParkingRenewalRequestDto> CreateRenewalRequestAsync(
        string studentCode,
        int contractId,
        CreateParkingRenewalRequest request,
        DateOnly? todayVn = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Months <= 0)
            throw new ArgumentOutOfRangeException(nameof(request.Months), "Số tháng gia hạn phải là số nguyên dương.");

        var code = studentCode.Trim();
        ParkingRenewalRequest? persistedRenewal = null;
        ParkingContract? persistedContract = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var policy = await GetApprovedPolicyEntityAsync(ct);
            if (policy is null)
            {
                throw new InvalidOperationException(
                    "Chưa có chính sách gia hạn gửi xe (số tháng tối đa và quy tắc cộng ngày cuối tháng) được Quản sinh/Nhà xe phê duyệt. Không thể tạo yêu cầu gia hạn hoặc mã VietQR.");
            }

            if (request.Months > policy.MaxRenewalMonths)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(request.Months),
                    $"Số tháng gia hạn vượt quá giới hạn tối đa đã phê duyệt ({policy.MaxRenewalMonths} tháng).");
            }

            if (!_sePayService.IsMpsConfigured)
            {
                throw new InvalidOperationException(
                    "Chưa cấu hình tài khoản ngân hàng SePay thụ hưởng riêng cho Nhà xe (MPS) hoặc đang bị trùng tài khoản KTX.");
            }

            var student = await _context.Users.AsNoTracking()
                .FirstOrDefaultAsync(u => u.Role == UserRole.Student && u.StudentCode == code, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy hồ sơ sinh viên.");
            if (student.Status != UserStatus.Active)
                throw new InvalidOperationException("Tài khoản sinh viên không còn ở trạng thái hoạt động.");

            var contract = await _context.ParkingContracts
                .Include(c => c.Vehicle)
                .FirstOrDefaultAsync(c => c.Id == contractId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy hợp đồng gửi xe.");

            if (!string.Equals(contract.StudentMssv, code, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Sinh viên chỉ được tạo yêu cầu gia hạn cho hợp đồng xe của chính mình.");

            if (string.Equals(contract.Status, ParkingContractStatuses.CheckoutPendingRefund, StringComparison.OrdinalIgnoreCase)
                || string.Equals(contract.Status, ParkingContractStatuses.Refunded, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Hợp đồng gửi xe đang chờ hoàn cọc check-out hoặc đã hoàn cọc, không thể gia hạn.");
            }

            if (contract.Vehicle is null || contract.Vehicle.Status == (int)VehicleStatus.Rejected)
                throw new InvalidOperationException("Phương tiện gắn với hợp đồng không hợp lệ để gia hạn.");

            if (contract.MonthlyFee <= 0)
                throw new InvalidOperationException("Hợp đồng chưa có mức phí gửi xe tháng hợp lệ.");

            decimal expectedAmount;
            try
            {
                checked
                {
                    expectedAmount = decimal.Round(contract.MonthlyFee * request.Months, 0, MidpointRounding.AwayFromZero);
                }
            }
            catch (OverflowException)
            {
                throw new OverflowException("Tổng số tiền gia hạn vượt quá giới hạn tính toán hợp lệ.");
            }

            if (expectedAmount <= 0 || expectedAmount > 1_000_000_000m)
                throw new OverflowException("Tổng số tiền gia hạn vượt quá hạn mức giao dịch hợp lệ.");

            var existingPending = await _context.ParkingRenewalRequests
                .Where(r => r.ParkingContractId == contract.Id && r.Status == ParkingRenewalStatus.PendingPayment)
                .ToListAsync(ct);

            if (existingPending.Count > 0)
            {
                if (!request.ReplaceExistingPending)
                    throw new InvalidOperationException("Hợp đồng này đã có yêu cầu gia hạn đang chờ thanh toán.");

                foreach (var oldPending in existingPending)
                {
                    oldPending.Status = ParkingRenewalStatus.Cancelled;
                    _context.Update(oldPending);
                }
            }

            var canonicalMemo = _sePayService.FormatCanonicalMpsMemo(contract.Vehicle.LicensePlate);
            contract.SePayCode = canonicalMemo;
            _context.Update(contract);

            var renewal = new ParkingRenewalRequest
            {
                ParkingContractId = contract.Id,
                ParkingContract = contract,
                Months = request.Months,
                ExpectedAmount = expectedAmount,
                SePayCode = canonicalMemo,
                Status = ParkingRenewalStatus.PendingPayment,
                CreatedAt = DateTime.UtcNow
            };
            await _context.AddAsync(renewal, ct);

            persistedRenewal = renewal;
            persistedContract = contract;
        }, cancellationToken);

        // Generate MPS-only VietQR payload ONLY AFTER the renewal request is durably committed!
        return MapRenewalToDto(persistedRenewal!, persistedContract!, includeQr: true);
    }

    public async Task<ParkingRenewalRequestDto> CancelRenewalRequestAsync(
        string studentCode,
        Guid renewalId,
        CancellationToken cancellationToken = default)
    {
        var code = studentCode.Trim();
        var renewal = await _context.ParkingRenewalRequests
            .Include(r => r.ParkingContract).ThenInclude(c => c!.Vehicle)
            .FirstOrDefaultAsync(r => r.Id == renewalId, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy yêu cầu gia hạn gửi xe.");

        if (renewal.ParkingContract is null
            || !string.Equals(renewal.ParkingContract.StudentMssv, code, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Bạn không có quyền hủy yêu cầu gia hạn của sinh viên khác.");
        }

        if (renewal.Status != ParkingRenewalStatus.PendingPayment)
            throw new InvalidOperationException("Chỉ có thể hủy yêu cầu gia hạn đang chờ thanh toán.");

        renewal.Status = ParkingRenewalStatus.Cancelled;
        _context.Update(renewal);
        await _context.SaveChangesAsync(cancellationToken);

        return MapRenewalToDto(renewal, renewal.ParkingContract, includeQr: false);
    }

    public async Task<ParkingContractDto> RecordCardChipReturnAsync(
        int contractId,
        bool returned,
        string? note,
        int actorUserId,
        CancellationToken cancellationToken = default)
    {
        ParkingContractDto? result = null;
        var today = GetVietnamToday();

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var contract = await _context.ParkingContracts
                .Include(c => c.Vehicle)
                .FirstOrDefaultAsync(c => c.Id == contractId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy hợp đồng gửi xe.");

            if (!string.Equals(contract.Status, ParkingContractStatuses.CheckoutPendingRefund, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Chỉ hợp đồng đang chờ hoàn cọc sau check-out mới được đối soát thẻ/chip.");
            if (contract.RefundedAt.HasValue || contract.CardChipReturned == true)
                throw new InvalidOperationException("Thẻ/chip đã được đối soát hoặc hợp đồng đã hoàn cọc.");

            contract.CardChipReturned = returned;
            contract.CardChipReturnedAt = DateTime.UtcNow;
            contract.CardChipReturnedBy = actorUserId;
            contract.CardChipReturnNote = note?.Trim();
            _context.Update(contract);

            var student = await _context.Users.AsNoTracking()
                .FirstOrDefaultAsync(u => u.StudentCode == contract.StudentMssv, ct);
            result = MapContractToDto(contract, student, null, today, includeQrForPending: false);
        }, cancellationToken);

        return result!;
    }

    public async Task<ParkingRefundDto> RecordCashRefundAsync(
        int contractId,
        decimal amount,
        string? note,
        int actorUserId,
        CancellationToken cancellationToken = default)
    {
        if (amount <= 0)
            throw new ArgumentOutOfRangeException(nameof(amount), "Số tiền hoàn cọc tiền mặt phải lớn hơn 0.");

        ParkingRefundDto? refundDto = null;

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var contract = await _context.ParkingContracts
                .FirstOrDefaultAsync(c => c.Id == contractId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy hợp đồng gửi xe.");

            if (!string.Equals(contract.Status, ParkingContractStatuses.CheckoutPendingRefund, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Hợp đồng chưa ở trạng thái chờ hoàn cọc check-out.");
            if (contract.CardChipReturned != true || !contract.CardChipReturnedAt.HasValue)
                throw new InvalidOperationException("Bắt buộc xác nhận sinh viên đã trả thẻ nhựa/vòng chip vật lý trước khi hoàn tiền mặt.");
            if (contract.RefundedAt.HasValue)
                throw new InvalidOperationException("Hợp đồng này đã được ghi nhận hoàn tiền cọc trước đó.");

            var nowUtc = DateTime.UtcNow;
            var roundedAmount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

            contract.RefundAmount = roundedAmount;
            contract.RefundedAt = nowUtc;
            contract.RefundedBy = actorUserId;
            contract.RefundNote = note?.Trim();
            contract.Status = ParkingContractStatuses.Refunded;
            _context.Update(contract);

            var refundEntity = new ParkingRefund
            {
                ParkingContractId = contract.Id,
                Amount = roundedAmount,
                CardReturnedAt = contract.CardChipReturnedAt.Value,
                RefundedAt = nowUtc,
                RefundedBy = actorUserId,
                CardReturnNote = contract.CardChipReturnNote,
                RefundNote = contract.RefundNote
            };
            await _context.AddAsync(refundEntity, ct);

            var actor = await _context.Users.AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == actorUserId, ct);

            refundDto = new ParkingRefundDto
            {
                Id = refundEntity.Id,
                ParkingContractId = refundEntity.ParkingContractId,
                Amount = refundEntity.Amount,
                CardReturnedAt = refundEntity.CardReturnedAt,
                RefundedAt = refundEntity.RefundedAt,
                RefundedBy = refundEntity.RefundedBy,
                RefundedByName = actor?.FullName,
                CardReturnNote = refundEntity.CardReturnNote,
                RefundNote = refundEntity.RefundNote
            };
        }, cancellationToken);

        return refundDto!;
    }

    public async Task<(string StorageKey, string MediaType)?> GetEvidenceForDownloadAsync(
        Guid requestId,
        string? callerStudentCode,
        UserRole callerRole,
        CancellationToken cancellationToken = default)
    {
        if (callerRole == UserRole.Warden)
            throw new UnauthorizedAccessException("Quản sinh không thuộc vai trò duyệt giấy tờ xe MPS.");

        var item = await _context.VehicleChangeRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);
        if (item is null)
            return null;

        if (callerRole == UserRole.Student
            && !string.Equals(item.StudentMssv, callerStudentCode?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Sinh viên chỉ được xem ảnh giấy tờ đăng ký xe của chính mình.");
        }

        if (string.IsNullOrWhiteSpace(item.StorageKey))
            return null;

        return (item.StorageKey, string.IsNullOrWhiteSpace(item.MediaType) ? "application/octet-stream" : item.MediaType);
    }

    /// <summary>
    /// Sends one expiry reminder email to resident student emails for active contracts expiring in exactly 3 calendar days (FR-017, T060).
    /// Retries transient SMTP errors on subsequent runs without ever duplicating an already-sent reminder for the same contract EndDate.
    /// </summary>
    public async Task<ParkingExpiryReminderBatchResultDto> SendDueExpiryRemindersAsync(
        DateOnly todayVn,
        CancellationToken cancellationToken = default)
    {
        var targetEndDate = todayVn.AddDays(3);
        var result = new ParkingExpiryReminderBatchResultDto
        {
            TargetEndDate = targetEndDate
        };

        if (_expiryEmailSender is null || !_expiryEmailSender.IsConfigured)
            return result;

        var candidates = await _context.ParkingContracts
            .Include(c => c.Vehicle)
            .Where(c => c.Status == ParkingContractStatuses.Active
                && c.EndDate == targetEndDate
                && (c.ExpiryReminderSentForEndDate == null || c.ExpiryReminderSentForEndDate != c.EndDate))
            .OrderBy(c => c.Id)
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
            return result;

        var studentCodes = candidates.Select(c => c.StudentMssv).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var studentsByCode = (await _context.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.Student && u.Status == UserStatus.Active && studentCodes.Contains(u.StudentCode))
            .ToListAsync(cancellationToken))
            .ToDictionary(u => u.StudentCode, StringComparer.OrdinalIgnoreCase);

        foreach (var contract in candidates)
        {
            if (!studentsByCode.TryGetValue(contract.StudentMssv, out var student)
                || string.IsNullOrWhiteSpace(student.Email)
                || contract.Vehicle is null)
            {
                continue;
            }

            result.EligibleCount++;
            var memo = string.IsNullOrWhiteSpace(contract.SePayCode)
                ? _sePayService.FormatCanonicalMpsMemo(contract.Vehicle.LicensePlate)
                : contract.SePayCode;

            var attemptUtc = DateTime.UtcNow;
            try
            {
                await _expiryEmailSender.SendParkingExpiryReminderAsync(
                    student.Email.Trim(),
                    student.StudentCode,
                    student.FullName,
                    contract.Vehicle.LicensePlate,
                    contract.EndDate,
                    contract.MonthlyFee,
                    memo,
                    cancellationToken);

                contract.ExpiryReminderSentForEndDate = contract.EndDate;
                contract.ExpiryReminderSentAt = attemptUtc;
                contract.ExpiryReminderLastAttemptAt = attemptUtc;
                contract.ExpiryReminderLastError = null;
                _context.Update(contract);
                await _context.SaveChangesAsync(cancellationToken);

                result.SentCount++;
                result.SentContractIds.Add(contract.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                contract.ExpiryReminderLastAttemptAt = attemptUtc;
                contract.ExpiryReminderFailureCount += 1;
                var safeError = ex.Message.Length > 450 ? ex.Message[..450] : ex.Message;
                contract.ExpiryReminderLastError = safeError;
                _context.Update(contract);
                await _context.SaveChangesAsync(cancellationToken);

                result.FailedCount++;
                result.FailedContractIds.Add(contract.Id);
            }
        }

        return result;
    }

    public ParkingContractDto MapContractToDto(
        ParkingContract contract,
        User? student,
        RoomAssignment? activeAssignment,
        DateOnly todayVn,
        bool includeQrForPending)
    {
        var effectiveStatus = ResolveEffectiveContractStatus(contract, todayVn);
        var plate = contract.Vehicle?.LicensePlate ?? string.Empty;
        var isPassValid = effectiveStatus == ParkingContractStatuses.Active
            && (contract.Vehicle is null || contract.Vehicle.Status != (int)VehicleStatus.Rejected);

        var pendingRenewalEntity = contract.RenewalRequests
            .Where(r => r.Status == ParkingRenewalStatus.PendingPayment)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefault();

        return new ParkingContractDto
        {
            Id = contract.Id,
            VehicleId = contract.VehicleId,
            LicensePlate = plate,
            VehicleType = contract.Vehicle?.VehicleType ?? string.Empty,
            VehicleStatus = contract.Vehicle is null ? VehicleStatus.Approved : (VehicleStatus)contract.Vehicle.Status,
            StudentMssv = contract.StudentMssv,
            StudentFullName = student?.FullName ?? string.Empty,
            StudentPhone = student?.Phone,
            BuildingCode = activeAssignment?.Room?.Building?.Code,
            RoomNumber = activeAssignment?.Room?.RoomNumber,
            StartDate = contract.StartDate,
            EndDate = contract.EndDate,
            MonthlyFee = contract.MonthlyFee,
            SePayCode = string.IsNullOrWhiteSpace(contract.SePayCode) && !string.IsNullOrWhiteSpace(plate)
                ? _sePayService.FormatCanonicalMpsMemo(plate)
                : (contract.SePayCode ?? string.Empty),
            Status = contract.Status,
            EffectiveStatus = effectiveStatus,
            IsPassValid = isPassValid,
            QrPassContent = $"MPS-PASS|{contract.StudentMssv}|{plate}|{effectiveStatus.ToUpperInvariant()}|{contract.EndDate:yyyy-MM-dd}",
            CardChipReturned = contract.CardChipReturned,
            CardChipReturnedAt = contract.CardChipReturnedAt,
            CardChipReturnNote = contract.CardChipReturnNote,
            RefundAmount = contract.RefundAmount,
            RefundedAt = contract.RefundedAt,
            RefundNote = contract.RefundNote,
            ExpiryReminderSentForEndDate = contract.ExpiryReminderSentForEndDate,
            ExpiryReminderSentAt = contract.ExpiryReminderSentAt,
            PendingRenewal = pendingRenewalEntity is null
                ? null
                : MapRenewalToDto(pendingRenewalEntity, contract, includeQrForPending)
        };
    }

    public ParkingRenewalRequestDto MapRenewalToDto(
        ParkingRenewalRequest renewal,
        ParkingContract contract,
        bool includeQr)
    {
        var plate = contract.Vehicle?.LicensePlate ?? string.Empty;
        SePayQrPayload? qr = null;
        if (includeQr && renewal.Status == ParkingRenewalStatus.PendingPayment && _sePayService.IsMpsConfigured && !string.IsNullOrWhiteSpace(plate))
        {
            qr = _sePayService.GenerateMpsParkingQr(plate, renewal.ExpectedAmount);
        }

        ParkingRenewalReceiptDto? receipt = null;
        if (renewal.Status == ParkingRenewalStatus.Paid && renewal.PaymentTransaction is not null)
        {
            receipt = new ParkingRenewalReceiptDto
            {
                TransactionId = renewal.PaymentTransaction.Id,
                ReferenceCode = renewal.PaymentTransaction.ReferenceCode,
                SePayTransactionId = renewal.PaymentTransaction.SePayTransactionId,
                Gateway = renewal.PaymentTransaction.Gateway,
                Amount = renewal.PaymentTransaction.Amount,
                PaidAt = renewal.PaidAt ?? renewal.PaymentTransaction.CreatedAt
            };
        }

        return new ParkingRenewalRequestDto
        {
            Id = renewal.Id,
            ParkingContractId = renewal.ParkingContractId,
            StudentMssv = contract.StudentMssv,
            LicensePlate = plate,
            Months = renewal.Months,
            MonthlyFee = contract.MonthlyFee,
            ExpectedAmount = renewal.ExpectedAmount,
            SePayCode = renewal.SePayCode,
            Status = renewal.Status,
            CreatedAt = renewal.CreatedAt,
            PaidAt = renewal.PaidAt,
            PreviousEndDate = renewal.PreviousEndDate,
            NewEndDate = renewal.NewEndDate,
            QrPayload = qr,
            Receipt = receipt
        };
    }

    private static ParkingRenewalPolicyDto MapPolicyToDto(ParkingRenewalPolicy policy) => new()
    {
        Id = policy.Id,
        MaxRenewalMonths = policy.MaxRenewalMonths,
        MonthEndRule = policy.MonthEndRule,
        DefaultMonthlyFee = policy.DefaultMonthlyFee,
        IsApproved = policy.IsApproved,
        ApprovalReference = policy.ApprovalReference,
        ApprovedBy = policy.ApprovedBy,
        ApprovedAt = policy.ApprovedAt,
        UpdatedBy = policy.UpdatedBy,
        UpdatedAt = policy.UpdatedAt
    };

    private static VehicleDto MapVehicleToDto(Vehicle vehicle) => new()
    {
        Id = vehicle.Id,
        StudentMssv = vehicle.StudentMssv,
        LicensePlate = vehicle.LicensePlate,
        VehicleType = vehicle.VehicleType,
        Status = (VehicleStatus)vehicle.Status,
        RegistrationImageUrl = vehicle.RegistrationImageUrl
    };

    private static VehicleChangeRequestDto MapChangeRequestToDto(
        VehicleChangeRequest request,
        User? student,
        RoomAssignment? activeAssignment) => new()
    {
        Id = request.Id,
        VehicleId = request.VehicleId,
        StudentMssv = request.StudentMssv,
        StudentFullName = student?.FullName ?? "Không rõ",
        StudentPhone = student?.Phone,
        BuildingCode = activeAssignment?.Room?.Building?.Code,
        RoomNumber = activeAssignment?.Room?.RoomNumber,
        RequestType = request.RequestType,
        PreviousLicensePlate = request.PreviousLicensePlate,
        ProposedLicensePlate = request.ProposedLicensePlate,
        ProposedVehicleType = request.ProposedVehicleType,
        RegistrationImageUrl = request.RegistrationImageUrl,
        Status = request.Status,
        SubmittedAt = request.SubmittedAt,
        ReviewedBy = request.ReviewedBy,
        ReviewedByName = request.Reviewer?.FullName,
        ReviewedAt = request.ReviewedAt,
        ReviewNote = request.ReviewNote
    };
}
