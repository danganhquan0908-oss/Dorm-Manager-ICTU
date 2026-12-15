using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DormFix.Api.Services;

public sealed class CloudinaryUploadException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// Persists private images and short incident videos to Cloudinary using signed REST API calls
/// (authenticated delivery type) so uploads survive ephemeral container restarts on hosts like Render Free.
/// </summary>
public sealed class CloudinaryMediaStorage
{
    public const string HttpClientName = "CloudinaryMedia";
    public const string KeyPrefix = "cld:";
    public const string VideoKeyPrefix = "cld:video:";
    private static readonly Regex CloudinaryImageKeyPattern = new(
        @"^cld:v(?<version>[0-9]+)/(?<publicId>[A-Za-z0-9/_-]+)\.(?<format>jpg|jpeg|png|webp)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CloudinaryVideoKeyPattern = new(
        @"^cld:video:v(?<version>[0-9]+)/(?<publicId>[A-Za-z0-9/_-]+)\.(?<format>mp4|mov|webm)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<CloudinaryMediaStorage>? _logger;
    private readonly string _cloudName;
    private readonly string _apiKey;
    private readonly string _apiSecret;
    private readonly string _baseFolder;

    public CloudinaryMediaStorage(
        IConfiguration configuration,
        IHttpClientFactory httpClientFactory,
        ILogger<CloudinaryMediaStorage>? logger = null)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;

        var cloudName = configuration["Cloudinary:CloudName"]?.Trim() ?? string.Empty;
        var apiKey = configuration["Cloudinary:ApiKey"]?.Trim() ?? string.Empty;
        var apiSecret = configuration["Cloudinary:ApiSecret"]?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(cloudName)
            || string.IsNullOrWhiteSpace(apiKey)
            || string.IsNullOrWhiteSpace(apiSecret))
        {
            var rawUrl = configuration["Cloudinary:Url"] ?? configuration["CLOUDINARY_URL"];
            if (TryParseCloudinaryUrl(rawUrl, out var parsedCloud, out var parsedKey, out var parsedSecret))
            {
                cloudName = string.IsNullOrWhiteSpace(cloudName) ? parsedCloud : cloudName;
                apiKey = string.IsNullOrWhiteSpace(apiKey) ? parsedKey : apiKey;
                apiSecret = string.IsNullOrWhiteSpace(apiSecret) ? parsedSecret : apiSecret;
            }
        }

        _cloudName = cloudName;
        _apiKey = apiKey;
        _apiSecret = apiSecret;

        var rawFolder = configuration["Cloudinary:Folder"]?.Trim().Trim('/') ?? "dormfix-ktx";
        _baseFolder = Regex.Replace(rawFolder, @"[^A-Za-z0-9/_-]", string.Empty);
        if (string.IsNullOrWhiteSpace(_baseFolder))
            _baseFolder = "dormfix-ktx";
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_cloudName)
        && !string.IsNullOrWhiteSpace(_apiKey)
        && !string.IsNullOrWhiteSpace(_apiSecret);

    public static bool IsCloudinaryKey(string? storageKey) =>
        !string.IsNullOrWhiteSpace(storageKey)
        && storageKey.StartsWith(KeyPrefix, StringComparison.Ordinal);

    public static bool TryParseCloudinaryUrl(
        string? rawUrl,
        out string cloudName,
        out string apiKey,
        out string apiSecret)
    {
        cloudName = string.Empty;
        apiKey = string.Empty;
        apiSecret = string.Empty;
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, "cloudinary", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(uri.Host)
            || string.IsNullOrWhiteSpace(uri.UserInfo))
            return false;

        var parts = uri.UserInfo.Split(':', 2);
        if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
            return false;

        apiKey = Uri.UnescapeDataString(parts[0]);
        apiSecret = Uri.UnescapeDataString(parts[1]);
        cloudName = uri.Host;
        return true;
    }

    public async Task<string> UploadAsync(
        Stream mediaStream,
        string mediaType,
        string subFolder,
        string extension,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();

        var isVideo = mediaType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);
        var resourceType = isVideo ? "video" : "image";
        var safeSubFolder = Regex.Replace(subFolder.Trim().Trim('/'), @"[^A-Za-z0-9/_-]", string.Empty);
        var folder = string.IsNullOrWhiteSpace(safeSubFolder) ? _baseFolder : $"{_baseFolder}/{safeSubFolder}";
        var date = DateTime.UtcNow;
        var publicId = $"{date:yyyy/MM/dd}/{Guid.NewGuid():N}";
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        var signedParams = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["folder"] = folder,
            ["public_id"] = publicId,
            ["timestamp"] = timestamp,
            ["type"] = "authenticated"
        };
        var signature = ComputeApiSignature(signedParams, _apiSecret);

        using var form = new MultipartFormDataContent();
        var fileContent = new StreamContent(mediaStream);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        form.Add(fileContent, "file", $"upload.{extension}");
        form.Add(new StringContent(_apiKey), "api_key");
        form.Add(new StringContent(folder), "folder");
        form.Add(new StringContent(publicId), "public_id");
        form.Add(new StringContent(timestamp), "timestamp");
        form.Add(new StringContent("authenticated"), "type");
        form.Add(new StringContent(signature), "signature");

        var uploadUri = $"https://api.cloudinary.com/v1_1/{Uri.EscapeDataString(_cloudName)}/{resourceType}/upload";
        var client = _httpClientFactory.CreateClient(HttpClientName);

        HttpResponseMessage response;
        try
        {
            response = await client.PostAsync(uploadUri, form, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger?.LogError(ex, "Cloudinary {ResourceType} upload request failed for folder {Folder}.", resourceType, folder);
            throw new CloudinaryUploadException("Không thể kết nối dịch vụ lưu trữ tệp đính kèm. Vui lòng thử lại sau.", ex);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogError("Cloudinary {ResourceType} upload failed with HTTP {StatusCode}: {Body}", resourceType, (int)response.StatusCode, body);
                throw new CloudinaryUploadException("Tải tệp lên dịch vụ lưu trữ thất bại. Vui lòng kiểm tra cấu hình Cloudinary hoặc thử lại sau.");
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var returnedPublicId = root.GetProperty("public_id").GetString();
                var returnedFormat = root.TryGetProperty("format", out var formatEl) && !string.IsNullOrWhiteSpace(formatEl.GetString())
                    ? formatEl.GetString()!.Trim().ToLowerInvariant()
                    : extension.ToLowerInvariant();
                var version = root.TryGetProperty("version", out var versionEl) && versionEl.TryGetInt64(out var parsedVersion) && parsedVersion > 0
                    ? parsedVersion
                    : 1L;

                if (string.IsNullOrWhiteSpace(returnedPublicId))
                    throw new CloudinaryUploadException("Dịch vụ lưu trữ không trả về mã tệp hợp lệ.");

                var prefix = isVideo ? VideoKeyPrefix : KeyPrefix;
                var storageKey = $"{prefix}v{version}/{returnedPublicId}.{returnedFormat}";
                if (!TryParseStorageKey(storageKey, out _, out _, out _, out _))
                    throw new CloudinaryUploadException("Mã tệp trả về từ Cloudinary không hợp lệ.");

                return storageKey;
            }
            catch (CloudinaryUploadException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to parse Cloudinary upload JSON response.");
                throw new CloudinaryUploadException("Không thể đọc phản hồi từ dịch vụ lưu trữ tệp đính kèm.", ex);
            }
        }
    }

    public async Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken)
    {
        if (!TryParseStorageKey(storageKey, out var resourceType, out var version, out var publicId, out var format))
            throw new InvalidDataException("Mã lưu trữ tệp Cloudinary không hợp lệ.");

        if (!IsConfigured)
            return null;

        var client = _httpClientFactory.CreateClient(HttpClientName);
        var deliveryUrl = BuildSignedAuthenticatedDeliveryUrl(_cloudName, _apiSecret, version, publicId, format, resourceType);
        var deliveryResponse = await SendGetAsync(client, deliveryUrl, cancellationToken);
        if (deliveryResponse is not null && deliveryResponse.IsSuccessStatusCode)
        {
            var stream = await deliveryResponse.Content.ReadAsStreamAsync(cancellationToken);
            return new DisposingStream(stream, deliveryResponse);
        }

        var deliveryStatus = deliveryResponse?.StatusCode;
        deliveryResponse?.Dispose();

        // Fallback to Cloudinary's signed private download API if CDN delivery signature differs or is blocked.
        if (deliveryStatus is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            var downloadUrl = BuildSignedPrivateDownloadUrl(_cloudName, _apiKey, _apiSecret, publicId, format, resourceType: resourceType);
            var downloadResponse = await SendGetAsync(client, downloadUrl, cancellationToken);
            if (downloadResponse is not null && downloadResponse.IsSuccessStatusCode)
            {
                var stream = await downloadResponse.Content.ReadAsStreamAsync(cancellationToken);
                return new DisposingStream(stream, downloadResponse);
            }
            downloadResponse?.Dispose();
        }

        return null;
    }

    public async Task DeleteAsync(string storageKey, CancellationToken cancellationToken)
    {
        if (!IsConfigured || !TryParseStorageKey(storageKey, out var resourceType, out _, out var publicId, out _))
            return;

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signedParams = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["public_id"] = publicId,
            ["timestamp"] = timestamp,
            ["type"] = "authenticated"
        };
        var signature = ComputeApiSignature(signedParams, _apiSecret);

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["api_key"] = _apiKey,
            ["public_id"] = publicId,
            ["timestamp"] = timestamp,
            ["type"] = "authenticated",
            ["signature"] = signature
        });

        var destroyUri = $"https://api.cloudinary.com/v1_1/{Uri.EscapeDataString(_cloudName)}/{resourceType}/destroy";
        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.PostAsync(destroyUri, content, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogWarning("Cloudinary {ResourceType} destroy returned HTTP {StatusCode} for {PublicId}.", resourceType, (int)response.StatusCode, publicId);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Cloudinary {ResourceType} destroy failed for {PublicId}.", resourceType, publicId);
        }
    }

    public static bool TryParseStorageKey(string storageKey, out long version, out string publicId, out string format) =>
        TryParseStorageKey(storageKey, out _, out version, out publicId, out format);

    public static bool TryParseStorageKey(
        string storageKey,
        out string resourceType,
        out long version,
        out string publicId,
        out string format)
    {
        resourceType = string.Empty;
        version = 0;
        publicId = string.Empty;
        format = string.Empty;
        if (string.IsNullOrWhiteSpace(storageKey)) return false;

        var trimmed = storageKey.Trim();
        Match match;
        if (trimmed.StartsWith(VideoKeyPrefix, StringComparison.Ordinal))
        {
            match = CloudinaryVideoKeyPattern.Match(trimmed);
            resourceType = "video";
        }
        else
        {
            match = CloudinaryImageKeyPattern.Match(trimmed);
            resourceType = "image";
        }

        if (!match.Success)
        {
            resourceType = string.Empty;
            return false;
        }
        if (!long.TryParse(match.Groups["version"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out version))
        {
            resourceType = string.Empty;
            return false;
        }

        publicId = match.Groups["publicId"].Value;
        format = match.Groups["format"].Value;
        if (publicId.Contains("..", StringComparison.Ordinal))
        {
            resourceType = string.Empty;
            return false;
        }

        return true;
    }

    public static string ComputeApiSignature(SortedDictionary<string, string> parameters, string apiSecret)
    {
        var payload = string.Join("&", parameters.Select(kvp => $"{kvp.Key}={kvp.Value}")) + apiSecret;
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string ComputeDeliverySignature(string pathAfterVersion, string apiSecret)
    {
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(pathAfterVersion + apiSecret));
        var base64Url = Convert.ToBase64String(hash)
            .Replace('+', '-')
            .Replace('/', '_');
        return base64Url[..8];
    }

    public static string BuildSignedAuthenticatedDeliveryUrl(
        string cloudName,
        string apiSecret,
        long version,
        string publicId,
        string format,
        string resourceType = "image")
    {
        var normalizedType = string.Equals(resourceType, "video", StringComparison.OrdinalIgnoreCase) ? "video" : "image";
        var assetPath = $"{publicId}.{format}";
        var sig8 = ComputeDeliverySignature(assetPath, apiSecret);
        return $"https://res.cloudinary.com/{Uri.EscapeDataString(cloudName)}/{normalizedType}/authenticated/s--{sig8}--/v{version}/{assetPath}";
    }

    public static string BuildSignedPrivateDownloadUrl(
        string cloudName,
        string apiKey,
        string apiSecret,
        string publicId,
        string format,
        long? unixTimestamp = null,
        string resourceType = "image")
    {
        var normalizedType = string.Equals(resourceType, "video", StringComparison.OrdinalIgnoreCase) ? "video" : "image";
        var timestamp = (unixTimestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(CultureInfo.InvariantCulture);
        var signedParams = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["format"] = format,
            ["public_id"] = publicId,
            ["timestamp"] = timestamp,
            ["type"] = "authenticated"
        };
        var signature = ComputeApiSignature(signedParams, apiSecret);
        return $"https://api.cloudinary.com/v1_1/{Uri.EscapeDataString(cloudName)}/{normalizedType}/download"
            + $"?api_key={Uri.EscapeDataString(apiKey)}"
            + $"&format={Uri.EscapeDataString(format)}"
            + $"&public_id={Uri.EscapeDataString(publicId)}"
            + $"&signature={Uri.EscapeDataString(signature)}"
            + $"&timestamp={Uri.EscapeDataString(timestamp)}"
            + "&type=authenticated";
    }

    private async Task<HttpResponseMessage?> SendGetAsync(HttpClient client, string url, CancellationToken cancellationToken)
    {
        try
        {
            return await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger?.LogWarning(ex, "Cloudinary image fetch failed.");
            return null;
        }
    }

    private void EnsureConfigured()
    {
        if (!IsConfigured)
            throw new InvalidOperationException("Cloudinary chưa được cấu hình (thiếu CloudName, ApiKey hoặc ApiSecret).");
    }

    private sealed class DisposingStream(Stream inner, IDisposable owner) : Stream
    {
        private bool _disposed;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                _disposed = true;
                inner.Dispose();
                owner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                await inner.DisposeAsync();
                owner.Dispose();
            }
            await base.DisposeAsync();
        }
    }
}
