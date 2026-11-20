using System.Security.Cryptography;
using DormFix.Application.Interfaces;

namespace DormFix.Application.Services;

/// <summary>Creates one-time resident credentials without persisting the plaintext password.</summary>
public sealed class ResidentCredentialService(IPasswordHasher passwordHasher)
{
    public ResidentInitialCredential CreateInitialCredential()
    {
        var passwordBytes = RandomNumberGenerator.GetBytes(18);
        var temporaryPassword = Convert.ToBase64String(passwordBytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        return new ResidentInitialCredential(temporaryPassword, passwordHasher.HashPassword(temporaryPassword));
    }
}

public sealed record ResidentInitialCredential(string TemporaryPassword, string PasswordHash);
