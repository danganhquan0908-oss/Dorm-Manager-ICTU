namespace DormFix.Application.DTOs.Incidents;

/// <summary>
/// Request payload sent when Emergency SOS 114 is activated by student.
/// </summary>
public class SosBeaconRequest
{
    [System.ComponentModel.DataAnnotations.Required]
    [System.ComponentModel.DataAnnotations.EnumDataType(typeof(DormFix.Domain.Enums.SosType))]
    public DormFix.Domain.Enums.SosType SosType { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(64, MinimumLength = 16)]
    public string? RequestId { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(500)]
    public string? Note { get; set; }
}
