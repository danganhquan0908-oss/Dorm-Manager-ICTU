using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using System.Data;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Infrastructure.Data;

/// <summary>
/// Entity Framework Core database context implementing IDormFixDbContext.
/// </summary>
public class DormFixDbContext : DbContext, IDormFixDbContext
{
    public DormFixDbContext(DbContextOptions<DormFixDbContext> options) : base(options)
    {
    }

    public DbSet<Building> Buildings => Set<Building>();
    public DbSet<Room> Rooms => Set<Room>();
    public DbSet<User> Users => Set<User>();
    public DbSet<EquipmentCategory> EquipmentCategories => Set<EquipmentCategory>();
    public DbSet<TriageKeyword> TriageKeywords => Set<TriageKeyword>();
    public DbSet<IncidentReport> IncidentReports => Set<IncidentReport>();
    public DbSet<ReportAttachment> ReportAttachments => Set<ReportAttachment>();
    public DbSet<ReportStatusLog> ReportStatusLogs => Set<ReportStatusLog>();
    public DbSet<RoomAssignment> RoomAssignments => Set<RoomAssignment>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<ParkingContract> ParkingContracts => Set<ParkingContract>();
    public DbSet<VehicleChangeRequest> VehicleChangeRequests => Set<VehicleChangeRequest>();
    public DbSet<ParkingRenewalRequest> ParkingRenewalRequests => Set<ParkingRenewalRequest>();
    public DbSet<ParkingRefund> ParkingRefunds => Set<ParkingRefund>();
    public DbSet<ParkingRenewalPolicy> ParkingRenewalPolicies => Set<ParkingRenewalPolicy>();
    public DbSet<ResidentImportAudit> ResidentImportAudits => Set<ResidentImportAudit>();
    public DbSet<SosAlert> SosAlerts => Set<SosAlert>();
    public DbSet<UtilityTariff> UtilityTariffs => Set<UtilityTariff>();
    public DbSet<UtilityMeterRecord> UtilityMeterRecords => Set<UtilityMeterRecord>();
    public DbSet<MeterReadingAdjustment> MeterReadingAdjustments => Set<MeterReadingAdjustment>();
    public DbSet<RoomUtilityBill> RoomUtilityBills => Set<RoomUtilityBill>();
    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
    public DbSet<PaymentException> PaymentExceptions => Set<PaymentException>();
    public DbSet<OperationalNotice> OperationalNotices => Set<OperationalNotice>();
    public DbSet<NoticeTarget> NoticeTargets => Set<NoticeTarget>();
    public DbSet<NoticeTranslation> NoticeTranslations => Set<NoticeTranslation>();

    // IDormFixDbContext explicit interface properties
    IQueryable<Building> IDormFixDbContext.Buildings => Buildings;
    IQueryable<Room> IDormFixDbContext.Rooms => Rooms;
    IQueryable<User> IDormFixDbContext.Users => Users;
    IQueryable<EquipmentCategory> IDormFixDbContext.EquipmentCategories => EquipmentCategories;
    IQueryable<TriageKeyword> IDormFixDbContext.TriageKeywords => TriageKeywords;
    IQueryable<IncidentReport> IDormFixDbContext.IncidentReports => IncidentReports;
    IQueryable<ReportAttachment> IDormFixDbContext.ReportAttachments => ReportAttachments;
    IQueryable<ReportStatusLog> IDormFixDbContext.ReportStatusLogs => ReportStatusLogs;
    IQueryable<RoomAssignment> IDormFixDbContext.RoomAssignments => RoomAssignments;
    IQueryable<Vehicle> IDormFixDbContext.Vehicles => Vehicles;
    IQueryable<ParkingContract> IDormFixDbContext.ParkingContracts => ParkingContracts;
    IQueryable<VehicleChangeRequest> IDormFixDbContext.VehicleChangeRequests => VehicleChangeRequests;
    IQueryable<ParkingRenewalRequest> IDormFixDbContext.ParkingRenewalRequests => ParkingRenewalRequests;
    IQueryable<ParkingRefund> IDormFixDbContext.ParkingRefunds => ParkingRefunds;
    IQueryable<ParkingRenewalPolicy> IDormFixDbContext.ParkingRenewalPolicies => ParkingRenewalPolicies;
    IQueryable<ResidentImportAudit> IDormFixDbContext.ResidentImportAudits => ResidentImportAudits;
    IQueryable<SosAlert> IDormFixDbContext.SosAlerts => SosAlerts;
    IQueryable<UtilityTariff> IDormFixDbContext.UtilityTariffs => UtilityTariffs;
    IQueryable<UtilityMeterRecord> IDormFixDbContext.UtilityMeterRecords => UtilityMeterRecords;
    IQueryable<MeterReadingAdjustment> IDormFixDbContext.MeterReadingAdjustments => MeterReadingAdjustments;
    IQueryable<RoomUtilityBill> IDormFixDbContext.RoomUtilityBills => RoomUtilityBills;
    IQueryable<PaymentTransaction> IDormFixDbContext.PaymentTransactions => PaymentTransactions;
    IQueryable<PaymentException> IDormFixDbContext.PaymentExceptions => PaymentExceptions;
    IQueryable<OperationalNotice> IDormFixDbContext.OperationalNotices => OperationalNotices;
    IQueryable<NoticeTarget> IDormFixDbContext.NoticeTargets => NoticeTargets;
    IQueryable<NoticeTranslation> IDormFixDbContext.NoticeTranslations => NoticeTranslations;

    async Task IDormFixDbContext.AddAsync<TEntity>(TEntity entity, CancellationToken cancellationToken) where TEntity : class
    {
        await Set<TEntity>().AddAsync(entity, cancellationToken);
    }

    void IDormFixDbContext.Update<TEntity>(TEntity entity) where TEntity : class
    {
        Set<TEntity>().Update(entity);
    }

    void IDormFixDbContext.Remove<TEntity>(TEntity entity) where TEntity : class
    {
        Set<TEntity>().Remove(entity);
    }

    async Task IDormFixDbContext.ExecuteSerializableTransactionAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken)
    {
        await using var transaction = await Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        try
        {
            await operation(cancellationToken);
            await SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(DormFixDbContext).Assembly);

        if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var index in entityType.GetIndexes())
                {
                    var filter = index.GetFilter();
                    if (!string.IsNullOrWhiteSpace(filter) && filter.Contains('['))
                    {
                        index.SetFilter(filter.Replace('[', '"').Replace(']', '"'));
                    }
                }

                foreach (var checkConstraint in entityType.GetCheckConstraints().ToList())
                {
                    if (!string.IsNullOrWhiteSpace(checkConstraint.Name)
                        && !string.IsNullOrWhiteSpace(checkConstraint.Sql)
                        && checkConstraint.Sql.Contains('['))
                    {
                        var constraintName = checkConstraint.Name;
                        var convertedSql = checkConstraint.Sql.Replace('[', '"').Replace(']', '"');
                        entityType.RemoveCheckConstraint(constraintName);
                        entityType.AddCheckConstraint(constraintName, convertedSql);
                    }
                }
            }
        }
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var auditEntries = ChangeTracker.Entries<ReportStatusLog>();
        if (auditEntries.Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Lịch sử phiếu là append-only và không thể sửa hoặc xóa.");
        }

        var entries = ChangeTracker.Entries<IncidentReport>();
        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.RowVersion == null || entry.Entity.RowVersion.Length == 0)
                {
                    entry.Entity.RowVersion = Guid.NewGuid().ToByteArray();
                }
            }
            else if (entry.State == EntityState.Modified)
            {
                // Refresh row version token on update
                entry.Entity.RowVersion = Guid.NewGuid().ToByteArray();
                entry.Entity.UpdatedAt = DateTime.UtcNow;
            }
        }

        return base.SaveChangesAsync(cancellationToken);
    }
}
