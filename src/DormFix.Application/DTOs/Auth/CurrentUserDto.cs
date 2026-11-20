using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Auth;

/// <summary>
/// Current authenticated user profile information.
/// </summary>
public class CurrentUserDto
{
    public int Id { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    public string RoleName => Role.ToString();
    public UserStatus Status { get; set; }
    public bool MustChangePassword { get; set; }
    public int? RoomId { get; set; }
    public string? RoomNumber { get; set; }
    public int? Floor { get; set; }
    public int? BuildingId { get; set; }
    public string? BuildingCode { get; set; }
    public string? BuildingName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
}
