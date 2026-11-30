using DormFix.Domain.Entities;

namespace DormFix.Application.Interfaces;

/// <summary>Provides student account authentication against the configured student source database.</summary>
public interface IStudentAccountStore
{
    bool IsEnabled { get; }

    Task<User?> FindByCodeAsync(string studentCode, CancellationToken cancellationToken = default);
    Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken = default);
    Task<User?> FindByIdAsync(int userId, CancellationToken cancellationToken = default);
    Task<RoomAssignment?> GetActiveAssignmentAsync(string studentCode, CancellationToken cancellationToken = default);
    Task<bool> UpdateSecurityAsync(
        int userId,
        string expectedSecurityStamp,
        string passwordHash,
        bool mustChangePassword,
        string newSecurityStamp,
        CancellationToken cancellationToken = default);
}
