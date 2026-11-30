using DormFix.Domain.Entities;
using System.Data;

namespace DormFix.Application.Interfaces;

/// <summary>
/// Abstraction for DormFix database context providing access to core domain entities.
/// </summary>
public interface IDormFixDbContext
{
    IQueryable<Building> Buildings { get; }
    IQueryable<Room> Rooms { get; }
    IQueryable<User> Users { get; }
    IQueryable<EquipmentCategory> EquipmentCategories { get; }
    IQueryable<TriageKeyword> TriageKeywords { get; }
    IQueryable<IncidentReport> IncidentReports { get; }
    IQueryable<ReportAttachment> ReportAttachments { get; }
    IQueryable<ReportStatusLog> ReportStatusLogs { get; }
    IQueryable<RoomAssignment> RoomAssignments { get; }
    IQueryable<Vehicle> Vehicles { get; }
    IQueryable<ParkingContract> ParkingContracts { get; }
    IQueryable<VehicleChangeRequest> VehicleChangeRequests { get; }
    IQueryable<ParkingRenewalRequest> ParkingRenewalRequests { get; }
    IQueryable<ParkingRefund> ParkingRefunds { get; }
    IQueryable<ParkingRenewalPolicy> ParkingRenewalPolicies { get; }
    IQueryable<ResidentImportAudit> ResidentImportAudits { get; }
    IQueryable<SosAlert> SosAlerts { get; }
    IQueryable<UtilityTariff> UtilityTariffs { get; }
    IQueryable<UtilityMeterRecord> UtilityMeterRecords { get; }
    IQueryable<MeterReadingAdjustment> MeterReadingAdjustments { get; }
    IQueryable<RoomUtilityBill> RoomUtilityBills { get; }
    IQueryable<PaymentTransaction> PaymentTransactions { get; }
    IQueryable<PaymentException> PaymentExceptions { get; }
    IQueryable<OperationalNotice> OperationalNotices { get; }
    IQueryable<NoticeTarget> NoticeTargets { get; }
    IQueryable<NoticeTranslation> NoticeTranslations { get; }

    Task AddAsync<TEntity>(TEntity entity, CancellationToken cancellationToken = default) where TEntity : class;
    void Update<TEntity>(TEntity entity) where TEntity : class;
    void Remove<TEntity>(TEntity entity) where TEntity : class;
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    Task ExecuteSerializableTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken = default);
}
