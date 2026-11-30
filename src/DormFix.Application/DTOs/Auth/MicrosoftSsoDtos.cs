using System.ComponentModel.DataAnnotations;

namespace DormFix.Application.DTOs.Auth;

public sealed record MicrosoftSsoConfigResponse(
    bool Enabled,
    string? StudentEmailDomain);

public sealed class MicrosoftExchangeRequest
{
    [Required]
    [StringLength(256, MinimumLength = 16)]
    public string Code { get; set; } = string.Empty;
}
