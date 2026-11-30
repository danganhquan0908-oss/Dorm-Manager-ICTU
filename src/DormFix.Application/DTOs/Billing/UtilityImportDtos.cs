namespace DormFix.Application.DTOs.Billing;

public enum UtilityImportRowStatus
{
    Ready = 1,
    AlreadyIssued = 2,
    UnmatchedRoom = 3,
    Error = 4
}

public sealed class ParsedUtilitySheetRow
{
    public int SourceRowNumber { get; set; }
    public string RawBuildingCode { get; set; } = string.Empty;
    public string RawRoomLabel { get; set; } = string.Empty;
    public int? ElectricOldIndex { get; set; }
    public int? ElectricNewIndex { get; set; }
    public decimal? ElectricConsumption { get; set; }
    public decimal? ElectricUnitPrice { get; set; }
    public decimal? ElectricAmount { get; set; }
    public int? WaterOldIndex { get; set; }
    public int? WaterNewIndex { get; set; }
    public decimal? WaterConsumption { get; set; }
    public decimal? WaterSupplyAmount { get; set; }
    public decimal? WaterDrainageAmount { get; set; }
    public decimal? WaterUnitPrice { get; set; }
    public decimal? WaterAmount { get; set; }
    public decimal? TotalAmount { get; set; }
    public string? PaidNote { get; set; }
}

public sealed class ParsedUtilityWorkbook
{
    public string FileName { get; set; } = string.Empty;
    public string SourceFormat { get; set; } = string.Empty;
    public int? DetectedPeriodMonth { get; set; }
    public int? DetectedPeriodYear { get; set; }
    public string? ElectricHeaderNote { get; set; }
    public string? WaterHeaderNote { get; set; }
    public string? DrainageHeaderNote { get; set; }
    public List<ParsedUtilitySheetRow> Rows { get; set; } = [];
    public List<string> ParserWarnings { get; set; } = [];
}

public sealed class UtilityTemplateRoomItem
{
    public string BuildingCode { get; set; } = string.Empty;
    public string RoomNumber { get; set; } = string.Empty;
    public int? LastElectricNewIndex { get; set; }
    public int? LastWaterNewIndex { get; set; }
}

public sealed class UtilityImportPreviewRowDto
{
    public int SourceRowNumber { get; set; }
    public string RawBuildingCode { get; set; } = string.Empty;
    public string RawRoomLabel { get; set; } = string.Empty;
    public int? MatchedRoomId { get; set; }
    public string? MatchedBuildingCode { get; set; }
    public string? MatchedRoomNumber { get; set; }
    public int CurrentOccupancy { get; set; }
    public int ElectricOldIndex { get; set; }
    public int ElectricNewIndex { get; set; }
    public decimal ElectricConsumption { get; set; }
    public decimal ElectricUnitPrice { get; set; }
    public decimal ElectricAmount { get; set; }
    public int WaterOldIndex { get; set; }
    public int WaterNewIndex { get; set; }
    public decimal WaterConsumption { get; set; }
    public decimal WaterSupplyAmount { get; set; }
    public decimal WaterDrainageAmount { get; set; }
    public decimal WaterUnitPrice { get; set; }
    public decimal WaterAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string? SePayCode { get; set; }
    public UtilityImportRowStatus Status { get; set; }
    public string StatusLabel => Status switch
    {
        UtilityImportRowStatus.Ready => "Sẵn sàng phát hành",
        UtilityImportRowStatus.AlreadyIssued => "Đã có hóa đơn kỳ này",
        UtilityImportRowStatus.UnmatchedRoom => "Ngoài danh sách phòng SV",
        _ => "Lỗi dữ liệu"
    };
    public string? Note { get; set; }
}

public sealed class UtilityImportPreviewDto
{
    public string FileName { get; set; } = string.Empty;
    public string SourceFormat { get; set; } = string.Empty;
    public int PeriodMonth { get; set; }
    public int PeriodYear { get; set; }
    public bool PeriodDetectedFromFile { get; set; }
    public DateOnly SuggestedDueDate { get; set; }
    public string SuggestedApprovalReference { get; set; } = string.Empty;
    public decimal DetectedElectricUnitPrice { get; set; }
    public decimal DetectedWaterUnitPrice { get; set; }
    public decimal? DetectedWaterSupplyUnitPrice { get; set; }
    public decimal? DetectedWaterDrainageUnitPrice { get; set; }
    public string PricingSummaryText { get; set; } = string.Empty;
    public int TotalRows { get; set; }
    public int ReadyCount { get; set; }
    public int AlreadyIssuedCount { get; set; }
    public int UnmatchedRoomCount { get; set; }
    public int ErrorCount { get; set; }
    public decimal TotalElectricConsumption { get; set; }
    public decimal TotalWaterConsumption { get; set; }
    public decimal TotalElectricAmount { get; set; }
    public decimal TotalWaterAmount { get; set; }
    public decimal TotalCollectibleAmount { get; set; }
    public bool CanCommit { get; set; }
    public List<string> Warnings { get; set; } = [];
    public List<UtilityImportPreviewRowDto> Rows { get; set; } = [];
}

public sealed class UtilityImportCommitResultDto
{
    public int PeriodMonth { get; set; }
    public int PeriodYear { get; set; }
    public DateOnly DueDate { get; set; }
    public Guid AppliedTariffId { get; set; }
    public decimal AppliedElectricUnitPrice { get; set; }
    public decimal AppliedWaterUnitPrice { get; set; }
    public string ApprovalReference { get; set; } = string.Empty;
    public int IssuedBillsCount { get; set; }
    public int SkippedAlreadyIssuedCount { get; set; }
    public int SkippedUnmatchedCount { get; set; }
    public int SkippedErrorCount { get; set; }
    public decimal TotalCollectibleAmount { get; set; }
    public List<RoomUtilityBillDto> IssuedBills { get; set; } = [];
}
