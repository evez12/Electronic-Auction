using AuctionApi.Domain;
using AuctionApi.Dtos;

namespace AuctionApi.Infrastructure;

public static class Money
{
    public static long ToQepik(decimal azn) =>
        decimal.ToInt64(decimal.Round(azn * 100m, 0, MidpointRounding.AwayFromZero));

    public static decimal ToAzn(long qepik) => qepik / 100m;
}

public static class Mapping
{
    /// <summary>SQLite returns DateTime with Kind=Unspecified; every stored value is UTC.</summary>
    public static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    public static AuctionDto ToDto(this Auction a)
    {
        decimal? winning = null;
        if (a.WinnerId.HasValue && a.WinningPriceQepik.HasValue)
        {
            winning = Money.ToAzn(a.WinningPriceQepik.Value);
        }

        return new AuctionDto(
            a.Id,
            a.Title,
            a.Description,
            a.SellerId,
            a.Seller?.Username ?? string.Empty,
            Money.ToAzn(a.StartingPriceQepik),
            Money.ToAzn(a.CurrentPriceQepik),
            a.BidCount,
            Utc(a.EndsAt),
            a.Status.ToString(),
            a.Winner?.Username,
            winning);
    }

    public static BidDto ToDto(this Bid b, string bidderName) =>
        new(b.Id, b.Sequence, bidderName, Money.ToAzn(b.AmountQepik), Utc(b.PlacedAt), b.Hash);
}
