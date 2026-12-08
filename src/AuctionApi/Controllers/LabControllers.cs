using AuctionApi.Data;
using AuctionApi.Domain;
using AuctionApi.Dtos;
using AuctionApi.Infrastructure;
using AuctionApi.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AuctionApi.Controllers;

// ======================================================================================
//  SECURITY LAB - INTENTIONALLY VULNERABLE CODE. NEVER ENABLE IN PRODUCTION.
//  Every endpoint below is the "before" picture of a security problem. The secure
//  implementation lives in the normal controllers. Both are tested side by side.
//  Available only when Lab:EnableVulnerableEndpoints = true (Development).
// ======================================================================================

public class VulnerableRegisterModel
{
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? Role { get; set; }
}

public class VulnerableBidRequest
{
    public decimal Amount { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public decimal? KnownCurrentPrice { get; set; }
    public int DelayMs { get; set; }
}

public class VulnerableEditBidRequest
{
    public decimal Amount { get; set; }
}

[ApiController]
[Route("api/vulnerable")]
[LabEndpoint]
public class VulnerableController(AuctionDbContext db, IConfiguration cfg, IPasswordHasher<AppUser> hasher) : ControllerBase
{
    /// <summary>VULNERABLE: mass assignment. The client decides its own role.</summary>
    [HttpPost("register")]
    public async Task<IActionResult> Register(VulnerableRegisterModel model)
    {
        var user = new AppUser { Username = model.Username, Email = model.Email, Role = model.Role ?? Roles.User };
        user.PasswordHash = hasher.HashPassword(user, model.Password);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return Ok(new UserDto(user.Id, user.Username, user.Email, user.Role));
    }

    /// <summary>VULNERABLE: SQL injection. User input is concatenated into the SQL text.</summary>
    [HttpGet("auctions/search")]
    public async Task<IActionResult> Search([FromQuery] string title = "")
    {
#pragma warning disable EF1002
        var sql = "SELECT * FROM Auctions WHERE Status = 'Open' AND Title LIKE '%" + title + "%'";
        var rows = await db.Auctions.FromSqlRaw(sql).AsNoTracking().ToListAsync();
#pragma warning restore EF1002
        return Ok(rows.Select(a => new { a.Id, a.Title, Status = a.Status.ToString(), Price = Money.ToAzn(a.CurrentPriceQepik) }));
    }

    /// <summary>
    /// VULNERABLE: (1) read-check-write without atomicity = race condition / lost update,
    /// (2) trusts the client's clock and the client's idea of the current price,
    /// (3) no rate limiting, (4) no history integrity data.
    /// </summary>
    [HttpPost("auctions/{id:guid}/bids")]
    [Authorize]
    public async Task<IActionResult> Bid(Guid id, VulnerableBidRequest req)
    {
        var auction = await db.Auctions.FirstOrDefaultAsync(a => a.Id == id);
        if (auction is null) return NotFound();

        var submittedAt = req.SubmittedAt?.ToUniversalTime() ?? DateTime.UtcNow;          // client controlled
        var knownPrice = req.KnownCurrentPrice ?? Money.ToAzn(auction.CurrentPriceQepik);  // client controlled

        if (submittedAt > auction.EndsAt) return BadRequest(new { error = "Auction has ended." });
        if (req.Amount <= knownPrice) return BadRequest(new { error = "Bid is too low." });

        // Simulates slow processing and widens the race window so the problem is reproducible.
        if (req.DelayMs > 0) await Task.Delay(Math.Min(req.DelayMs, 5000));

        var qepik = Money.ToQepik(req.Amount);
        var sequence = await db.Bids.CountAsync(b => b.AuctionId == id) + 1;

        // Blind overwrite of the price that was read earlier: the later writer wins, even with a lower amount.
        auction.CurrentPriceQepik = qepik;
        auction.CurrentBidderId = User.GetUserId();
        auction.BidCount = sequence;

        db.Bids.Add(new Bid
        {
            AuctionId = id,
            BidderId = User.GetUserId(),
            Sequence = sequence,
            AmountQepik = qepik,
            PlacedAt = DateTime.UtcNow,
            PreviousHash = string.Empty,
            Hash = string.Empty
        });
        await db.SaveChangesAsync();

        return Ok(new { auctionId = id, currentPrice = Money.ToAzn(auction.CurrentPriceQepik), sequence });
    }

    /// <summary>VULNERABLE: any signed-in user can rewrite any bid (history tampering).</summary>
    [HttpPut("bids/{id:guid}")]
    [Authorize]
    public async Task<IActionResult> EditBid(Guid id, VulnerableEditBidRequest req)
    {
        var bid = await db.Bids.FirstOrDefaultAsync(b => b.Id == id);
        if (bid is null) return NotFound();

        bid.AmountQepik = Money.ToQepik(req.Amount);
        await db.SaveChangesAsync();
        return Ok(new { bid.Id, bid.Sequence, amount = Money.ToAzn(bid.AmountQepik) });
    }

    /// <summary>VULNERABLE: broken object level authorization. Any signed-in user can close any auction.</summary>
    [HttpPost("auctions/{id:guid}/close")]
    [Authorize]
    public async Task<IActionResult> Close(Guid id)
    {
        var auction = await db.Auctions.FirstOrDefaultAsync(a => a.Id == id);
        if (auction is null) return NotFound();

        auction.Status = AuctionStatus.Closed;
        auction.ClosedAt = DateTime.UtcNow;
        auction.WinnerId = auction.CurrentBidderId;
        auction.WinningPriceQepik = auction.CurrentPriceQepik;
        await db.SaveChangesAsync();
        return Ok(new { auction.Id, Status = auction.Status.ToString() });
    }

    /// <summary>VULNERABLE: error handling leaks the stack trace, the connection string and the JWT signing key.</summary>
    [HttpGet("crash")]
    public IActionResult Crash()
    {
        try
        {
            throw new InvalidOperationException("Could not open the database.");
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new
            {
                error = ex.ToString(),
                connectionString = cfg.GetConnectionString("Default"),
                jwtKey = cfg["Jwt:Key"]
            });
        }
    }
}

/// <summary>Secure counterpart used to show the safe error response (see ExceptionHandlingMiddleware).</summary>
[ApiController]
[Route("api/diagnostics")]
[LabEndpoint]
public class DiagnosticsController : ControllerBase
{
    [HttpGet("fault")]
    public IActionResult Fault() =>
        throw new InvalidOperationException("Sensitive internal detail: Data Source=auction.db; key=SuperSecretValue");
}
