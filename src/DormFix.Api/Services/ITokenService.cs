using DormFix.Domain.Entities;

namespace DormFix.Api.Services;

public interface ITokenService
{
    (string Token, DateTime ExpiresAt) GenerateToken(User user, bool bypassPasswordChange = false);
}
