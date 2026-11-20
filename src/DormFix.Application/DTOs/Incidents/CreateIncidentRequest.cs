using System.ComponentModel.DataAnnotations;

namespace DormFix.Application.DTOs.Incidents;

/// <summary>
/// Request payload for creating a 3-tap incident report.
/// </summary>
public class CreateIncidentRequest
{
    public int? RoomId { get; set; }

    [Required(ErrorMessage = "Vui lòng chọn danh mục thiết bị.")]
    public int CategoryId { get; set; }

    [Required(ErrorMessage = "Vui lòng nhập mô tả sự cố.")]
    [StringLength(1000, MinimumLength = 5, ErrorMessage = "Mô tả sự cố từ 5 đến 1000 ký tự.")]
    public string Description { get; set; } = string.Empty;

    [MaxLength(100, ErrorMessage = "Khung giờ hẹn tối đa 100 ký tự.")]
    public string? PreferredTimeSlot { get; set; }

}
