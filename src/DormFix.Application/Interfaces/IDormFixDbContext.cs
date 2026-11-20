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
    IQueryable<ResidentImportAudit> ResidentImportAudits { get; }
    IQueryable<SosAlert> SosAlerts { get; }

    Task AddAsync<TEntity>(TEntity entity, CancellationToken cancellationToken = default) where TEntity : class;
    void Update<TEntity>(TEntity entity) where TEntity : class;
    void Remove<TEntity>(TEntity entity) where TEntity : class;
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    Task ExecuteSerializableTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken = default);
}
