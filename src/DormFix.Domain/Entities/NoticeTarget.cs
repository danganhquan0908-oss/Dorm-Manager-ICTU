namespace DormFix.Domain.Entities;

/// <summary>
/// Exclusive target mapping pointing to either a Building (TargetScope = BUILDINGS) or a Room (TargetScope = ROOMS),
/// never both and never neither.
/// </summary>
public class NoticeTarget
{
    public int Id { get; set; }
    public Guid OperationalNoticeId { get; set; }
    public OperationalNotice? Notice { get; set; }
    public int? BuildingId { get; set; }
    public Building? Building { get; set; }
    public int? RoomId { get; set; }
    public Room? Room { get; set; }
}
