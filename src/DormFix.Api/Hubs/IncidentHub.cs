namespace DormFix.Api.Hubs;

using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Hubs;
using Microsoft.Extensions.Logging;

/// <summary>
/// API-level SignalR IncidentHub inheriting from Infrastructure IncidentHub.
/// Provides real-time notifications to 'wardens' and 'user_{id}' groups.
/// </summary>
public class IncidentHub : DormFix.Infrastructure.Hubs.IncidentHub
{
    public IncidentHub(DormFixDbContext context, ILogger<DormFix.Infrastructure.Hubs.IncidentHub> logger, WardenConnectionRegistry wardenConnections)
        : base(context, logger, wardenConnections) { }
}
