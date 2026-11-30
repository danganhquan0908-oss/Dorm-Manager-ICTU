namespace DormFix.Domain.Entities;

/// <summary>
/// Internal versioned cache for on-demand operational notice translations (lo, km, en) produced by an approved private provider.
/// </summary>
public class NoticeTranslation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OperationalNoticeId { get; set; }
    public OperationalNotice? Notice { get; set; }
    public int NoticeVersion { get; set; }
    public string Language { get; set; } = string.Empty;
    public string TranslatedTitle { get; set; } = string.Empty;
    public string TranslatedContent { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
