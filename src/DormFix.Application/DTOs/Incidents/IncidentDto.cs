using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Incidents;

/// <summary>
/// Data transfer object representing an incident report ticket.
/// </summary>
public class IncidentDto
{
    public int Id { get; set; }
    public string TicketCode { get; set; } = string.Empty;

    public int RoomId { get; set; }
    public string? RoomNumber { get; set; }
    public int? Floor { get; set; }
    public string? BuildingCode { get; set; }
    public string? BuildingName { get; set; }

    public int ReporterId { get; set; }
    public string? ReporterName { get; set; }
    public string? ReporterStudentCode { get; set; }
    public string? ReporterPhone { get; set; }

    public int CategoryId { get; set; }
    public string? CategoryName { get; set; }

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

    public PriorityLevel AutoPriority { get; set; }
    public PriorityLevel FinalPriority { get; set; }
    public IncidentStatus Status { get; set; }

    public string PriorityLabel => FinalPriority switch
    {
        PriorityLevel.Critical => "Nguy hiểm (Đỏ)",
        PriorityLevel.High => "Ưu tiên (Cam)",
        _ => "Bình thường (Xanh)"
    };

    public string StatusLabel => Status switch
    {
        IncidentStatus.Pending => "Chờ tiếp nhận",
        IncidentStatus.Processing => "Đang sửa",
        IncidentStatus.Completed => "Đã sửa",
        IncidentStatus.Closed => "Đã đóng",
        IncidentStatus.Rejected => "Từ chối",
        _ => Status.ToString()
    };

    public bool IsEmergency { get; set; }
    public string RowVersion { get; set; } = string.Empty; // Base64 concurrency token
    public int? MergedIntoId { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    public List<ReportAttachmentDto> Attachments { get; set; } = new();
    public List<ReportStatusLogDto> StatusLogs { get; set; } = new();
}
