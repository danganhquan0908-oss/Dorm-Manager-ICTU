using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

public class RoomAssignment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string StudentMssv { get; set; } = string.Empty;
    public User? Student { get; set; }
    public int RoomId { get; set; }
    public Room? Room { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public RoomAssignmentStatus Status { get; set; } = RoomAssignmentStatus.Active;
    public string? CheckoutInspectionNote { get; set; }
}
