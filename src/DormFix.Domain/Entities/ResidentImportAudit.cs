namespace DormFix.Domain.Entities;

public class ResidentImportAudit
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int ImportedBy { get; set; }
    public User? Importer { get; set; }
    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;
    public int TotalRows { get; set; }
    public int AcceptedRows { get; set; }
    public int UpdatedRows { get; set; }
    public int RejectedRows { get; set; }
    public string RejectedReasonsJson { get; set; } = "[]";
}
