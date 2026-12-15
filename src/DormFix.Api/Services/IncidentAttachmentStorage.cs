using System.Text;
using System.Text.RegularExpressions;

namespace DormFix.Api.Services;

public sealed record StoredIncidentAttachment(string StorageKey, string MediaType, long FileSize);

/// <summary>Stores incident photos and short videos outside the public web root and only returns generated keys.</summary>
public sealed class IncidentAttachmentStorage
{
    public const long MaximumImageBytes = 5 * 1024 * 1024;
    public const long MaximumFileBytes = MaximumImageBytes;
    public const long MaximumVideoBytes = 15 * 1024 * 1024;
    public const long MaximumTotalRequestBytes = 25 * 1024 * 1024;
    public const int MaximumAttachmentCount = 3;
    public const int MaximumVideoCount = 1;

    private static readonly Regex StorageKeyPattern = new(
        "^[0-9]{4}/[0-9]{2}/[0-9]{2}/[a-f0-9]{32}\\.(jpg|png|webp|mp4|mov|webm)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> AllowedMp4Brands = new(StringComparer.Ordinal)
    {
        "isom", "iso2", "iso3", "iso4", "iso5", "iso6",
        "mp41", "mp42", "avc1", "hvc1", "hev1", "M4V ",
        "mmp4", "dash", "msnv", "3gp4", "3gp5", "3gp6",
        "3gp7", "3g2a", "F4V ", "mp71", "nvr1"
    };

    private readonly string _root;
    private readonly CloudinaryMediaStorage? _cloudinary;

    public IncidentAttachmentStorage(
        IWebHostEnvironment environment,
        IConfiguration configuration,
        CloudinaryMediaStorage? cloudinary = null)
    {
        _cloudinary = cloudinary;
        var configuredPath = configuration["Storage:IncidentAttachmentsPath"];
        _root = Path.GetFullPath(string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine(environment.ContentRootPath, "App_Data", "incident-attachments")
            : Path.IsPathRooted(configuredPath) ? configuredPath : Path.Combine(environment.ContentRootPath, configuredPath));
    }

    public static bool IsVideoMediaType(string? mediaType) =>
        !string.IsNullOrWhiteSpace(mediaType)
        && mediaType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Validates count, total size, per-file size, magic bytes, and max-1-video rule before uploading.</summary>
    public static async Task ValidateBatchAsync(IReadOnlyCollection<IFormFile> files, CancellationToken cancellationToken)
    {
        if (files.Count > MaximumAttachmentCount)
            throw new InvalidDataException($"Tối đa {MaximumAttachmentCount} tệp đính kèm (ảnh/video) cho mỗi báo cáo.");

        if (files.Sum(file => file.Length) > MaximumTotalRequestBytes)
            throw new InvalidDataException("Tổng dung lượng tệp đính kèm không được vượt quá 25 MB.");

        var videoCount = 0;
        foreach (var file in files)
        {
            if (file.Length <= 0)
                throw new InvalidDataException("Tệp đính kèm không được rỗng.");
            if (file.Length > MaximumVideoBytes)
                throw new InvalidDataException("Dung lượng mỗi tệp đính kèm vượt quá giới hạn cho phép (ảnh tối đa 5 MB, video tối đa 15 MB).");

            await using var input = file.OpenReadStream();
            var header = new byte[64];
            var read = await input.ReadAsync(header.AsMemory(), cancellationToken);
            var (mediaType, _) = IdentifyMedia(header.AsSpan(0, read));
            if (mediaType is null)
                throw new InvalidDataException("Tệp đính kèm chỉ chấp nhận ảnh (JPEG, PNG, WebP) hoặc video ngắn (MP4, MOV, WebM) hợp lệ.");

            if (IsVideoMediaType(mediaType))
            {
                videoCount++;
                if (videoCount > MaximumVideoCount)
                    throw new InvalidDataException($"Mỗi báo cáo chỉ cho phép tối đa {MaximumVideoCount} video ngắn (tối đa 15 MB).");
            }
            else if (file.Length > MaximumImageBytes)
            {
                throw new InvalidDataException("Mỗi ảnh phải có dung lượng từ 1 byte đến 5 MB.");
            }
        }
    }

    public async Task<StoredIncidentAttachment> SaveAsync(IFormFile file, CancellationToken cancellationToken)
    {
        if (file.Length <= 0)
            throw new InvalidDataException("Tệp đính kèm không được rỗng.");
        if (file.Length > MaximumVideoBytes)
            throw new InvalidDataException("Dung lượng mỗi tệp đính kèm vượt quá giới hạn cho phép (ảnh tối đa 5 MB, video tối đa 15 MB).");

        await using var input = file.OpenReadStream();
        var header = new byte[64];
        var read = await input.ReadAsync(header.AsMemory(), cancellationToken);
        var (mediaType, extension) = IdentifyMedia(header.AsSpan(0, read));
        if (mediaType is null)
            throw new InvalidDataException("Tệp đính kèm chỉ chấp nhận ảnh (JPEG, PNG, WebP) hoặc video ngắn (MP4, MOV, WebM) hợp lệ.");

        var isVideo = IsVideoMediaType(mediaType);
        if (!isVideo && file.Length > MaximumImageBytes)
            throw new InvalidDataException("Mỗi ảnh phải có dung lượng từ 1 byte đến 5 MB.");
        if (isVideo && file.Length > MaximumVideoBytes)
            throw new InvalidDataException("Video báo lỗi chỉ hỗ trợ tối đa 15 MB (khuyến nghị ≤ 20 giây).");

        input.Position = 0;
        if (_cloudinary?.IsConfigured == true)
        {
            var cloudinaryKey = await _cloudinary.UploadAsync(input, mediaType, "incidents", extension!, cancellationToken);
            return new StoredIncidentAttachment(cloudinaryKey, mediaType, file.Length);
        }

        var date = DateTime.UtcNow;
        var relativeKey = $"{date:yyyy/MM/dd}/{Guid.NewGuid():N}.{extension}";
        var fullPath = ResolvePath(relativeKey);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await using (var output = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
        {
            await input.CopyToAsync(output, cancellationToken);
        }

        return new StoredIncidentAttachment(relativeKey, mediaType, file.Length);
    }

    public FileStream? OpenRead(string storageKey)
    {
        var path = ResolvePath(storageKey);
        return File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan) : null;
    }

    public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        if (CloudinaryMediaStorage.IsCloudinaryKey(storageKey))
        {
            return _cloudinary is null
                ? Task.FromResult<Stream?>(null)
                : _cloudinary.OpenReadAsync(storageKey, cancellationToken);
        }

        return Task.FromResult<Stream?>(OpenRead(storageKey));
    }

    public void Delete(string storageKey)
    {
        if (CloudinaryMediaStorage.IsCloudinaryKey(storageKey))
        {
            if (_cloudinary is not null)
                _ = _cloudinary.DeleteAsync(storageKey, CancellationToken.None);
            return;
        }

        var path = ResolvePath(storageKey);
        if (File.Exists(path)) File.Delete(path);
    }

    public Task DeleteAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        if (CloudinaryMediaStorage.IsCloudinaryKey(storageKey))
        {
            return _cloudinary is null
                ? Task.CompletedTask
                : _cloudinary.DeleteAsync(storageKey, cancellationToken);
        }

        Delete(storageKey);
        return Task.CompletedTask;
    }

    private string ResolvePath(string storageKey)
    {
        if (!StorageKeyPattern.IsMatch(storageKey))
            throw new InvalidDataException("Mã lưu trữ tệp đính kèm không hợp lệ.");
        var path = Path.GetFullPath(Path.Combine(_root, storageKey.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Đường dẫn tệp nằm ngoài thư mục lưu trữ.");
        return path;
    }

    public static (string? MediaType, string? Extension) IdentifyMedia(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ("image/jpeg", "jpg");
        if (bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return ("image/png", "png");
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8))
            return ("image/webp", "webp");

        // ISO Base Media File Format (MP4 / QuickTime MOV): box type "ftyp" at offset 4..8.
        if (bytes.Length >= 12 && bytes[4..8].SequenceEqual("ftyp"u8))
        {
            var majorBrand = Encoding.ASCII.GetString(bytes[8..12]);
            if (string.Equals(majorBrand, "qt  ", StringComparison.Ordinal))
                return ("video/quicktime", "mov");
            if (AllowedMp4Brands.Contains(majorBrand))
                return ("video/mp4", "mp4");
        }

        // WebM (EBML header 0x1A 0x45 0xDF 0xA3 + "webm" DocType inside the initial EBML header).
        if (bytes.Length >= 12
            && bytes[0] == 0x1A && bytes[1] == 0x45 && bytes[2] == 0xDF && bytes[3] == 0xA3
            && bytes.IndexOf("webm"u8) >= 0)
        {
            return ("video/webm", "webm");
        }

        return (null, null);
    }
}
