using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using DormFix.Domain.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace DormFix.Api.Services;

public class TokenService : ITokenService
{
    private readonly IConfiguration _configuration;

    public TokenService(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public (string Token, DateTime ExpiresAt) GenerateToken(User user, bool bypassPasswordChange = false)
    {
        ArgumentNullException.ThrowIfNull(user);

        var secret = _configuration["Jwt:SecretKey"];
        if (string.IsNullOrWhiteSpace(secret) || Encoding.UTF8.GetByteCount(secret) < 32)
        {
            throw new InvalidOperationException("Jwt:SecretKey must be supplied from environment configuration and contain at least 32 bytes.");
        }
        var issuer = _configuration["Jwt:Issuer"] ?? "DormFixApi";
        var audience = _configuration["Jwt:Audience"] ?? "DormFixClients";
        var expiryHours = int.TryParse(_configuration["Jwt:ExpiryHours"], out var hours) ? hours : 24;

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var expiresAt = DateTime.UtcNow.AddHours(expiryHours);
        var mustChangePassword = !bypassPasswordChange && user.MustChangePassword;

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.FullName),
            new(ClaimTypes.Role, user.Role.ToString()),
            new("student_code", user.StudentCode),
            new("role", user.Role.ToString()),
            new("security_stamp", user.SecurityStamp),
            new("must_change_password", mustChangePassword ? "true" : "false"),
            new("auth_method", bypassPasswordChange ? "microsoft" : "password")
        };

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = expiresAt,
            Issuer = issuer,
            Audience = audience,
            SigningCredentials = creds
        };

        var tokenHandler = new JwtSecurityTokenHandler();
        var token = tokenHandler.CreateToken(tokenDescriptor);

        return (tokenHandler.WriteToken(token), expiresAt);
    }
}
