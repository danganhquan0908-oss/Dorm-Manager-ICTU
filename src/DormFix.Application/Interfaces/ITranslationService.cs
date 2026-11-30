namespace DormFix.Application.Interfaces;

public sealed record TranslationProviderResult(string TranslatedTitle, string TranslatedContent);

/// <summary>
/// Private/locally-hosted translation provider boundary for on-demand operational notice translation (FR-025, T067).
/// Must never transmit notice content to external/public third-party AI services.
/// </summary>
public interface ITranslationService
{
    bool IsAvailable { get; }
    bool IsPrivateProviderApproved { get; }
    string ProviderName { get; }

    Task<TranslationProviderResult> TranslateAsync(
        string vietnameseTitle,
        string vietnameseContent,
        string targetLanguage,
        CancellationToken cancellationToken = default);
}
