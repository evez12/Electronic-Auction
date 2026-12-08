using AuctionApi.Data;
using AuctionApi.Domain;
using AuctionApi.Dtos;
using AuctionApi.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AuctionApi.Services;

public enum BidOutcome
{
    Placed,
    NotFound,
    Closed,
    OwnAuction,
    TooLow
}

public sealed record BidResult(BidOutcome Outcome, BidDto? Bid = null, decimal? CurrentPrice = null);

public sealed class BiddingService(AuctionDbContext db, IntegrityService integrity, ILogger<BiddingService> log)
{
    // SQLite allows a single writer. The gate keeps bid placement strictly ordered inside this process
    // and prevents "database is locked" errors. Correctness does NOT depend on it: the conditional UPDATE
    // below is atomic at database level (this is what protects PostgreSQL / SQL Server as well).
    private static readonly SemaphoreSlim WriteGate = new(1, 1);

    public async Task<BidResult> PlaceBidAsync(Guid auctionId, Guid bidderId, string bidderName, decimal amount, CancellationToken ct)
    {
        var amountQepik = Money.ToQepik(amount);

        await WriteGate.WaitAsync(ct);
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            // Server-side validation with the SERVER clock and the price stored in the database.
            // One atomic statement checks status, deadline, ownership and price and applies the new price.
            var now = DateTime.UtcNow;
            var updated = await db.Auctions
                .Where(a => a.Id == auctionId
                            && a.Status == AuctionStatus.Open
                            && a.EndsAt > now
                            && a.SellerId != bidderId
                            && a.CurrentPriceQepik < amountQepik)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.CurrentPriceQepik, amountQepik)
                    .SetProperty(a => a.CurrentBidderId, (Guid?)bidderId)
                    .SetProperty(a => a.BidCount, a => a.BidCount + 1), ct);

            if (updated == 0)
            {
                await tx.RollbackAsync(ct);
                return await DiagnoseAsync(auctionId, bidderId, now, ct);
            }

            var auction = await db.Auctions.AsNoTracking().SingleAsync(a => a.Id == auctionId, ct);

            var previousHash = await db.Bids
                .Where(b => b.AuctionId == auctionId)
                .OrderByDescending(b => b.Sequence)
                .Select(b => b.Hash)
                .FirstOrDefaultAsync(ct) ?? IntegrityService.GenesisHash;

            var bid = new Bid
            {
                AuctionId = auctionId,
                BidderId = bidderId,
                Sequence = auction.BidCount,
                AmountQepik = amountQepik,
                PlacedAt = DateTime.UtcNow,
                PreviousHash = previousHash
            };
            bid.Hash = integrity.ComputeHash(auctionId, bid.Sequence, bidderId, amountQepik, bid.PlacedAt, previousHash);

            db.Bids.Add(bid);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            log.LogInformation("Bid accepted: auction {AuctionId} sequence {Sequence} amount {Amount} bidder {BidderId}",
                auctionId, bid.Sequence, amount, bidderId);

            return new BidResult(BidOutcome.Placed, bid.ToDto(bidderName), amount);
        }
        finally
        {
            WriteGate.Release();
        }
    }

    private async Task<BidResult> DiagnoseAsync(Guid auctionId, Guid bidderId, DateTime now, CancellationToken ct)
    {
        var auction = await db.Auctions.AsNoTracking().FirstOrDefaultAsync(a => a.Id == auctionId, ct);

        BidResult result;
        if (auction is null)
        {
            result = new BidResult(BidOutcome.NotFound);
        }
        else if (auction.Status != AuctionStatus.Open || auction.EndsAt <= now)
        {
            result = new BidResult(BidOutcome.Closed);
        }
        else if (auction.SellerId == bidderId)
        {
            result = new BidResult(BidOutcome.OwnAuction);
        }
        else
        {
            result = new BidResult(BidOutcome.TooLow, null, Money.ToAzn(auction.CurrentPriceQepik));
        }

        log.LogWarning("Bid rejected: auction {AuctionId} bidder {BidderId} reason {Reason}", auctionId, bidderId, result.Outcome);
        return result;
    }
}
