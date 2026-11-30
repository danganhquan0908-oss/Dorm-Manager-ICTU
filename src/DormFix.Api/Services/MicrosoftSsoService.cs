using System.IdentityModel.Tokens.Jwt;
using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace DormFix.Api.Services;

public sealed class MicrosoftSsoService : IMicrosoftSsoService
{
    public const string HttpClientName = "MicrosoftOidc";

    private readonly IOptionsMonitor<MicrosoftAuthOptions> _optionsMonitor;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MicrosoftSsoService> _logger;
    private readonly object _configLock = new();
    private string? _cachedMetadataAddress;
    private ConfigurationManager<OpenIdConnectConfiguration>? _configurationManager;

    public MicrosoftSsoService(
        IOptionsMonitor<MicrosoftAuthOptions> optionsMonitor,
        IHttpClientFactory httpClientFactory,
        ILogger<MicrosoftSsoService> logger)
    {
        _optionsMonitor = optionsMonitor;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public bool IsConfigured => _optionsMonitor.CurrentValue.IsConfigured;

    public string CallbackPath
    {
        get
        {
            var configured = _optionsMonitor.CurrentValue.CallbackPath?.Trim();
            if (string.IsNullOrWhiteSpace(configured)) return "/api/auth/microsoft/callback";
            return configured.StartsWith('/') ? configured : "/" + configured;
        }
    }

    public string? StudentEmailDomain
    {
        get
        {
            var domain = _optionsMonitor.CurrentValue.StudentEmailDomain?.Trim().TrimStart('@');
            return string.IsNullOrWhiteSpace(domain) ? null : domain.ToLowerInvariant();
        }
    }

    public MicrosoftAuthorizationRequest CreateAuthorizationRequest(string redirectUri)
    {
        var options = _optionsMonitor.CurrentValue;
        if (!options.IsConfigured)
            throw new MicrosoftSsoException("not_configured", "Đăng nhập Microsoft chưa được cấu hình.");

        var state = CreateRandomUrlSafeToken(32);
        var nonce = CreateRandomUrlSafeToken(32);
        var codeVerifier = CreateRandomUrlSafeToken(32);
        var codeChallenge = ComputePkceChallenge(codeVerifier);
        var scope = string.IsNullOrWhiteSpace(options.Scope) ? "openid profile email" : options.Scope.Trim();

        var authorizeEndpoint = $"https://login.microsoftonline.com/{Uri.EscapeDataString(options.EffectiveAuthorityTenant)}/oauth2/v2.0/authorize";
        var query = new Dictionary<string, string?>
        {
            ["client_id"] = options.ClientId.Trim(),
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["response_mode"] = "query",
            ["scope"] = scope,
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account"
        };

        var authorizationUrl = QueryHelpers.AddQueryString(authorizeEndpoint, query);
        return new MicrosoftAuthorizationRequest(authorizationUrl, state, nonce, codeVerifier);
    }

    public async Task<MicrosoftIdentity> ExchangeCodeAndValidateAsync(
        string code,
        string redirectUri,
        string codeVerifier,
        string expectedNonce,
        CancellationToken cancellationToken = default)
    {
        var options = _optionsMonitor.CurrentValue;
        if (!options.IsConfigured)
            throw new MicrosoftSsoException("not_configured", "Đăng nhập Microsoft chưa được cấu hình.");

        var tokenEndpoint = $"https://login.microsoftonline.com/{Uri.EscapeDataString(options.EffectiveAuthorityTenant)}/oauth2/v2.0/token";
        var scope = string.IsNullOrWhiteSpace(options.Scope) ? "openid profile email" : options.Scope.Trim();

        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = options.ClientId.Trim(),
                ["client_secret"] = options.ClientSecret,
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = codeVerifier,
                ["scope"] = scope
            })
        };

        var httpClient = _httpClientFactory.CreateClient(HttpClientName);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        var payloadText = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var providerError = TryReadJsonProperty(payloadText, "error") ?? "http_error";
            _logger.LogWarning("Microsoft token exchange failed with HTTP {StatusCode} and error {ProviderError}.",
                (int)response.StatusCode, providerError);
            throw new MicrosoftSsoException("token_exchange_failed", "Không thể xác thực mã đăng nhập với Microsoft.");
        }

        var idToken = TryReadJsonProperty(payloadText, "id_token");
        if (string.IsNullOrWhiteSpace(idToken))
        {
            _logger.LogWarning("Microsoft token endpoint response did not include an id_token.");
            throw new MicrosoftSsoException("invalid_token", "Phản hồi từ Microsoft không chứa ID token hợp lệ.");
        }

        var oidcConfig = await GetOidcConfigurationAsync(options, cancellationToken);
        var principal = ValidateIdToken(idToken, oidcConfig, options, expectedNonce);
        return ExtractAndValidateIdentity(principal, options);
    }

    internal static MicrosoftIdentity ExtractAndValidateIdentity(ClaimsPrincipal principal, MicrosoftAuthOptions options)
    {
        var objectId = principal.FindFirst("oid")?.Value?.Trim()
            ?? principal.FindFirst("sub")?.Value?.Trim()
            ?? string.Empty;
        var tenantId = principal.FindFirst("tid")?.Value?.Trim() ?? string.Empty;
        var displayName = principal.FindFirst("name")?.Value?.Trim() ?? string.Empty;

        var rawEmail = FirstNonEmpty(
            principal.FindFirst("email")?.Value,
            principal.FindFirst("preferred_username")?.Value,
            principal.FindFirst("upn")?.Value);

        if (string.IsNullOrWhiteSpace(rawEmail) || !TryNormalizeEmail(rawEmail, out var normalizedEmail, out var domain))
        {
            throw new MicrosoftSsoException("missing_email", "Tài khoản Microsoft không cung cấp địa chỉ email hợp lệ.");
        }

        var allowedTenants = options.GetEffectiveAllowedTenantIds();
        if (allowedTenants.Length > 0 && !allowedTenants.Contains(tenantId, StringComparer.OrdinalIgnoreCase))
        {
            throw new MicrosoftSsoException("invalid_tenant", "Tài khoản Microsoft không thuộc tổ chức được phép truy cập.");
        }

        var allowedDomains = options.AllowedDomains
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim().TrimStart('@').ToLowerInvariant())
            .ToArray();
        if (allowedDomains.Length > 0 && !allowedDomains.Contains(domain, StringComparer.OrdinalIgnoreCase))
        {
            throw new MicrosoftSsoException("invalid_domain", "Email Microsoft không thuộc tên miền được phép của trường.");
        }

        string? inferredStudentCode = null;
        var studentDomain = options.StudentEmailDomain?.Trim().TrimStart('@').ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(studentDomain)
            && string.Equals(domain, studentDomain, StringComparison.OrdinalIgnoreCase))
        {
            var atIndex = normalizedEmail.IndexOf('@');
            if (atIndex > 0)
            {
                var localPart = normalizedEmail[..atIndex].Trim();
                if (!string.IsNullOrWhiteSpace(localPart))
                {
                    inferredStudentCode = localPart;
                }
            }
        }

        return new MicrosoftIdentity(objectId, tenantId, normalizedEmail, displayName, inferredStudentCode);
    }

    internal static ClaimsPrincipal ValidateIdToken(
        string idToken,
        OpenIdConnectConfiguration oidcConfig,
        MicrosoftAuthOptions options,
        string expectedNonce)
    {
        var authorityTenant = options.EffectiveAuthorityTenant;
        var isSingleTenant = Guid.TryParse(authorityTenant, out _);
        var allowedTenants = options.GetEffectiveAllowedTenantIds();

        var validationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = oidcConfig.SigningKeys,
            ValidateAudience = true,
            ValidAudience = options.ClientId.Trim(),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
            ValidateIssuer = true
        };

        if (isSingleTenant)
        {
            validationParameters.ValidIssuer = $"https://login.microsoftonline.com/{authorityTenant}/v2.0";
        }
        else
        {
            validationParameters.IssuerValidator = (issuer, securityToken, _) =>
            {
                if (securityToken is JwtSecurityToken jwt)
                {
                    var tid = jwt.Claims.FirstOrDefault(claim => claim.Type == "tid")?.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(tid))
                    {
                        var expectedIssuer = $"https://login.microsoftonline.com/{tid}/v2.0";
                        if (string.Equals(issuer, expectedIssuer, StringComparison.OrdinalIgnoreCase)
                            && (allowedTenants.Length == 0 || allowedTenants.Contains(tid, StringComparer.OrdinalIgnoreCase)))
                        {
                            return issuer;
                        }
                    }
                }

                throw new SecurityTokenInvalidIssuerException("Token issuer does not match an allowed Microsoft tenant.");
            };
        }

        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        ClaimsPrincipal principal;
        try
        {
            principal = handler.ValidateToken(idToken, validationParameters, out _);
        }
        catch (SecurityTokenInvalidIssuerException ex)
        {
            throw new MicrosoftSsoException("invalid_tenant", "Tài khoản Microsoft không thuộc tenant được phép.", ex);
        }
        catch (SecurityTokenException ex)
        {
            throw new MicrosoftSsoException("invalid_token", "ID token từ Microsoft không hợp lệ hoặc đã hết hạn.", ex);
        }

        var tokenNonce = principal.FindFirst("nonce")?.Value;
        if (string.IsNullOrWhiteSpace(tokenNonce)
            || string.IsNullOrWhiteSpace(expectedNonce)
            || !FixedTimeEquals(tokenNonce, expectedNonce))
        {
            throw new MicrosoftSsoException("invalid_token", "Mã nonce xác thực từ Microsoft không khớp.");
        }

        return principal;
    }

    internal static string ComputePkceChallenge(string codeVerifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        return Base64UrlEncoder.Encode(hash);
    }

    private Task<OpenIdConnectConfiguration> GetOidcConfigurationAsync(
        MicrosoftAuthOptions options,
        CancellationToken cancellationToken)
    {
        var metadataAddress = $"https://login.microsoftonline.com/{Uri.EscapeDataString(options.EffectiveAuthorityTenant)}/v2.0/.well-known/openid-configuration";
        ConfigurationManager<OpenIdConnectConfiguration> manager;

        lock (_configLock)
        {
            if (_configurationManager is null || !string.Equals(_cachedMetadataAddress, metadataAddress, StringComparison.OrdinalIgnoreCase))
            {
                var httpClient = _httpClientFactory.CreateClient(HttpClientName);
                var retriever = new HttpDocumentRetriever(httpClient) { RequireHttps = true };
                _configurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                    metadataAddress,
                    new OpenIdConnectConfigurationRetriever(),
                    retriever);
                _cachedMetadataAddress = metadataAddress;
            }

            manager = _configurationManager;
        }

        return manager.GetConfigurationAsync(cancellationToken);
    }

    private static string CreateRandomUrlSafeToken(int byteLength) =>
        Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(byteLength));

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length
            && CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static string? FirstNonEmpty(params string?[] candidates) =>
        candidates.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    private static bool TryNormalizeEmail(string raw, out string normalizedEmail, out string domain)
    {
        normalizedEmail = string.Empty;
        domain = string.Empty;
        var trimmed = raw.Trim();
        try
        {
            var address = new MailAddress(trimmed);
            if (!string.Equals(address.Address, trimmed, StringComparison.OrdinalIgnoreCase))
                return false;
            normalizedEmail = trimmed.ToLowerInvariant();
            domain = address.Host.ToLowerInvariant();
            return !string.IsNullOrWhiteSpace(domain);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string? TryReadJsonProperty(string json, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(propertyName, out var prop)
                && prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }
        }
        catch (JsonException)
        {
        }
        return null;
    }
}
