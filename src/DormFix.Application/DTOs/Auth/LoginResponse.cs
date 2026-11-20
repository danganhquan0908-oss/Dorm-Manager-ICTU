using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Auth;

/// <summary>
/// Response payload returned after successful authentication.
/// </summary>
public class LoginResponse
{
    public string Token { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public int UserId { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    public string RoleName => Role.ToString();
    public bool MustChangePassword { get; set; }
    public int? RoomId { get; set; }
    public string? RoomNumber { get; set; }
    public int? Floor { get; set; }
    public string? BuildingCode { get; set; }
    public string? BuildingName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
}
