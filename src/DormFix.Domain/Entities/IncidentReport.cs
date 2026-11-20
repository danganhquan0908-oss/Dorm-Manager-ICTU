using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;
using DormFix.Domain.States;

namespace DormFix.Domain.Entities;

/// <summary>
/// Core aggregate root representing an incident report (ticket) in the DormFix system.
/// Contains rich domain logic, state machine guards, and factory methods.
/// </summary>
public class IncidentReport
{
    private IReportState? _state;

    public int Id { get; set; }
    public string TicketCode { get; set; } = string.Empty;

    public int RoomId { get; set; }
    public Room? Room { get; set; }

    public int ReporterId { get; set; }
    public User? Reporter { get; set; }

    public int CategoryId { get; set; }
    public EquipmentCategory? Category { get; set; }

    public string Description { get; set; } = string.Empty;
    public string? PreferredTimeSlot { get; set; }
    public string? ContractorName { get; set; }
    public string? TechnicianNote { get; set; }
    public DateTime? ScheduledDate { get; set; }
    public string? StudentFeedback { get; set; }
    public DateTime? FixedAt { get; set; }
    public DateTime? ReviewDeadlineAt { get; set; }
    public DateTime? AcceptedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public long? ImageSizeBytes { get; set; }

    public PriorityLevel AutoPriority { get; set; } = PriorityLevel.Normal;
    public PriorityLevel FinalPriority { get; set; } = PriorityLevel.Normal;
    public IncidentStatus Status { get; set; } = IncidentStatus.Pending;

    public bool IsEmergency { get; set; }
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();

    public int? MergedIntoId { get; set; }
    public IncidentReport? MergedInto { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    public ICollection<ReportAttachment> Attachments { get; set; } = new List<ReportAttachment>();
    public ICollection<ReportStatusLog> StatusLogs { get; set; } = new List<ReportStatusLog>();

    /// <summary>
    /// Current State guard resolving lifecycle rules and transitions.
    /// </summary>
    public IReportState CurrentState => _state ??= ReportStateFactory.GetState(Status);

    // ==========================================
    // Domain Methods (OOP State Transitions)
    // ==========================================

    /// <summary>
    /// Accepts the report, transitioning from Pending to Processing.
    /// </summary>
    public void Accept(int actorId = 0, string? note = null)
    {
        CurrentState.Accept(this, actorId, note);
    }

    /// <summary>
    /// Starts technician progress on the report.
    /// </summary>
    public void StartProgress(int actorId = 0, string? note = null)
    {
        CurrentState.StartProgress(this, actorId, note);
    }

    /// <summary>
    /// Marks the report as completed.
    /// </summary>
    public void Complete(int actorId = 0, string? note = null)
    {
        CurrentState.Complete(this, actorId, note);
    }

    /// <summary>
    /// Rejects the report with a mandatory reason.
    /// </summary>
    public void Reject(string reason, int actorId = 0)
    {
        CurrentState.Reject(this, actorId, reason);
    }

    /// <summary>
    /// Rejects the report with a mandatory reason (alternate parameter order).
    /// </summary>
    public void Reject(int actorId, string reason)
    {
        CurrentState.Reject(this, actorId, reason);
    }

    /// <summary>
    /// Allows a warden to manually override the priority assigned by the auto-triage engine.
    /// </summary>
    public void OverridePriority(PriorityLevel newPriority, int actorId = 0, string? note = null)
    {
        if (Status is IncidentStatus.Fixed or IncidentStatus.Closed or IncidentStatus.Rejected)
        {
            throw new DormFixDomainException($"Không thể thay đổi mức ưu tiên cho phiếu ở trạng thái {Status}.");
        }

        var oldPriority = FinalPriority;
        FinalPriority = newPriority;
        RowVersion = Guid.NewGuid().ToByteArray();
        UpdatedAt = DateTime.UtcNow;

        AddLog(
            actorId,
            Status,
            Status,
            oldPriority,
            newPriority,
            string.IsNullOrWhiteSpace(note)
                ? $"Quản sinh điều chỉnh mức ưu tiên từ {oldPriority} sang {newPriority}."
                : note);
    }

    /// <summary>
    /// Overload for OverridePriority with actorId first.
    /// </summary>
    public void OverridePriority(int actorId, PriorityLevel newPriority, string? note = null)
    {
        OverridePriority(newPriority, actorId, note);
    }

    /// <summary>
    /// Internal transition logic called by State guards to update status and record audit log.
    /// </summary>
    public void TransitionTo(IncidentStatus nextStatus, int actorId, string? note = null)
    {
        var oldStatus = Status;
        Status = nextStatus;
        _state = ReportStateFactory.GetState(nextStatus);
        RowVersion = Guid.NewGuid().ToByteArray();
        UpdatedAt = DateTime.UtcNow;

        AddLog(actorId, oldStatus, nextStatus, FinalPriority, FinalPriority, note);
    }

    public void StartRepair(int actorId)
    {
        if (Status != IncidentStatus.Pending)
            throw new DormFixDomainException("Chỉ phiếu đang chờ tiếp nhận mới được chuyển sang đang sửa.");
        TransitionTo(IncidentStatus.InProgress, actorId, "Quản sinh đã tiếp nhận và điều phối phiếu.");
    }

    public void UpdateRepairDetails(int actorId, string? contractorName, string? technicianNote, DateTime? scheduledDate)
    {
        if (Status is IncidentStatus.Fixed or IncidentStatus.Closed)
            throw new DormFixDomainException("Không thể cập nhật lịch sửa cho phiếu đã sửa hoặc đã đóng.");

        var previous = $"{ContractorName}|{ScheduledDate:O}|{TechnicianNote}";
        ContractorName = string.IsNullOrWhiteSpace(contractorName) ? null : contractorName.Trim();
        TechnicianNote = string.IsNullOrWhiteSpace(technicianNote) ? null : technicianNote.Trim();
        ScheduledDate = scheduledDate;
        RowVersion = Guid.NewGuid().ToByteArray();
        UpdatedAt = DateTime.UtcNow;
        AddLog(actorId, Status, Status, FinalPriority, FinalPriority, "Cập nhật điều phối kỹ thuật.");
        var log = StatusLogs.Last();
        log.EventType = "REPAIR_DETAILS";
        log.FieldName = "Contractor/Schedule/Note";
        log.OldValue = previous;
        log.NewValue = $"{ContractorName}|{ScheduledDate:O}|{TechnicianNote}";
    }

    public void MarkFixed(int actorId, string? contractorName, string? technicianNote, DateTime? scheduledDate)
    {
        if (Status != IncidentStatus.InProgress)
            throw new DormFixDomainException("Chỉ phiếu đang sửa mới được đánh dấu đã sửa.");

        ContractorName = string.IsNullOrWhiteSpace(contractorName) ? null : contractorName.Trim();
        TechnicianNote = string.IsNullOrWhiteSpace(technicianNote) ? null : technicianNote.Trim();
        ScheduledDate = scheduledDate;
        FixedAt = DateTime.UtcNow;
        ReviewDeadlineAt = FixedAt.Value.AddHours(48);
        TransitionTo(IncidentStatus.Fixed, actorId, TechnicianNote ?? "Quản sinh đã đánh dấu sự cố đã sửa.");
    }

    public void Close(int actorId, string? note = null)
    {
        if (Status != IncidentStatus.Fixed)
            throw new DormFixDomainException("Chỉ phiếu đã sửa mới được đóng.");
        ClosedAt = DateTime.UtcNow;
        TransitionTo(IncidentStatus.Closed, actorId, note ?? "Phiếu được đóng.");
    }

    public void SubmitRepairFeedback(int actorId, bool accepted, string? feedback)
    {
        if (Status != IncidentStatus.Fixed)
            throw new DormFixDomainException("Sinh viên chỉ có thể nghiệm thu phiếu ở trạng thái đã sửa.");
        if ((!accepted && string.IsNullOrWhiteSpace(feedback)) || (feedback?.Trim().Length ?? 0) > 500)
            throw new DormFixDomainException("Phản hồi chưa đạt phải có từ 1 đến 500 ký tự; phản hồi nghiệm thu đạt tối đa 500 ký tự.");

        StudentFeedback = string.IsNullOrWhiteSpace(feedback) ? null : feedback.Trim();
        if (accepted)
        {
            AcceptedAt = DateTime.UtcNow;
            ClosedAt = AcceptedAt;
            TransitionTo(IncidentStatus.Closed, actorId, StudentFeedback ?? "Sinh viên nghiệm thu đạt.");
        }
        else
        {
            ReviewDeadlineAt = null;
            TransitionTo(IncidentStatus.InProgress, actorId, StudentFeedback);
        }
    }

    public void AutoCloseIfReviewExpired(DateTime nowUtc, int actorId)
    {
        if (Status == IncidentStatus.Fixed && ReviewDeadlineAt.HasValue && ReviewDeadlineAt <= nowUtc)
        {
            ClosedAt = nowUtc;
            TransitionTo(IncidentStatus.Closed, actorId, "Tự động đóng sau 48 giờ không có phản hồi nghiệm thu.");
        }
    }

    /// <summary>
    /// Appends an audit log entry for this incident report.
    /// </summary>
    public void AddLog(
        int actorId,
        IncidentStatus fromStatus,
        IncidentStatus toStatus,
        PriorityLevel fromPriority,
        PriorityLevel toPriority,
        string? note)
    {
        StatusLogs.Add(new ReportStatusLog
        {
            ReportId = Id,
            IncidentReport = this,
            ActorId = actorId,
            FromStatus = fromStatus,
            ToStatus = toStatus,
            FromPriority = fromPriority,
            ToPriority = toPriority,
            Note = note,
            CreatedAt = DateTime.UtcNow
        });
    }

}
