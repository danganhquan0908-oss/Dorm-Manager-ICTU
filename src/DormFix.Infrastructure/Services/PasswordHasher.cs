using System.Security.Cryptography;
using DormFix.Application.Interfaces;

namespace DormFix.Infrastructure.Services;

/// <summary>
/// Implements secure password hashing and verification using PBKDF2 (HMACSHA256).
/// Format: {base64Salt}:{iterations}:{base64Hash}
/// </summary>
public class PasswordHasher : IPasswordHasher, IFastTemporaryPasswordHasher
{
    private const int SaltSize = 16; // 128 bit
    private const int KeySize = 32;  // 256 bit
    private const int Iterations = 100_000;
    private const int TemporaryIterations = 5_000;
    private static readonly HashAlgorithmName Algorithm = HashAlgorithmName.SHA256;

    public string HashPassword(string password) => HashWithIterations(password, Iterations);

    public string HashTemporaryPassword(string password) => HashWithIterations(password, TemporaryIterations);

    private static string HashWithIterations(string password, int iterations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            iterations,
            Algorithm,
            KeySize);

        return $"{Convert.ToBase64String(salt)}:{iterations}:{Convert.ToBase64String(hash)}";
    }

    public bool VerifyPassword(string password, string passwordHash)
    {
        if (string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(passwordHash))
        {
            return false;
        }

        // Support standard DormFix PBKDF2 format
        var parts = passwordHash.Split(':');
        if (parts.Length == 3)
        {
            if (!int.TryParse(parts[1], out var iterations))
            {
                return false;
            }

            try
            {
                byte[] salt = Convert.FromBase64String(parts[0]);
                byte[] expectedHash = Convert.FromBase64String(parts[2]);

                byte[] actualHash = Rfc2898DeriveBytes.Pbkdf2(
                    password,
                    salt,
                    iterations,
                    Algorithm,
                    expectedHash.Length);

                return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
            }
            catch
            {
                return false;
            }
        }
        else if (parts.Length == 2)
        {
            // Support 2-part format {salt}:{hash}
            try
            {
                byte[] salt = Convert.FromBase64String(parts[0]);
                byte[] expectedHash = Convert.FromBase64String(parts[1]);

                byte[] actualHash = Rfc2898DeriveBytes.Pbkdf2(
                    password,
                    salt,
                    Iterations,
                    Algorithm,
                    expectedHash.Length);

                return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
            }
            catch
            {
                return false;
            }
        }

        // Never accept plaintext database credentials as a compatibility fallback.
        return false;
    }
}
