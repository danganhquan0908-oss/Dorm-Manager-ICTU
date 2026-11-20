using System.ComponentModel.DataAnnotations;

namespace DormFix.Application.DTOs.Auth;

/// <summary>
/// Request payload for an authorized Warden to set a new one-time student password.
/// </summary>
public class ResetPasswordRequest
{
    [Required(ErrorMessage = "MSSV cần reset không được để trống.")]
    public string StudentCode { get; set; } = string.Empty;

    [Required(ErrorMessage = "Mật khẩu mới không được để trống.")]
    [StringLength(128, MinimumLength = 12, ErrorMessage = "Mật khẩu mới phải dài từ 12 đến 128 ký tự.")]
    public string NewPassword { get; set; } = string.Empty;
}
