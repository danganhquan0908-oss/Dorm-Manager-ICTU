using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;

namespace DormFix.Domain.Entities;

/// <summary>
/// Whole-room electricity and water invoice settled via a single SePay VietQR transfer.
/// </summary>
public class RoomUtilityBill
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int RoomId { get; set; }
    public Room? Room { get; set; }
    public Guid UtilityMeterRecordId { get; set; }
    public UtilityMeterRecord? MeterRecord { get; set; }
    public int PeriodMonth { get; set; }
    public int PeriodYear { get; set; }
    public decimal ElectricConsumption { get; set; }
    public decimal WaterConsumption { get; set; }
    public decimal ElectricAmount { get; set; }
    public decimal WaterAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string TariffBreakdownJson { get; set; } = string.Empty;
    public string SePayCode { get; set; } = string.Empty;
    public UtilityBillStatus Status { get; set; } = UtilityBillStatus.Unpaid;
    public DateOnly DueDate { get; set; }
    public DateTime? PaidAt { get; set; }
    public string? PaidByStudentMssv { get; set; }
    public string? PaidByStudentName { get; set; }
    public Guid? PaymentTransactionId { get; set; }
    public PaymentTransaction? PaymentTransaction { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public bool RefreshOverdueStatus(DateOnly todayVietnam)
    {
        if (Status == UtilityBillStatus.Paid) return false;
        var expected = todayVietnam > DueDate ? UtilityBillStatus.Overdue : UtilityBillStatus.Unpaid;
        if (Status == expected) return false;
        Status = expected;
        UpdatedAt = DateTime.UtcNow;
        return true;
    }

    public void UpdateDueDate(DateOnly newDueDate, DateOnly todayVietnam)
    {
        if (Status == UtilityBillStatus.Paid)
            throw new DormFixDomainException("Hóa đơn đã thanh toán không thể chỉnh sửa hạn đóng.");
        DueDate = newDueDate;
        Status = todayVietnam > newDueDate ? UtilityBillStatus.Overdue : UtilityBillStatus.Unpaid;
        UpdatedAt = DateTime.UtcNow;
    }

    public void MarkPaid(Guid transactionId, DateTime paidAtUtc, string? verifiedStudentMssv, string? verifiedStudentName)
    {
        if (Status == UtilityBillStatus.Paid)
            throw new DormFixDomainException("Hóa đơn đã được gạch nợ trước đó.");
        Status = UtilityBillStatus.Paid;
        PaymentTransactionId = transactionId;
        PaidAt = paidAtUtc;
        PaidByStudentMssv = string.IsNullOrWhiteSpace(verifiedStudentMssv) ? null : verifiedStudentMssv.Trim();
        PaidByStudentName = string.IsNullOrWhiteSpace(verifiedStudentName) ? null : verifiedStudentName.Trim();
        UpdatedAt = paidAtUtc;
    }
}
