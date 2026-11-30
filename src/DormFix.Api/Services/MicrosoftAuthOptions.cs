namespace DormFix.Api.Services;

public sealed class MicrosoftAuthOptions
{
    public const string SectionName = "MicrosoftAuth";

    public bool Enabled { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public string AuthorityTenant { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string CallbackPath { get; set; } = "/api/auth/microsoft/callback";
    public string StudentEmailDomain { get; set; } = "ms.ictu.edu.vn";
    public string[] AllowedDomains { get; set; } = ["ms.ictu.edu.vn", "ictu.edu.vn"];
    public string[] AllowedTenantIds { get; set; } = [];
    public string Scope { get; set; } = "openid profile email";

    public string EffectiveAuthorityTenant =>
        !string.IsNullOrWhiteSpace(AuthorityTenant) ? AuthorityTenant.Trim() : TenantId.Trim();

    public bool IsConfigured =>
        Enabled
        && !string.IsNullOrWhiteSpace(EffectiveAuthorityTenant)
        && !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(ClientSecret);

    public string[] GetEffectiveAllowedTenantIds()
    {
        if (AllowedTenantIds.Length > 0)
        {
            return AllowedTenantIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        if (Guid.TryParse(TenantId.Trim(), out _))
        {
            return [TenantId.Trim()];
        }

        return [];
    }
}
