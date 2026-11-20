using System.ComponentModel.DataAnnotations;

namespace DormFix.Application.DTOs.Incidents;

public sealed class ResolveSosRequest
{
    [StringLength(100)]
    public string? HandledBy { get; set; }
}
