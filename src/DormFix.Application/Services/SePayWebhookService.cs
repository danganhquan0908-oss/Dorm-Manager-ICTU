using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DormFix.Application.DTOs.Billing;
using DormFix.Application.DTOs.Parking;
using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Application.Services;

/// <summary>
/// Processes incoming SePay bank webhooks with API key verification, unique referenceCode/transactionId idempotency,
/// KTX vs MPS account isolation, durable PaymentExceptions routing, and post-commit SignalR broadcast.
/// </summary>
public sealed partial class SePayWebhookService(
    IDormFixDbContext context,
    ISePayService sePayService,
    INotificationDispatcher notificationDispatcher,
    BillingService billingService,
    ParkingService parkingService)
{
    private readonly IDormFixDbContext _context = context;
    private readonly ISePayService _sePayService = sePayService;
    private readonly INotificationDispatcher _notificationDispatcher = notificationDispatcher;
    private readonly BillingService _billingService = billingService;
    private readonly ParkingService _parkingService = parkingService;

    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    [GeneratedRegex(@"(?:^|\b)PHONG\s+([A-Za-z0-9]+)[\s\-]+([A-Za-z0-9]+(?:\s+[A-Za-z0-9]+)?)\s+CHUYEN\s+TIEN\s+DIEN\s+NUOC(?:\b|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PhongWithBuildingMemoRegex();

    [GeneratedRegex(@"(?:^|\b)PHONG\s+([A-Za-z0-9]+)\s+CHUYEN\s+TIEN\s+DIEN\s+NUOC(?:\b|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PhongRoomOnlyMemoRegex();

    [GeneratedRegex(@"(?:^|\b)KTX\s+([A-Za-z0-9]+)\s+([A-Za-z0-9]+)(?:\b|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyKtxMemoRegex();

    [GeneratedRegex(@"(?:^|\b)MPS[\s:\-]+([A-Za-z0-9.\-]+)(?:\b|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MpsPlateMemoRegex();

    [GeneratedRegex(@"(?:^|\b)(?:KTX|DIEN\s+NUOC|PHONG\s+[A-Za-z0-9]+\s+CHUYEN)(?:\b|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ContainsKtxKeywordRegex();

    [GeneratedRegex(@"(?:^|\b)MPS(?:\b|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ContainsMpsKeywordRegex();

    public async Task<SePayWebhookResultDto> ProcessWebhookAsync(
        string? authorizationHeader,
        SePayWebhookPayload payload,
        CancellationToken cancellationToken = default)
    {
        if (!_sePayService.ValidateWebhookAuthorization(authorizationHeader))
            throw new UnauthorizedAccessException("Sai hoặc thiếu SePay API Key.");

        ValidatePayload(payload);

        var refCode = payload.ReferenceCode!.Trim();
        var content = payload.Content!.Trim();
        var gateway = payload.Gateway!.Trim();
        var accountNumber = !string.IsNullOrWhiteSpace(payload.AccountNumber)
            ? payload.AccountNumber.Trim()
            : payload.SubAccount!.Trim();
        var subAccount = payload.SubAccount?.Trim();
        var transferType = payload.TransferType!.Trim();

        if (!string.Equals(transferType, "in", StringComparison.OrdinalIgnoreCase))
        {
            return new SePayWebhookResultDto
            {
                Success = true,
                Message = "Bỏ qua giao dịch chiều ra (out).",
                TransactionType = "IGNORED_OUTBOUND"
            };
        }

        SePayWebhookResultDto? result = null;
        RoomUtilityBillDto? settledBillToBroadcast = null;
        List<string> activeRoomOccupantCodes = [];
        ParkingContractDto? settledParkingContractToBroadcast = null;
        ParkingRenewalRequestDto? settledParkingRenewalToBroadcast = null;

        try
        {
            await _context.ExecuteSerializableTransactionAsync(async ct =>
            {
                var duplicateTx = await _context.PaymentTransactions.AnyAsync(
                    tx => tx.ReferenceCode == refCode || tx.SePayTransactionId == payload.Id, ct);
                var duplicateEx = !duplicateTx && await _context.PaymentExceptions.AnyAsync(
                    ex => ex.ReferenceCode == refCode || ex.SePayTransactionId == payload.Id, ct);

                if (duplicateTx || duplicateEx)
                {
                    result = new SePayWebhookResultDto
                    {
                        Success = true,
                        IsDuplicate = true,
                        Message = "Webhook trùng lặp đã được xử lý trước đó (Idempotent).",
                        TransactionType = "DUPLICATE"
                    };
                    return;
                }

                var nowUtc = DateTime.UtcNow;
                var (txDateUtc, paymentDateVn) = ParseTransactionDates(payload.TransactionDate, nowUtc);
                var subAccountType = !string.IsNullOrWhiteSpace(subAccount)
                    ? _sePayService.ClassifyRecipientAccount(subAccount)
                    : SePayRecipientAccountType.Unknown;
                var accountType = subAccountType != SePayRecipientAccountType.Unknown
                    ? subAccountType
                    : _sePayService.ClassifyRecipientAccount(accountNumber);
                var recordedAccountNumber = subAccountType != SePayRecipientAccountType.Unknown
                    ? subAccount!
                    : accountNumber;
                var normalizedContent = RemoveVietnameseDiacritics(content);
                var hasKtxKeyword = ContainsKtxKeywordRegex().IsMatch(normalizedContent);
                var hasMpsKeyword = ContainsMpsKeywordRegex().IsMatch(normalizedContent);

                if (hasKtxKeyword && hasMpsKeyword)
                {
                    result = await RecordExceptionAsync(payload, refCode, gateway, recordedAccountNumber, content,
                        "Nội dung chuyển khoản chứa đồng thời từ khóa điện nước KTX và MPS, không thể phân tuyến tự động.",
                        PaymentExceptionRole.SuperAdmin, nowUtc, ct);
                    return;
                }

                if (hasMpsKeyword || (accountType == SePayRecipientAccountType.MpsParking && !hasKtxKeyword))
                {
                    var mpsOutcome = await ProcessMpsParkingPaymentAsync(
                        payload, refCode, gateway, recordedAccountNumber, content, normalizedContent,
                        accountType, txDateUtc, paymentDateVn, nowUtc, ct);
                    result = mpsOutcome.Result;
                    settledParkingContractToBroadcast = mpsOutcome.ContractDto;
                    settledParkingRenewalToBroadcast = mpsOutcome.RenewalDto;
                    return;
                }

                var parsedMemo = ParseUtilityTransferMemo(normalizedContent);
                if (parsedMemo is null)
                {
                    var role = hasKtxKeyword || accountType == SePayRecipientAccountType.KtxUtility
                        ? PaymentExceptionRole.Warden
                        : PaymentExceptionRole.SuperAdmin;
                    result = await RecordExceptionAsync(payload, refCode, gateway, recordedAccountNumber, content,
                        "Nội dung chuyển khoản sai cú pháp chuẩn 'Phong <SốPhòng> chuyen tien dien nuoc'.",
                        role, nowUtc, ct);
                    return;
                }

                if (accountType != SePayRecipientAccountType.KtxUtility)
                {
                    result = await RecordExceptionAsync(payload, refCode, gateway, recordedAccountNumber, content,
                        "Giao dịch thanh toán điện nước nhưng chuyển vào tài khoản thụ hưởng không thuộc KTX.",
                        PaymentExceptionRole.Warden, nowUtc, ct);
                    return;
                }

                var canonicalMemo = parsedMemo.DisplayMemo;

                var candidateOpenBills = await _context.RoomUtilityBills
                    .Include(b => b.Room).ThenInclude(r => r!.Building)
                    .Include(b => b.MeterRecord).ThenInclude(m => m!.Adjustments)
                    .Where(b => b.Status == UtilityBillStatus.Unpaid || b.Status == UtilityBillStatus.Overdue)
                    .ToListAsync(ct);

                var openBills = FilterMatchingOpenBills(candidateOpenBills, parsedMemo);

                if (openBills.Count == 0)
                {
                    result = await RecordExceptionAsync(payload, refCode, gateway, recordedAccountNumber, content,
                        $"Không tìm thấy hóa đơn điện nước chưa thanh toán khớp nội dung '{canonicalMemo}'.",
                        PaymentExceptionRole.Warden, nowUtc, ct);
                    return;
                }

                if (openBills.Count > 1)
                {
                    result = await RecordExceptionAsync(payload, refCode, gateway, recordedAccountNumber, content,
                        $"Phòng '{canonicalMemo}' có {openBills.Count} hóa đơn chưa thanh toán, không thể tự động đoán kỳ gạch nợ.",
                        PaymentExceptionRole.Warden, nowUtc, ct);
                    return;
                }

                var bill = openBills[0];
                if (bill.TotalAmount != payload.TransferAmount)
                {
                    result = await RecordExceptionAsync(payload, refCode, gateway, recordedAccountNumber, content,
                        $"Sai lệch số tiền cho '{canonicalMemo}': nhận {payload.TransferAmount:0}đ, hóa đơn yêu cầu đúng {bill.TotalAmount:0}đ.",
                        PaymentExceptionRole.Warden, nowUtc, ct);
                    return;
                }

                var activeOccupants = await _context.RoomAssignments
                    .Include(a => a.Student)
                    .Where(a => a.RoomId == bill.RoomId && a.Status == RoomAssignmentStatus.Active)
                    .ToListAsync(ct);

                activeRoomOccupantCodes = activeOccupants
                    .Select(a => a.StudentMssv)
                    .Where(code => !string.IsNullOrWhiteSpace(code))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var matchedOccupants = activeOccupants
                    .Where(a => !string.IsNullOrWhiteSpace(a.StudentMssv)
                        && Regex.IsMatch(content, $@"(?:^|\b){Regex.Escape(a.StudentMssv)}(?:\b|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    .ToList();

                string? verifiedMssv = matchedOccupants.Count == 1 ? matchedOccupants[0].StudentMssv : null;
                string? verifiedName = matchedOccupants.Count == 1 ? matchedOccupants[0].Student?.FullName : null;

                var transaction = new PaymentTransaction
                {
                    ReferenceCode = refCode,
                    SePayTransactionId = payload.Id,
                    Gateway = gateway,
                    AccountNumber = recordedAccountNumber,
                    Amount = payload.TransferAmount,
                    Content = content.Length > 500 ? content[..500] : content,
                    TransactionType = PaymentTransactionType.KtxUtility,
                    RelatedId = bill.Id,
                    TransactionDateUtc = txDateUtc,
                    CreatedAt = nowUtc
                };

                await _context.AddAsync(transaction, ct);
                bill.PaymentTransaction = transaction;
                bill.MarkPaid(transaction.Id, nowUtc, verifiedMssv, verifiedName);

                settledBillToBroadcast = _billingService.MapBillToDto(bill, bill.Room!, bill.MeterRecord!);
                result = new SePayWebhookResultDto
                {
                    Success = true,
                    IsDuplicate = false,
                    IsException = false,
                    TransactionType = "KTX_UTILITY",
                    SettledBillId = bill.Id,
                    Message = $"Gạch nợ thành công cho hóa đơn {canonicalMemo}."
                };
            }, cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Concurrent webhook delivery race caught by unique index on ReferenceCode / SePayTransactionId
            return new SePayWebhookResultDto
            {
                Success = true,
                IsDuplicate = true,
                Message = "Webhook trùng lặp đồng thời đã được xử lý an toàn (Idempotent).",
                TransactionType = "DUPLICATE"
            };
        }

        if (settledBillToBroadcast is not null)
        {
            await _notificationDispatcher.DispatchUtilityBillSettledAsync(settledBillToBroadcast, activeRoomOccupantCodes, cancellationToken);
        }

        if (settledParkingContractToBroadcast is not null && settledParkingRenewalToBroadcast is not null)
        {
            await _notificationDispatcher.DispatchParkingRenewalSettledAsync(
                settledParkingContractToBroadcast,
                settledParkingRenewalToBroadcast,
                cancellationToken);
        }

        return result!;
    }

    private async Task<(SePayWebhookResultDto Result, ParkingContractDto? ContractDto, ParkingRenewalRequestDto? RenewalDto)> ProcessMpsParkingPaymentAsync(
        SePayWebhookPayload payload,
        string refCode,
        string gateway,
        string recordedAccountNumber,
        string rawContent,
        string normalizedContent,
        SePayRecipientAccountType accountType,
        DateTime txDateUtc,
        DateOnly paymentDateVn,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var parsedPlate = ParseMpsLicensePlate(normalizedContent);
        if (string.IsNullOrWhiteSpace(parsedPlate))
        {
            var exResult = await RecordExceptionAsync(
                payload, refCode, gateway, recordedAccountNumber, rawContent,
                "Nội dung chuyển khoản gửi xe MPS sai cú pháp chuẩn 'MPS <BiểnSốXe>'.",
                PaymentExceptionRole.ParkingStaff, nowUtc, ct);
            return (exResult, null, null);
        }

        if (accountType != SePayRecipientAccountType.MpsParking)
        {
            var exResult = await RecordExceptionAsync(
                payload, refCode, gateway, recordedAccountNumber, rawContent,
                $"Giao dịch gia hạn xe 'MPS {parsedPlate}' nhưng chuyển vào tài khoản thụ hưởng không thuộc Nhà xe MPS.",
                PaymentExceptionRole.ParkingStaff, nowUtc, ct);
            return (exResult, null, null);
        }

        var openRenewals = await _context.ParkingRenewalRequests
            .Include(r => r.ParkingContract).ThenInclude(c => c!.Vehicle)
            .Where(r => r.Status == ParkingRenewalStatus.PendingPayment)
            .ToListAsync(ct);

        var matchingRenewals = openRenewals.Where(r =>
            r.ParkingContract?.Vehicle is not null
            && !string.Equals(r.ParkingContract.Status, ParkingContractStatuses.CheckoutPendingRefund, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(r.ParkingContract.Status, ParkingContractStatuses.Refunded, StringComparison.OrdinalIgnoreCase)
            && string.Equals(NormalizeAlnum(r.ParkingContract.Vehicle.LicensePlate), parsedPlate, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matchingRenewals.Count == 0)
        {
            var exResult = await RecordExceptionAsync(
                payload, refCode, gateway, recordedAccountNumber, rawContent,
                $"Không tìm thấy yêu cầu gia hạn vé xe đang chờ thanh toán khớp biển số '{parsedPlate}'.",
                PaymentExceptionRole.ParkingStaff, nowUtc, ct);
            return (exResult, null, null);
        }

        if (matchingRenewals.Count > 1)
        {
            var exResult = await RecordExceptionAsync(
                payload, refCode, gateway, recordedAccountNumber, rawContent,
                $"Biển số '{parsedPlate}' có {matchingRenewals.Count} yêu cầu gia hạn đang chờ thanh toán, không thể tự động ghép duy nhất.",
                PaymentExceptionRole.ParkingStaff, nowUtc, ct);
            return (exResult, null, null);
        }

        var renewal = matchingRenewals[0];
        var contract = renewal.ParkingContract!;
        var vehicle = contract.Vehicle!;

        if (renewal.ExpectedAmount != payload.TransferAmount)
        {
            var exResult = await RecordExceptionAsync(
                payload, refCode, gateway, recordedAccountNumber, rawContent,
                $"Sai lệch số tiền gia hạn 'MPS {parsedPlate}': nhận {payload.TransferAmount:0}đ, yêu cầu gia hạn {renewal.Months} tháng cần đúng {renewal.ExpectedAmount:0}đ.",
                PaymentExceptionRole.ParkingStaff, nowUtc, ct);
            return (exResult, null, null);
        }

        var policy = await _parkingService.GetApprovedPolicyEntityAsync(ct);
        if (policy is null)
        {
            var exResult = await RecordExceptionAsync(
                payload, refCode, gateway, recordedAccountNumber, rawContent,
                $"Chưa có chính sách gia hạn MPS được phê duyệt để tính ngày hết hạn mới cho biển số '{parsedPlate}'.",
                PaymentExceptionRole.ParkingStaff, nowUtc, ct);
            return (exResult, null, null);
        }

        var previousEndDate = contract.EndDate;
        var anchorDate = contract.EndDate >= paymentDateVn ? contract.EndDate : paymentDateVn;
        var newEndDate = ParkingService.CalculateExtendedEndDate(anchorDate, renewal.Months, policy.MonthEndRule);

        var transaction = new PaymentTransaction
        {
            ReferenceCode = refCode,
            SePayTransactionId = payload.Id,
            Gateway = gateway,
            AccountNumber = recordedAccountNumber,
            Amount = payload.TransferAmount,
            Content = rawContent.Length > 500 ? rawContent[..500] : rawContent,
            TransactionType = PaymentTransactionType.MpsParking,
            RelatedId = renewal.Id,
            TransactionDateUtc = txDateUtc,
            CreatedAt = nowUtc
        };
        await _context.AddAsync(transaction, ct);

        renewal.Status = ParkingRenewalStatus.Paid;
        renewal.PaidAt = nowUtc;
        renewal.PaymentTransactionId = transaction.Id;
        renewal.PaymentTransaction = transaction;
        renewal.PreviousEndDate = previousEndDate;
        renewal.NewEndDate = newEndDate;
        _context.Update(renewal);

        contract.EndDate = newEndDate;
        contract.Status = ParkingContractStatuses.Active;
        contract.SePayCode = _sePayService.FormatCanonicalMpsMemo(vehicle.LicensePlate);
        _context.Update(contract);

        var student = await _context.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.StudentCode == contract.StudentMssv, ct);
        var assignment = await _context.RoomAssignments.AsNoTracking()
            .Include(a => a.Room).ThenInclude(r => r!.Building)
            .FirstOrDefaultAsync(a => a.StudentMssv == contract.StudentMssv && a.Status == RoomAssignmentStatus.Active, ct);

        var contractDto = _parkingService.MapContractToDto(contract, student, assignment, paymentDateVn, includeQrForPending: false);
        var renewalDto = _parkingService.MapRenewalToDto(renewal, contract, includeQr: false);

        var okResult = new SePayWebhookResultDto
        {
            Success = true,
            IsDuplicate = false,
            IsException = false,
            TransactionType = "MPS_PARKING",
            SettledRenewalId = renewal.Id,
            ExtendedContractId = contract.Id,
            Message = $"Gia hạn thành công {renewal.Months} tháng cho xe {vehicle.LicensePlate} (hạn mới: {newEndDate:dd/MM/yyyy})."
        };

        return (okResult, contractDto, renewalDto);
    }

    public async Task<IReadOnlyList<PaymentExceptionDto>> GetExceptionsForRoleAsync(
        UserRole callerRole,
        PaymentExceptionStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var query = _context.PaymentExceptions
            .Include(e => e.Resolver)
            .AsNoTracking()
            .AsQueryable();

        query = callerRole switch
        {
            UserRole.SuperAdmin => query,
            UserRole.Warden => query.Where(e => e.AssignedRole == PaymentExceptionRole.Warden),
            UserRole.ParkingStaff => query.Where(e => e.AssignedRole == PaymentExceptionRole.ParkingStaff),
            _ => query.Where(_ => false)
        };

        if (status.HasValue)
            query = query.Where(e => e.Status == status.Value);

        var items = await query
            .OrderBy(e => e.Status)
            .ThenByDescending(e => e.ReceivedAt)
            .ToListAsync(cancellationToken);

        return items.Select(MapExceptionToDto).ToList();
    }

    public async Task<PaymentExceptionDto> ResolveExceptionAsync(
        Guid exceptionId,
        ResolvePaymentExceptionRequest request,
        int actorUserId,
        UserRole callerRole,
        CancellationToken cancellationToken = default)
    {
        if (request.Status is not (PaymentExceptionStatus.Reconciled or PaymentExceptionStatus.Rejected))
            throw new ArgumentException("Trạng thái xử lý ngoại lệ chỉ chấp nhận Đã đối soát (Reconciled) hoặc Từ chối (Rejected).");
        if (string.IsNullOrWhiteSpace(request.ResolutionNote))
            throw new ArgumentException("Ghi chú xử lý ngoại lệ là bắt buộc.");

        var item = await _context.PaymentExceptions
            .Include(e => e.Resolver)
            .FirstOrDefaultAsync(e => e.Id == exceptionId, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy giao dịch ngoại lệ.");

        var authorized = callerRole == UserRole.SuperAdmin
            || (callerRole == UserRole.Warden && item.AssignedRole == PaymentExceptionRole.Warden)
            || (callerRole == UserRole.ParkingStaff && item.AssignedRole == PaymentExceptionRole.ParkingStaff);
        if (!authorized)
            throw new UnauthorizedAccessException("Tài khoản không có quyền xử lý ngoại lệ thuộc phân tuyến khác.");

        if (item.Status != PaymentExceptionStatus.PendingReview)
            throw new InvalidOperationException("Giao dịch ngoại lệ này đã được xử lý trước đó.");

        item.Status = request.Status;
        item.ResolvedBy = actorUserId > 0 ? actorUserId : null;
        item.ResolvedAt = DateTime.UtcNow;
        item.ResolutionNote = request.ResolutionNote.Trim();

        await _context.SaveChangesAsync(cancellationToken);
        return MapExceptionToDto(item);
    }

    private async Task<SePayWebhookResultDto> RecordExceptionAsync(
        SePayWebhookPayload payload,
        string refCode,
        string gateway,
        string accountNumber,
        string content,
        string reason,
        PaymentExceptionRole assignedRole,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var exception = new PaymentException
        {
            ReferenceCode = refCode,
            SePayTransactionId = payload.Id,
            Gateway = gateway,
            AccountNumber = accountNumber,
            Amount = payload.TransferAmount,
            Content = content.Length > 500 ? content[..500] : content,
            Reason = reason,
            ReceivedAt = nowUtc,
            Status = PaymentExceptionStatus.PendingReview,
            AssignedRole = assignedRole
        };
        await _context.AddAsync(exception, ct);
        return new SePayWebhookResultDto
        {
            Success = true,
            IsDuplicate = false,
            IsException = true,
            TransactionType = "EXCEPTION",
            ExceptionId = exception.Id,
            Message = reason
        };
    }

    private static void ValidatePayload(SePayWebhookPayload payload)
    {
        if (payload.Id <= 0)
            throw new ArgumentException("ID giao dịch SePay phải là số dương.");
        if (string.IsNullOrWhiteSpace(payload.Gateway))
            throw new ArgumentException("Thiếu thông tin cổng ngân hàng (gateway).");
        if (string.IsNullOrWhiteSpace(payload.AccountNumber) && string.IsNullOrWhiteSpace(payload.SubAccount))
            throw new ArgumentException("Thiếu số tài khoản nhận (accountNumber/subAccount).");
        if (string.IsNullOrWhiteSpace(payload.TransferType))
            throw new ArgumentException("Thiếu loại giao dịch (transferType).");
        if (payload.TransferAmount <= 0m)
            throw new ArgumentException("Số tiền giao dịch (transferAmount) phải lớn hơn 0.");
        if (string.IsNullOrWhiteSpace(payload.ReferenceCode))
            throw new ArgumentException("Thiếu mã tham chiếu ngân hàng (referenceCode).");
        if (string.IsNullOrWhiteSpace(payload.Content))
            throw new ArgumentException("Thiếu nội dung chuyển khoản (content).");
    }

    private static (DateTime TxDateUtc, DateOnly PaymentDateVn) ParseTransactionDates(string? raw, DateTime fallbackUtc)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return (fallbackUtc, DateOnly.FromDateTime(fallbackUtc.Add(VietnamOffset)));

        var trimmed = raw.Trim();
        var hasExplicitOffset = trimmed.EndsWith('Z') || trimmed.EndsWith('z')
            || Regex.IsMatch(trimmed, @"[+-]\d{2}:?\d{2}$", RegexOptions.CultureInvariant);

        if (hasExplicitOffset
            && DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dtoOffset))
        {
            var utc = dtoOffset.UtcDateTime;
            return (utc, DateOnly.FromDateTime(utc.Add(VietnamOffset)));
        }

        // Standard SePay webhook format is Vietnam local time (UTC+7), e.g., "2026-11-27 20:30:15"
        if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localVn))
        {
            var unspecifiedVn = DateTime.SpecifyKind(localVn, DateTimeKind.Unspecified);
            var utc = DateTime.SpecifyKind(unspecifiedVn - VietnamOffset, DateTimeKind.Utc);
            return (utc, DateOnly.FromDateTime(unspecifiedVn));
        }

        return (fallbackUtc, DateOnly.FromDateTime(fallbackUtc.Add(VietnamOffset)));
    }

    private static string? ParseMpsLicensePlate(string normalizedContent)
    {
        var match = MpsPlateMemoRegex().Match(normalizedContent);
        if (!match.Success)
            return null;

        var plate = NormalizeAlnum(match.Groups[1].Value);
        return plate.Length is >= 5 and <= 20 ? plate : null;
    }

    private sealed record ParsedUtilityMemo(
        string? BuildingToken,
        string RoomToken,
        string DisplayMemo,
        bool AllowCombinedRoomFallback);

    private static ParsedUtilityMemo? ParseUtilityTransferMemo(string normalizedContent)
    {
        var withBuilding = PhongWithBuildingMemoRegex().Match(normalizedContent);
        if (withBuilding.Success)
        {
            var bld = NormalizeAlnum(withBuilding.Groups[1].Value);
            var rm = NormalizeAlnum(withBuilding.Groups[2].Value);
            if (!string.IsNullOrEmpty(bld) && !string.IsNullOrEmpty(rm))
                return new ParsedUtilityMemo(bld, rm, $"Phong {bld} {rm} chuyen tien dien nuoc", AllowCombinedRoomFallback: true);
        }

        var roomOnly = PhongRoomOnlyMemoRegex().Match(normalizedContent);
        if (roomOnly.Success)
        {
            var rm = NormalizeAlnum(roomOnly.Groups[1].Value);
            if (!string.IsNullOrEmpty(rm))
                return new ParsedUtilityMemo(null, rm, $"Phong {rm} chuyen tien dien nuoc", AllowCombinedRoomFallback: false);
        }

        var legacy = LegacyKtxMemoRegex().Match(normalizedContent);
        if (legacy.Success)
        {
            var bld = NormalizeAlnum(legacy.Groups[1].Value);
            var rm = NormalizeAlnum(legacy.Groups[2].Value);
            if (!string.IsNullOrEmpty(bld) && !string.IsNullOrEmpty(rm))
                return new ParsedUtilityMemo(bld, rm, $"KTX {bld} {rm}", AllowCombinedRoomFallback: false);
        }

        return null;
    }

    private static List<RoomUtilityBill> FilterMatchingOpenBills(List<RoomUtilityBill> openBills, ParsedUtilityMemo parsed)
    {
        if (!string.IsNullOrWhiteSpace(parsed.BuildingToken))
        {
            var matched = openBills.Where(b =>
                string.Equals(NormalizeAlnum(b.Room?.Building?.Code), parsed.BuildingToken, StringComparison.OrdinalIgnoreCase)
                && RoomTokenMatches(NormalizeAlnum(b.Room?.RoomNumber), parsed.RoomToken)).ToList();

            if (matched.Count > 0 || !parsed.AllowCombinedRoomFallback)
                return matched;

            // Fallback for multi-word unique room names without explicit building, e.g. "Phong TH TO chuyen tien dien nuoc"
            var combinedRoom = parsed.BuildingToken + parsed.RoomToken;
            return openBills.Where(b => RoomTokenMatches(NormalizeAlnum(b.Room?.RoomNumber), combinedRoom)).ToList();
        }

        return openBills.Where(b =>
            string.Equals(b.SePayCode.Trim(), parsed.DisplayMemo, StringComparison.OrdinalIgnoreCase)
            || RoomTokenMatches(NormalizeAlnum(b.Room?.RoomNumber), parsed.RoomToken)).ToList();
    }

    private static bool RoomTokenMatches(string billRoomToken, string parsedRoomToken)
    {
        if (string.IsNullOrEmpty(billRoomToken) || string.IsNullOrEmpty(parsedRoomToken))
            return false;
        if (string.Equals(billRoomToken, parsedRoomToken, StringComparison.OrdinalIgnoreCase))
            return true;
        if (parsedRoomToken.All(char.IsDigit)
            && string.Equals(billRoomToken, $"P{parsedRoomToken}", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static string NormalizeAlnum(string? raw)
        => string.IsNullOrWhiteSpace(raw)
            ? string.Empty
            : new string(raw.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    private static string RemoveVietnameseDiacritics(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var decomposed = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            sb.Append(ch switch
            {
                'đ' => 'd',
                'Đ' => 'D',
                _ => ch
            });
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static PaymentExceptionDto MapExceptionToDto(PaymentException e) => new()
    {
        Id = e.Id,
        ReferenceCode = e.ReferenceCode,
        SePayTransactionId = e.SePayTransactionId,
        Gateway = e.Gateway,
        AccountNumber = e.AccountNumber,
        Amount = e.Amount,
        Content = e.Content,
        Reason = e.Reason,
        ReceivedAt = e.ReceivedAt,
        Status = e.Status,
        AssignedRole = e.AssignedRole,
        ResolvedBy = e.ResolvedBy,
        ResolvedByName = e.Resolver?.FullName,
        ResolvedAt = e.ResolvedAt,
        ResolutionNote = e.ResolutionNote
    };
}
