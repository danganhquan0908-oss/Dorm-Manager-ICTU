namespace DormFix.Domain.Enums;

public enum NoticePriority
{
    EmergencyP1 = 1,
    GeneralP2 = 2
}

/// <summary>
/// Mutually exclusive audience targeting mode for operational notices (FR-022).
/// Mixing buildings and individual rooms in a single notice is strictly forbidden.
/// </summary>
public enum NoticeTargetScope
{
    All = 1,
    Buildings = 2,
    Rooms = 3
}

public static class NoticeCategoryConstants
{
    public const string Inspection = "INSPECTION";
    public const string WaterOutage = "WATER_OUTAGE";
    public const string Event = "EVENT";
    public const string UtilityDeadline = "UTILITY_DEADLINE";
    public const string ParkingDeadline = "PARKING_DEADLINE";

    public static readonly IReadOnlySet<string> AllowedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Inspection,
        WaterOutage,
        Event,
        UtilityDeadline,
        ParkingDeadline
    };
}

public static class NoticeTranslationLanguages
{
    public const string Lao = "lo";
    public const string Khmer = "km";
    public const string English = "en";

    public static readonly IReadOnlySet<string> AllowedLanguages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Lao,
        Khmer,
        English
    };
}
