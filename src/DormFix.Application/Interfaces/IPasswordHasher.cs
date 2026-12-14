namespace DormFix.Application.Interfaces;

/// <summary>
/// Service abstraction for cryptographically hashing and verifying passwords using PBKDF2.
/// </summary>
public interface IPasswordHasher
{
    /// <summary>
    /// Hashes the raw plaintext password using PBKDF2 with salt.
    /// </summary>
    string HashPassword(string password);

    /// <summary>
    /// Verifies that a plaintext password matches the stored PBKDF2 hash.
    /// </summary>
    bool VerifyPassword(string password, string passwordHash);
}

/// <summary>
/// Optional optimization for hashing high-entropy one-time temporary passwords
/// during bulk imports (144-bit CSPRNG secrets that require mandatory change on first login).
/// </summary>
public interface IFastTemporaryPasswordHasher
{
    string HashTemporaryPassword(string password);
}
