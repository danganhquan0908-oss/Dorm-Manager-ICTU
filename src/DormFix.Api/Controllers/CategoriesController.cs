using DormFix.Application.DTOs.Categories;
using DormFix.Application.DTOs.Common;
using DormFix.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class CategoriesController : ControllerBase
{
    private readonly DormFixDbContext _context;

    public CategoriesController(DormFixDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Retrieves all active equipment categories (e.g., Điện, Nước, Nội thất, Mạng/Wifi, Hạ tầng, Khác).
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<List<EquipmentCategoryDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCategories()
    {
        var categories = await _context.EquipmentCategories
            .Where(c => c.IsActive)
            .OrderBy(c => c.Id)
            .Select(c => new EquipmentCategoryDto
            {
                Id = c.Id,
                Name = c.Name,
                DefaultPriority = c.DefaultPriority,
                IsActive = c.IsActive
            })
            .ToListAsync();

        return Ok(ApiResponse<List<EquipmentCategoryDto>>.Ok(categories));
    }
}
