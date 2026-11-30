using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

/// <summary>
/// Plain-text dormitory operational notice targeting one mutually exclusive scope (ALL, BUILDINGS, or ROOMS).
/// Editable only while ACTIVE (IsActive = true); locked permanently read-only once ARCHIVED (IsActive = false).
/// Contains zero read-tracking, view-count, reaction, or push-notification fields (FR-022..FR-024).
/// </summary>
public class OperationalNotice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public NoticePriority Priority { get; set; } = NoticePriority.GeneralP2;
    public NoticeTargetScope TargetScope { get; set; } = NoticeTargetScope.All;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool IsActive { get; set; } = true;
    public int CreatedBy { get; set; }
    public User? Publisher { get; set; }
    public string Category { get; set; } = NoticeCategoryConstants.Inspection;
    public DateTime? ExpectedEndAt { get; set; }
    public DateTime? WaterRestoredAt { get; set; }
    public DateTime? EditedAt { get; set; }
    public int Version { get; set; } = 1;

    public ICollection<NoticeTarget> Targets { get; set; } = new List<NoticeTarget>();
    public ICollection<NoticeTranslation> Translations { get; set; } = new List<NoticeTranslation>();
}
