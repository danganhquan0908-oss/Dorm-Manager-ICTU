using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

/// <summary>
/// User account entity representing Students or Wardens.
/// </summary>
public class User
{
    public int Id { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public UserRole Role { get; set; } = UserRole.Student;
    public UserStatus Status { get; set; } = UserStatus.Active;
    public bool MustChangePassword { get; set; }
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
    public Gender? Gender { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public int? RoomId { get; set; }
    public Room? Room { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Nationality { get; set; }
    public string? Cccd { get; set; }
    public string? Hometown { get; set; }
    public string? Ethnicity { get; set; }
    public string? ParentName { get; set; }
    public string? ParentPhone { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<RoomAssignment> RoomAssignments { get; set; } = new List<RoomAssignment>();
    public ICollection<IncidentReport> ReportedIncidents { get; set; } = new List<IncidentReport>();
    public ICollection<ReportStatusLog> HandledStatusLogs { get; set; } = new List<ReportStatusLog>();
    public ICollection<SosAlert> TriggeredSosAlerts { get; set; } = new List<SosAlert>();
}
