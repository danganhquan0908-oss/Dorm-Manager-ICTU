using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DormFix.Application.Interfaces;
using Microsoft.Extensions.Configuration;

namespace DormFix.Infrastructure.Services;

/// <summary>
/// Provides isolated KTX vs MPS SePay VietQR generation and constant-time webhook authentication.
/// </summary>
public sealed partial class SePayService(IConfiguration configuration) : ISePayService
{
    private readonly IConfiguration _configuration = configuration;

    [GeneratedRegex(@"[^A-Za-z0-9]", RegexOptions.CultureInvariant)]
    private static partial Regex NonAlphanumericRegex();

    private string QrBaseUrl => (_configuration["SePay:QrBaseUrl"] ?? "https://qr.sepay.vn/img").TrimEnd('/');
    private string? WebhookApiKey => _configuration["SePay:WebhookApiKey"];

    private string KtxBankCode => (_configuration["SePay:KtxBankCode"] ?? string.Empty).Trim();
    private string KtxBankName => (_configuration["SePay:KtxBankName"] ?? KtxBankCode).Trim();
    private string KtxAccountNumber => NormalizeAccount(_configuration["SePay:KtxAccountNumber"]);
    private string KtxAccountHolderName => (_configuration["SePay:KtxAccountHolderName"] ?? string.Empty).Trim();

    private string MpsBankCode => (_configuration["SePay:MpsBankCode"] ?? string.Empty).Trim();
    private string MpsBankName => (_configuration["SePay:MpsBankName"] ?? MpsBankCode).Trim();
    private string MpsAccountNumber => NormalizeAccount(_configuration["SePay:MpsAccountNumber"]);
    private string MpsAccountHolderName => (_configuration["SePay:MpsAccountHolderName"] ?? string.Empty).Trim();

    public bool IsKtxConfigured =>
        !string.IsNullOrWhiteSpace(KtxBankCode)
        && !string.IsNullOrWhiteSpace(KtxAccountNumber)
        && !string.IsNullOrWhiteSpace(KtxAccountHolderName)
        && (string.IsNullOrWhiteSpace(MpsAccountNumber)
            || !string.Equals(KtxAccountNumber, MpsAccountNumber, StringComparison.OrdinalIgnoreCase));

    public bool IsMpsConfigured =>
        !string.IsNullOrWhiteSpace(MpsBankCode)
        && !string.IsNullOrWhiteSpace(MpsAccountNumber)
        && !string.IsNullOrWhiteSpace(MpsAccountHolderName)
        && !string.Equals(KtxAccountNumber, MpsAccountNumber, StringComparison.OrdinalIgnoreCase);

    public string FormatCanonicalKtxMemo(string buildingCode, string roomNumber, bool includeBuildingCode = false)
    {
        var cleanBuilding = NonAlphanumericRegex().Replace(buildingCode ?? string.Empty, string.Empty).ToUpperInvariant();
        var cleanRoom = NonAlphanumericRegex().Replace(roomNumber ?? string.Empty, string.Empty).ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(cleanBuilding) || string.IsNullOrWhiteSpace(cleanRoom))
            throw new ArgumentException("Mã tòa và mã phòng không hợp lệ để tạo nội dung chuyển khoản KTX.");

        var needsBuilding = includeBuildingCode
            || string.Equals(cleanRoom, "THBE", StringComparison.OrdinalIgnoreCase);

        return needsBuilding
            ? $"Phong {cleanBuilding} {cleanRoom} chuyen tien dien nuoc"
            : $"Phong {cleanRoom} chuyen tien dien nuoc";
    }

    public string FormatCanonicalMpsMemo(string licensePlate)
    {
        var cleanPlate = NonAlphanumericRegex().Replace(licensePlate ?? string.Empty, string.Empty).ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(cleanPlate))
            throw new ArgumentException("Biển số xe không hợp lệ để tạo nội dung chuyển khoản MPS.");
        return $"MPS {cleanPlate}";
    }

    public SePayQrPayload GenerateKtxUtilityQr(string buildingCode, string roomNumber, decimal wholeDongAmount, string? transferMemoOverride = null)
    {
        if (!IsKtxConfigured)
            throw new InvalidOperationException("Chưa cấu hình tài khoản ngân hàng thụ hưởng SePay riêng cho KTX (hoặc bị trùng tài khoản MPS).");
        if (wholeDongAmount < 0 || decimal.Truncate(wholeDongAmount) != wholeDongAmount)
            throw new ArgumentException("Số tiền hóa đơn điện nước phải là số nguyên đồng không âm.", nameof(wholeDongAmount));

        var memo = !string.IsNullOrWhiteSpace(transferMemoOverride)
            ? transferMemoOverride.Trim()
            : FormatCanonicalKtxMemo(buildingCode, roomNumber);
        var qrUrl = $"{QrBaseUrl}?acc={Uri.EscapeDataString(KtxAccountNumber)}&bank={Uri.EscapeDataString(KtxBankCode)}&amount={wholeDongAmount:0}&des={Uri.EscapeDataString(memo)}&template=compact";
        return new SePayQrPayload(
            KtxBankCode,
            string.IsNullOrWhiteSpace(KtxBankName) ? KtxBankCode : KtxBankName,
            KtxAccountNumber,
            KtxAccountHolderName,
            wholeDongAmount,
            memo,
            qrUrl);
    }

    public SePayQrPayload GenerateMpsParkingQr(string licensePlate, decimal amount)
    {
        if (!IsMpsConfigured)
            throw new InvalidOperationException("Chưa cấu hình tài khoản ngân hàng thụ hưởng SePay riêng cho Nhà xe MPS.");
        if (amount <= 0)
            throw new ArgumentException("Số tiền gia hạn vé xe phải lớn hơn 0.", nameof(amount));

        var memo = FormatCanonicalMpsMemo(licensePlate);
        var qrUrl = $"{QrBaseUrl}?acc={Uri.EscapeDataString(MpsAccountNumber)}&bank={Uri.EscapeDataString(MpsBankCode)}&amount={amount:0}&des={Uri.EscapeDataString(memo)}&template=compact";
        return new SePayQrPayload(
            MpsBankCode,
            string.IsNullOrWhiteSpace(MpsBankName) ? MpsBankCode : MpsBankName,
            MpsAccountNumber,
            MpsAccountHolderName,
            amount,
            memo,
            qrUrl);
    }

    public bool ValidateWebhookAuthorization(string? authorizationHeader)
    {
        var expectedKey = WebhookApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(expectedKey) || string.IsNullOrWhiteSpace(authorizationHeader))
            return false;

        const string prefix = "Apikey ";
        var trimmed = authorizationHeader.Trim();
        if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var providedKey = trimmed[prefix.Length..].Trim();
        if (string.IsNullOrEmpty(providedKey))
            return false;

        var expectedBytes = Encoding.UTF8.GetBytes(expectedKey);
        var providedBytes = Encoding.UTF8.GetBytes(providedKey);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    public SePayRecipientAccountType ClassifyRecipientAccount(string? accountNumber)
    {
        var normalized = NormalizeAccount(accountNumber);
        if (string.IsNullOrWhiteSpace(normalized))
            return SePayRecipientAccountType.Unknown;

        if (!string.IsNullOrWhiteSpace(KtxAccountNumber)
            && string.Equals(normalized, KtxAccountNumber, StringComparison.OrdinalIgnoreCase))
        {
            return SePayRecipientAccountType.KtxUtility;
        }

        if (!string.IsNullOrWhiteSpace(MpsAccountNumber)
            && string.Equals(normalized, MpsAccountNumber, StringComparison.OrdinalIgnoreCase))
        {
            return SePayRecipientAccountType.MpsParking;
        }

        return SePayRecipientAccountType.Unknown;
    }

    private static string NormalizeAccount(string? raw)
        => string.IsNullOrWhiteSpace(raw)
            ? string.Empty
            : NonAlphanumericRegex().Replace(raw.Trim(), string.Empty);
}
