using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DormFix.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DormFix.Infrastructure.Services;

/// <summary>
/// Locally hosted / private on-premise translation provider (LibreTranslate-compatible HTTP API).
/// Strictly enforces the FR-025 / T066 privacy boundary: refuses all external/public hosts and stays disabled
/// until both Translation:Enabled and Translation:ProviderApproved are explicitly true.
/// </summary>
public sealed class PrivateNoticeTranslationProvider : ITranslationService
{
    public const string HttpClientName = "DormFixPrivateTranslation";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<PrivateNoticeTranslationProvider>? _logger;
    private readonly bool _enabled;
    private readonly bool _providerApproved;
    private readonly Uri? _privateEndpoint;
    private readonly string? _apiKey;
    private readonly TimeSpan _timeout;

    public PrivateNoticeTranslationProvider(
        IConfiguration configuration,
        IHttpClientFactory httpClientFactory,
        ILogger<PrivateNoticeTranslationProvider>? logger = null)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;

        var section = configuration.GetSection("Translation");
        _enabled = bool.TryParse(section["Enabled"], out var enabled) && enabled;
        _providerApproved = bool.TryParse(section["ProviderApproved"], out var approved) && approved;
        _apiKey = section["ApiKey"];
        var timeoutSeconds = int.TryParse(section["TimeoutSeconds"], out var sec) && sec is >= 1 and <= 30 ? sec : 8;
        _timeout = TimeSpan.FromSeconds(timeoutSeconds);

        var rawUrl = section["PrivateEndpointUrl"]?.Trim();
        if (!string.IsNullOrWhiteSpace(rawUrl)
            && Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsed)
            && IsApprovedPrivateEndpoint(parsed))
        {
            _privateEndpoint = parsed;
        }
        else if (!string.IsNullOrWhiteSpace(rawUrl))
        {
            _logger?.LogWarning(
                "Rejected Translation:PrivateEndpointUrl because host is not a locally hosted or private RFC-1918 endpoint (FR-025 privacy boundary).");
        }
    }

    public bool IsPrivateProviderApproved => _providerApproved;

    public bool IsAvailable => _enabled && _providerApproved && _privateEndpoint is not null;

    public string ProviderName => IsAvailable ? "LocalPrivateTranslation" : "DisabledUntilPrivateProviderApproved";

    public static bool IsApprovedPrivateEndpoint(Uri uri)
    {
        if (uri.Scheme is not ("http" or "https"))
            return false;

        var host = uri.Host.Trim().ToLowerInvariant();
        if (host is "localhost" or "127.0.0.1" or "::1"
            || host.EndsWith(".local", StringComparison.Ordinal)
            || host.EndsWith(".internal", StringComparison.Ordinal))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            if (IPAddress.IsLoopback(ip))
                return true;

            var bytes = ip.GetAddressBytes();
            if (bytes.Length == 4)
            {
                // RFC 1918 private ranges: 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16
                return bytes[0] == 10
                    || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                    || (bytes[0] == 192 && bytes[1] == 168);
            }
        }

        return false;
    }

    public async Task<TranslationProviderResult> TranslateAsync(
        string vietnameseTitle,
        string vietnameseContent,
        string targetLanguage,
        CancellationToken cancellationToken = default)
    {
        if (!IsAvailable || _privateEndpoint is null)
            throw new InvalidOperationException("Nhà cung cấp dịch nội bộ chưa được kích hoạt hoặc chưa được phê duyệt.");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_timeout);

        var client = _httpClientFactory.CreateClient(HttpClientName);
        var translatedTitle = await TranslateSegmentAsync(client, vietnameseTitle, targetLanguage, cts.Token);
        var translatedContent = await TranslateSegmentAsync(client, vietnameseContent, targetLanguage, cts.Token);
        return new TranslationProviderResult(translatedTitle, translatedContent);
    }

    private async Task<string> TranslateSegmentAsync(HttpClient client, string text, string targetLanguage, CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>
        {
            ["q"] = text,
            ["source"] = "vi",
            ["target"] = targetLanguage,
            ["format"] = "text"
        };
        if (!string.IsNullOrWhiteSpace(_apiKey))
            payload["api_key"] = _apiKey;

        using var response = await client.PostAsJsonAsync(_privateEndpoint, payload, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (doc.RootElement.TryGetProperty("translatedText", out var textEl) && textEl.ValueKind == JsonValueKind.String)
        {
            return textEl.GetString() ?? string.Empty;
        }

        throw new InvalidOperationException("Phản hồi từ nhà cung cấp dịch nội bộ không chứa trường translatedText.");
    }
}
