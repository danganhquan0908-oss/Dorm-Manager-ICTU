namespace DormFix.Api.Services;

public sealed record MicrosoftAuthorizationRequest(
    string AuthorizationUrl,
    string State,
    string Nonce,
    string CodeVerifier);

public sealed record MicrosoftIdentity(
    string ObjectId,
    string TenantId,
    string Email,
    string DisplayName,
    string? InferredStudentCode);

public sealed class MicrosoftSsoException(string errorCode, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string ErrorCode { get; } = errorCode;
}

public interface IMicrosoftSsoService
{
    bool IsConfigured { get; }
    string CallbackPath { get; }
    string? StudentEmailDomain { get; }

    MicrosoftAuthorizationRequest CreateAuthorizationRequest(string redirectUri);

    Task<MicrosoftIdentity> ExchangeCodeAndValidateAsync(
        string code,
        string redirectUri,
        string codeVerifier,
        string expectedNonce,
        CancellationToken cancellationToken = default);
}
