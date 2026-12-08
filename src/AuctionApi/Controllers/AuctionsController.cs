using AuctionApi.Data;
using AuctionApi.Dtos;
using AuctionApi.Infrastructure;
using AuctionApi.Security;
using AuctionApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace AuctionApi.Controllers;

[ApiController]
[Route("api/auctions")]
public class AuctionsController(
    AuctionService auctions,
    BiddingService bidding,
    AuctionDbContext db,
    IntegrityService integrity,
    IAuthorizationService authorization,
    ILogger<AuctionsController> log) : ControllerBase
{
    /// <summary>Lists auctions. status = open (default) | closed | all.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<AuctionDto>>> List(
        [FromQuery] string? search,
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        if (search is { Length: > 100 })
        {
            return ValidationProblem("The search text must be at most 100 characters.");
        }

        return Ok(await auctions.ListAsync(search, status, page, pageSize, ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<AuctionDto>> Get(Guid id, CancellationToken ct)
    {
        var auction = await auctions.GetAsync(id, ct);
        return auction is null ? NotFound() : Ok(auction);
    }

    /// <summary>Creates an auction owned by the authenticated user.</summary>
    [HttpPost]
    [Authorize]
    public async Task<ActionResult<AuctionDto>> Create(CreateAuctionDto dto, CancellationToken ct)
    {
        var (auction, error) = await auctions.CreateAsync(User.GetUserId(), dto, ct);
        if (auction is null)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: error);
        }

        return CreatedAtAction(nameof(Get), new { id = auction.Id }, auction);
    }

    /// <summary>
    /// Places a bid. Price, deadline and ownership are checked on the server inside one atomic operation.
    /// Rate limited per user.
    /// </summary>
    [HttpPost("{id:guid}/bids")]
    [Authorize]
    [EnableRateLimiting("bids")]
    public async Task<IActionResult> PlaceBid(Guid id, PlaceBidDto dto, CancellationToken ct)
    {
        var result = await bidding.PlaceBidAsync(id, User.GetUserId(), User.GetUserName(), dto.Amount, ct);

        return result.Outcome switch
        {
            BidOutcome.Placed => StatusCode(StatusCodes.Status201Created, result.Bid),
            BidOutcome.NotFound => NotFound(),
            BidOutcome.Closed => Problem(statusCode: StatusCodes.Status409Conflict, title: "The auction has ended or is closed."),
            BidOutcome.OwnAuction => Problem(statusCode: StatusCodes.Status403Forbidden, title: "You cannot bid on your own auction."),
            _ => Problem(statusCode: StatusCodes.Status409Conflict,
                title: $"Your bid must be higher than the current price ({result.CurrentPrice:0.00} AZN).")
        };
    }

    /// <summary>Full bid history in order. The API offers no way to edit or delete a bid.</summary>
    [HttpGet("{id:guid}/bids")]
    public async Task<ActionResult<IReadOnlyList<BidDto>>> Bids(Guid id, CancellationToken ct)
    {
        if (!await db.Auctions.AnyAsync(a => a.Id == id, ct))
        {
            return NotFound();
        }

        var bids = await db.Bids.AsNoTracking()
            .Where(b => b.AuctionId == id)
            .Include(b => b.Bidder)
            .OrderBy(b => b.Sequence)
            .ToListAsync(ct);

        return Ok(bids.Select(b => b.ToDto(b.Bidder?.Username ?? string.Empty)).ToList());
    }

    /// <summary>Recomputes the HMAC hash chain of the bid history and reports whether it is intact.</summary>
    [HttpGet("{id:guid}/bids/verify")]
    public async Task<ActionResult<IntegrityReportDto>> VerifyBids(Guid id, CancellationToken ct)
    {
        var auction = await db.Auctions.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (auction is null)
        {
            return NotFound();
        }

        var bids = await db.Bids.AsNoTracking().Where(b => b.AuctionId == id).ToListAsync(ct);
        var report = integrity.Verify(auction, bids);

        if (!report.Valid)
        {
            log.LogCritical("Bid history integrity violation in auction {AuctionId}: {Message} (sequence {Sequence})",
                id, report.Message, report.FirstInvalidSequence);
        }

        return Ok(report);
    }

    /// <summary>Ends the auction now and fixes the winner. Only the owner or an administrator may do this.</summary>
    [HttpPost("{id:guid}/close")]
    [Authorize]
    public async Task<ActionResult<AuctionDto>> Close(Guid id, CancellationToken ct)
    {
        var auction = await db.Auctions.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (auction is null)
        {
            return NotFound();
        }

        // Resource-based authorization: the decision depends on the auction itself.
        var decision = await authorization.AuthorizeAsync(User, auction, Policies.AuctionOwnerOrAdmin);
        if (!decision.Succeeded)
        {
            log.LogWarning("Forbidden close attempt: user {UserId} on auction {AuctionId}", User.GetUserId(), id);
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only the auction owner or an administrator can close this auction.");
        }

        if (!await auctions.CloseNowAsync(id, ct))
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The auction is already closed.");
        }

        return Ok(await auctions.GetAsync(id, ct));
    }
}
