namespace DormFix.Domain.Enums;

public enum VehicleStatus
{
    Approved = 1,
    PendingChange = 2,
    Rejected = 3
}

public enum VehicleChangeRequestType
{
    Registration = 1,
    PlateChange = 2
}

public enum VehicleChangeRequestStatus
{
    Pending = 1,
    Approved = 2,
    Rejected = 3
}

public enum ParkingRenewalStatus
{
    PendingPayment = 1,
    Paid = 2,
    Cancelled = 3
}

/// <summary>
/// Approved calendar rule when adding months to a day that does not exist in the target month (e.g., Jan 31 + 1 month).
/// </summary>
public enum MonthEndDateRule
{
    ClampToEndOfTargetMonth = 1,
    RolloverToFirstOfNextMonth = 2
}

public static class ParkingContractStatuses
{
    public const string Active = "Active";
    public const string Expired = "Expired";
    public const string CheckoutPendingRefund = "CheckoutPendingRefund";
    public const string Refunded = "Refunded";
}
