namespace DormFix.Domain.Enums;

/// <summary>
/// Priority levels for incident reports in the DormFix system.
/// Critical: Đỏ / Cấp bách (Nguy cơ cháy nổ, chập điện, sự cố khẩn cấp)
/// High: Cam / Ưu tiên (Hỏng nguồn chính, mất nước, sự cố hạ tầng)
/// Normal: Xanh / Bình thường (Bóng đèn thông thường, quạt kêu, sửa chữa định kỳ)
/// </summary>
public enum PriorityLevel
{
    Critical = 1,
    High = 2,
    Normal = 3
}
