using System.Text.RegularExpressions;
using DormFix.Application.DTOs.Notices;
using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Application.Services;

/// <summary>
/// Guarded on-demand translation service for operational notices (lo, km, en) using ONLY an approved private/local provider (FR-025, T067).
/// Preserves building codes, room codes, dates, times, hotlines, and metrics, caches by (NoticeId, NoticeVersion, Language),
/// and always returns the unchanged Vietnamese source when unavailable or on error.
/// </summary>
public sealed partial class NoticeTranslationService(
    IDormFixDbContext context,
    ITranslationService translationService,
    NoticeService noticeService)
{
    private readonly IDormFixDbContext _context = context;
    private readonly ITranslationService _translationService = translationService;
    private readonly NoticeService _noticeService = noticeService;

    // Preserves building-room codes (A2-101), room prefixes (P.402/P402), building codes (A1..A11),
    // dates (28/11/2026 or 2026-11-28), times (17:00), hotlines/phones (+84.../09...), and numeric metrics (50 kWh, 12 m³, 80.000đ, 48h).
    [GeneratedRegex(
        @"(?:\bA(?:1[01]|[1-9])-[A-Za-z0-9.]+\b)|(?:\bP\.?\d+[A-Za-z0-9]*\b)|(?:\bA(?:1[01]|[1-9])\b)|(?:\b\d{4}-\d{2}-\d{2}\b)|(?:\b\d{1,2}/\d{1,2}/\d{2,4}\b)|(?:\b\d{1,2}:\d{2}\b)|(?:\+84\d{8,10}\b|\b0\d{8,10}\b|\b11[345]\b|\b1900\d{4,6}\b)|(?:\b\d+(?:[.,]\d+)?\s*(?:kWh|m3|m³|VND|VNĐ|đ|%|h|giờ|phút)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProtectedTokenRegex();

    public static (string MaskedText, IReadOnlyList<string> Tokens) MaskProtectedTokens(string input)
    {
        if (string.IsNullOrEmpty(input))
            return (string.Empty, []);

        var tokens = new List<string>();
        var masked = ProtectedTokenRegex().Replace(input, match =>
        {
            var index = tokens.Count;
            tokens.Add(match.Value);
            return $"__DFTOK_{index}__";
        });

        return (masked, tokens);
    }

    public static string RestoreProtectedTokens(string translated, IReadOnlyList<string> tokens)
    {
        if (string.IsNullOrEmpty(translated) || tokens.Count == 0)
            return translated;

        var result = translated;
        for (var i = 0; i < tokens.Count; i++)
        {
            var placeholder = $"__DFTOK_{i}__";
            result = Regex.Replace(result, Regex.Escape(placeholder), tokens[i], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        return result;
    }

    public async Task<TranslatedNoticeDto> TranslateNoticeAsync(
        Guid noticeId,
        string targetLanguage,
        string? callerStudentCode,
        UserRole callerRole,
        DateTime? nowUtcOverride = null,
        CancellationToken cancellationToken = default)
    {
        var lang = (targetLanguage ?? string.Empty).Trim().ToLowerInvariant();
        if (!NoticeTranslationLanguages.AllowedLanguages.Contains(lang))
            throw new ArgumentException("Ngôn ngữ dịch không được hỗ trợ. Chỉ chấp nhận: lo (Lào), km (Khmer), en (Tiếng Anh).");

        var notice = await _context.OperationalNotices
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == noticeId, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy thông báo vận hành.");

        // Enforce audience visibility boundary: students can ONLY translate notices visible in their own active/history scope
        if (callerRole == UserRole.Student)
        {
            if (string.IsNullOrWhiteSpace(callerStudentCode)
                || !await _noticeService.CanStudentViewNoticeAsync(callerStudentCode, noticeId, nowUtcOverride, cancellationToken))
            {
                throw new UnauthorizedAccessException("Sinh viên không có quyền xem hoặc dịch thông báo ngoài phạm vi cư trú của mình.");
            }
        }
        else if (callerRole != UserRole.Warden && callerRole != UserRole.SuperAdmin)
        {
            throw new UnauthorizedAccessException("Vai trò hiện tại không thuộc phạm vi xem thông báo vận hành KTX.");
        }

        // Check internal versioned cache first
        var cached = await _context.NoticeTranslations
            .AsNoTracking()
            .FirstOrDefaultAsync(t =>
                t.OperationalNoticeId == notice.Id
                && t.NoticeVersion == notice.Version
                && t.Language == lang, cancellationToken);

        if (cached is not null)
        {
            return new TranslatedNoticeDto
            {
                NoticeId = notice.Id,
                NoticeVersion = notice.Version,
                TargetLanguage = lang,
                OriginalTitle = notice.Title,
                OriginalContent = notice.Content,
                TranslatedTitle = cached.TranslatedTitle,
                TranslatedContent = cached.TranslatedContent,
                TranslationAvailable = true,
                FromCache = true,
                ProviderName = _translationService.ProviderName
            };
        }

        // Guarded gate: keep translation unavailable until an approved local/private provider is enabled
        if (!_translationService.IsAvailable)
        {
            return BuildUnavailableFallback(
                notice,
                lang,
                "Chức năng dịch đa ngôn ngữ tạm thời chưa khả dụng do chưa có nhà cung cấp nội bộ/riêng tư được phê duyệt. Bản gốc tiếng Việt vẫn giữ nguyên.");
        }

        try
        {
            var (maskedTitle, titleTokens) = MaskProtectedTokens(notice.Title);
            var (maskedContent, contentTokens) = MaskProtectedTokens(notice.Content);

            var translated = await _translationService.TranslateAsync(maskedTitle, maskedContent, lang, cancellationToken);
            if (string.IsNullOrWhiteSpace(translated.TranslatedTitle) || string.IsNullOrWhiteSpace(translated.TranslatedContent))
            {
                return BuildUnavailableFallback(
                    notice,
                    lang,
                    "Nhà cung cấp dịch nội bộ không trả về nội dung hợp lệ. Bản gốc tiếng Việt vẫn giữ nguyên.");
            }

            var restoredTitle = RestoreProtectedTokens(translated.TranslatedTitle.Trim(), titleTokens);
            var restoredContent = RestoreProtectedTokens(translated.TranslatedContent.Trim(), contentTokens);

            if (restoredTitle.Length > 200)
                restoredTitle = restoredTitle[..200];

            var cacheRow = new NoticeTranslation
            {
                Id = Guid.NewGuid(),
                OperationalNoticeId = notice.Id,
                NoticeVersion = notice.Version,
                Language = lang,
                TranslatedTitle = restoredTitle,
                TranslatedContent = restoredContent,
                CreatedAt = DateTime.UtcNow
            };

            try
            {
                await _context.AddAsync(cacheRow, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Concurrent cache write for the same (NoticeId, Version, Language) is safe to ignore
            }

            return new TranslatedNoticeDto
            {
                NoticeId = notice.Id,
                NoticeVersion = notice.Version,
                TargetLanguage = lang,
                OriginalTitle = notice.Title,
                OriginalContent = notice.Content,
                TranslatedTitle = restoredTitle,
                TranslatedContent = restoredContent,
                TranslationAvailable = true,
                FromCache = false,
                ProviderName = _translationService.ProviderName
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return BuildUnavailableFallback(
                notice,
                lang,
                "Dịch vụ dịch nội bộ tạm thời gặp lỗi hoặc quá thời gian phản hồi. Bản gốc tiếng Việt vẫn giữ nguyên.");
        }
    }

    private TranslatedNoticeDto BuildUnavailableFallback(OperationalNotice notice, string lang, string message) => new()
    {
        NoticeId = notice.Id,
        NoticeVersion = notice.Version,
        TargetLanguage = lang,
        OriginalTitle = notice.Title,
        OriginalContent = notice.Content,
        TranslatedTitle = null,
        TranslatedContent = null,
        TranslationAvailable = false,
        FromCache = false,
        ProviderName = _translationService.ProviderName,
        Message = message
    };
}
