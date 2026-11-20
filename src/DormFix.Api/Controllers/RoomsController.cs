using DormFix.Application.DTOs.Common;
using DormFix.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class RoomsController : ControllerBase
{
    private readonly DormFixDbContext _context;

    public RoomsController(DormFixDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Retrieves rooms by building or QR token.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetRooms([FromQuery] string? buildingCode, [FromQuery] string? qrToken)
    {
        var query = _context.Rooms
            .Include(r => r.Building)
            .AsNoTracking()
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(buildingCode))
        {
            query = query.Where(r => r.Building != null && r.Building.Code.ToLower() == buildingCode.ToLower());
        }

        if (!string.IsNullOrWhiteSpace(qrToken))
        {
            query = query.Where(r => r.QrToken != null && r.QrToken.ToLower() == qrToken.ToLower());
        }

        var rooms = await query
            .Select(r => new
            {
                r.Id,
                r.RoomNumber,
                r.Floor,
                r.QrToken,
                BuildingId = r.BuildingId,
                BuildingCode = r.Building != null ? r.Building.Code : "",
                BuildingName = r.Building != null ? r.Building.Name : ""
            })
            .ToListAsync();

        return Ok(ApiResponse<object>.Ok(rooms));
    }
}
