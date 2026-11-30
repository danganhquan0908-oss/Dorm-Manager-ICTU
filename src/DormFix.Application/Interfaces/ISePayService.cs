namespace DormFix.Application.Interfaces;

public enum SePayRecipientAccountType
{
    Unknown = 0,
    KtxUtility = 1,
    MpsParking = 2
}

public sealed record SePayQrPayload(
    string BankCode,
    string BankName,
    string AccountNumber,
    string AccountHolderName,
    decimal Amount,
    string TransferMemo,
    string QrImageUrl);

public interface ISePayService
{
    bool IsKtxConfigured { get; }
    bool IsMpsConfigured { get; }
    SePayQrPayload GenerateKtxUtilityQr(string buildingCode, string roomNumber, decimal wholeDongAmount, string? transferMemoOverride = null);
    SePayQrPayload GenerateMpsParkingQr(string licensePlate, decimal amount);
    bool ValidateWebhookAuthorization(string? authorizationHeader);
    SePayRecipientAccountType ClassifyRecipientAccount(string? accountNumber);
    string FormatCanonicalKtxMemo(string buildingCode, string roomNumber, bool includeBuildingCode = false);
    string FormatCanonicalMpsMemo(string licensePlate);
}
