namespace DormFix.Domain.Enums;

public enum UtilityBillStatus
{
    Unpaid = 1,
    Paid = 2,
    Overdue = 3
}

public enum TariffPricingModel
{
    FlatRate = 1,
    Tiered = 2
}

public enum TariffTaxPolicy
{
    VatIncluded = 1,
    TaxExempt = 2,
    AddVatPercent = 3
}

public enum PaymentTransactionType
{
    KtxUtility = 1,
    MpsParking = 2,
    UnknownException = 3
}

public enum PaymentExceptionStatus
{
    PendingReview = 1,
    Reconciled = 2,
    Rejected = 3
}

public enum PaymentExceptionRole
{
    Warden = 1,
    ParkingStaff = 2,
    SuperAdmin = 3
}
