using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AuctionApi.Domain;
using AuctionApi.Dtos;

namespace AuctionApi.Services;

/// <summary>
/// Bid history integrity: every bid stores an HMAC-SHA256 over its content and the hash of the previous bid.
/// Changing, deleting or reordering any bid breaks the chain. The HMAC key is a server secret, so someone
/// with write access to the database alone cannot recompute valid hashes.
/// </summary>
public sealed class IntegrityService(IConfiguration cfg)
{
    public const string GenesisHash = "GENESIS";

    private readonly byte[] _key = Encoding.UTF8.GetBytes(cfg["Integrity:Key"]!);

    public string ComputeHash(Guid auctionId, int sequence, Guid bidderId, long amountQepik, DateTime placedAt, string previousHash)
    {
        var payload = string.Create(
            CultureInfo.InvariantCulture,
            $"{auctionId:N}|{sequence}|{bidderId:N}|{amountQepik}|{placedAt.Ticks}|{previousHash}");
        return Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(payload)));
    }

    public IntegrityReportDto Verify(Auction auction, IReadOnlyList<Bid> bids)
    {
        var ordered = bids.OrderBy(b => b.Sequence).ToList();
        var previous = GenesisHash;
        var expectedSequence = 1;

        foreach (var bid in ordered)
        {
            if (bid.Sequence != expectedSequence)
            {
                return Fail(ordered.Count, expectedSequence, "A bid is missing or the order was changed.");
            }

            if (!SafeEquals(bid.PreviousHash, previous))
            {
                return Fail(ordered.Count, bid.Sequence, "The link to the previous bid is broken.");
            }

            var expected = ComputeHash(auction.Id, bid.Sequence, bid.BidderId, bid.AmountQepik, bid.PlacedAt, bid.PreviousHash);
            if (!SafeEquals(bid.Hash, expected))
            {
                return Fail(ordered.Count, bid.Sequence, "The content of this bid was modified.");
            }

            previous = bid.Hash;
            expectedSequence++;
        }

        if (ordered.Count != auction.BidCount)
        {
            return Fail(ordered.Count, ordered.Count + 1, "The number of stored bids does not match the auction.");
        }

        if (ordered.Count > 0 && ordered[^1].AmountQepik != auction.CurrentPriceQepik)
        {
            return Fail(ordered.Count, ordered[^1].Sequence, "The current price does not match the last bid.");
        }

        return new IntegrityReportDto(true, ordered.Count, null, "Bid history is intact.");
    }

    private static IntegrityReportDto Fail(int checkedBids, int sequence, string message) =>
        new(false, checkedBids, sequence, message);

    private static bool SafeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
