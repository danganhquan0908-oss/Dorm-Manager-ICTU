using System.ComponentModel.DataAnnotations;
using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Notices;

public sealed class UpsertOperationalNoticeRequest
{
    [Required]
    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    [Required]
    [MaxLength(10000)]
    public string Content { get; set; } = string.Empty;

    [Required]
    [MaxLength(30)]
    public string Category { get; set; } = NoticeCategoryConstants.Inspection;

    [Range(1, 2)]
    public int Priority { get; set; } = (int)NoticePriority.GeneralP2;

    /// <summary>
    /// Mutually exclusive target mode: ALL | BUILDINGS | ROOMS.
    /// </summary>
    [Required]
    [MaxLength(20)]
    public string TargetScope { get; set; } = "ALL";

    public List<string>? TargetBuildings { get; set; }

    public List<int>? TargetRoomIds { get; set; }

    public DateTime? ExpectedEndAt { get; set; }
}

public sealed class NoticeRoomTargetDto
{
    public int RoomId { get; set; }
    public string BuildingCode { get; set; } = string.Empty;
    public string RoomNumber { get; set; } = string.Empty;
}

public sealed class OperationalNoticeDto
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string CategoryLabel => Category switch
    {
        NoticeCategoryConstants.WaterOutage => "Mất nước / Cắt nước",
        NoticeCategoryConstants.Inspection => "Kiểm tra KTX / PCCC",
        NoticeCategoryConstants.Event => "Sự kiện vận hành",
        NoticeCategoryConstants.UtilityDeadline => "Hạn đóng điện nước",
        NoticeCategoryConstants.ParkingDeadline => "Hạn gia hạn vé xe",
        _ => Category
    };
    public NoticePriority Priority { get; set; }
    public string TargetScope { get; set; } = "ALL";
    public List<string> TargetBuildings { get; set; } = [];
    public List<NoticeRoomTargetDto> TargetRooms { get; set; } = [];
    public string TargetSummary { get; set; } = "Toàn KTX (A1–A11)";
    public DateTime CreatedAt { get; set; }
    public DateTime? EditedAt { get; set; }
    public DateTime? ExpectedEndAt { get; set; }
    public DateTime? WaterRestoredAt { get; set; }
    public bool IsActive { get; set; }
    public string StatusLabel => IsActive ? "ACTIVE" : "ARCHIVED";
    public int Version { get; set; }
    public int CreatedBy { get; set; }
    public string CreatedByName { get; set; } = string.Empty;
    public bool TranslationAvailable { get; set; }
}

public sealed class TranslateNoticeRequest
{
    [Required]
    [MaxLength(5)]
    public string TargetLanguage { get; set; } = NoticeTranslationLanguages.English;
}

public sealed class TranslatedNoticeDto
{
    public Guid NoticeId { get; set; }
    public int NoticeVersion { get; set; }
    public string TargetLanguage { get; set; } = string.Empty;
    public string OriginalTitle { get; set; } = string.Empty;
    public string OriginalContent { get; set; } = string.Empty;
    public string? TranslatedTitle { get; set; }
    public string? TranslatedContent { get; set; }
    public bool TranslationAvailable { get; set; }
    public bool FromCache { get; set; }
    public string ProviderName { get; set; } = string.Empty;
    public string? Message { get; set; }
}
