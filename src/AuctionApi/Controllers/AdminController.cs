using AuctionApi.Data;
using AuctionApi.Dtos;
using AuctionApi.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AuctionApi.Controllers;

[ApiController]
[Route("api/admin")]
[Authorize(Policy = Policies.AdminOnly)]
public class AdminController(AuctionDbContext db) : ControllerBase
{
    /// <summary>Role-based authorization example: administrators only.</summary>
    [HttpGet("users")]
    public async Task<ActionResult<IReadOnlyList<UserDto>>> Users(CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking().OrderBy(u => u.CreatedAt).ToListAsync(ct);
        return Ok(users.Select(u => new UserDto(u.Id, u.Username, u.Email, u.Role)).ToList());
    }
}
