using System.Text.RegularExpressions;

namespace DormFix.Api.Services;

public sealed record StoredParkingEvidence(string StorageKey, string MediaType, long FileSize);

/// <summary>
/// Stores vehicle registration (cà-vẹt) evidence images outside the public web root and validates magic bytes.
/// </summary>
public sealed class ParkingEvidenceStorage
{
    public const long MaximumFileBytes = 10 * 1024 * 1024;
    private static readonly Regex StorageKeyPattern = new("^[0-9]{4}/[0-9]{2}/[0-9]{2}/[a-f0-9]{32}\\.(jpg|png|webp)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly string _root;
    private readonly CloudinaryMediaStorage? _cloudinary;

    public ParkingEvidenceStorage(
        IWebHostEnvironment environment,
        IConfiguration configuration,
        CloudinaryMediaStorage? cloudinary = null)
    {
        _cloudinary = cloudinary;
        var configuredPath = configuration["Storage:ParkingEvidencePath"];
        _root = Path.GetFullPath(string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine(environment.ContentRootPath, "App_Data", "parking-evidence")
            : Path.IsPathRooted(configuredPath) ? configuredPath : Path.Combine(environment.ContentRootPath, configuredPath));
    }

    public async Task<StoredParkingEvidence> SaveAsync(IFormFile file, CancellationToken cancellationToken)
    {
        if (file.Length is <= 0 or > MaximumFileBytes)
            throw new InvalidDataException("Ảnh giấy tờ đăng ký xe (cà-vẹt) phải có dung lượng từ 1 byte đến 10 MB.");

        await using var input = file.OpenReadStream();
        var header = new byte[12];
        var read = await input.ReadAsync(header.AsMemory(), cancellationToken);
        var (mediaType, extension) = IdentifyImage(header.AsSpan(0, read));
        if (mediaType is null)
            throw new InvalidDataException("Ảnh cà-vẹt chỉ chấp nhận định dạng JPEG, PNG hoặc WebP hợp lệ.");

        input.Position = 0;
        if (_cloudinary?.IsConfigured == true)
        {
            var cloudinaryKey = await _cloudinary.UploadAsync(input, mediaType, "parking", extension!, cancellationToken);
            return new StoredParkingEvidence(cloudinaryKey, mediaType, file.Length);
        }

        var date = DateTime.UtcNow;
        var relativeKey = $"{date:yyyy/MM/dd}/{Guid.NewGuid():N}.{extension}";
        var fullPath = ResolvePath(relativeKey);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await using (var output = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
        {
            await input.CopyToAsync(output, cancellationToken);
        }

        return new StoredParkingEvidence(relativeKey, mediaType, file.Length);
    }

    public FileStream? OpenRead(string storageKey)
    {
        var path = ResolvePath(storageKey);
        return File.Exists(path)
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan)
            : null;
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
            throw new InvalidDataException("Mã lưu trữ ảnh giấy tờ xe không hợp lệ.");
        var path = Path.GetFullPath(Path.Combine(_root, storageKey.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Đường dẫn ảnh nằm ngoài thư mục lưu trữ.");
        return path;
    }

    private static (string? MediaType, string? Extension) IdentifyImage(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return ("image/jpeg", "jpg");
        if (bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return ("image/png", "png");
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8)) return ("image/webp", "webp");
        return (null, null);
    }
}
