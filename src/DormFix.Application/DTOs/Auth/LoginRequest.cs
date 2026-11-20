using System.ComponentModel.DataAnnotations;

namespace DormFix.Application.DTOs.Auth;

/// <summary>
/// Request payload for student/warden login.
/// </summary>
public class LoginRequest
{
    [Required(ErrorMessage = "MSSV hoặc tên đăng nhập không được để trống.")]
    [StringLength(50, ErrorMessage = "MSSV hoặc tên đăng nhập tối đa 50 ký tự.")]
    public string StudentCode { get; set; } = string.Empty;

    [Required(ErrorMessage = "Mật khẩu không được để trống.")]
    public string Password { get; set; } = string.Empty;
}
