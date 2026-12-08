using System.Net;
using System.Net.Http.Json;

namespace AuctionApi.Tests;

public class AuctionLifecycleTests(AuctionApiFactory factory) : IClassFixture<AuctionApiFactory>
{
    [Fact]
    public async Task Winner_is_determined_when_the_time_is_over_and_late_bids_are_refused()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var alice = await factory.RegisterUserAsync("alice");
        var bob = await factory.RegisterUserAsync("bob");
        var auction = await seller.CreateAuctionAsync(200m, seconds: 3);

        Assert.Equal(HttpStatusCode.Created, (await alice.BidAsync(auction.Id, 210m)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bob.BidAsync(auction.Id, 240m)).StatusCode);

        var closed = await WaitUntilClosedAsync(seller.Client, auction.Id);

        Assert.Equal("Closed", closed.Status);
        Assert.Equal(bob.Username, closed.WinnerName);
        Assert.Equal(240m, closed.WinningPrice);

        Assert.Equal(HttpStatusCode.Conflict, (await alice.BidAsync(auction.Id, 500m)).StatusCode);
    }

    [Fact]
    public async Task Auction_without_bids_closes_without_a_winner()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var auction = await seller.CreateAuctionAsync(50m, seconds: 2);

        var closed = await WaitUntilClosedAsync(seller.Client, auction.Id);

        Assert.Null(closed.WinnerName);
        Assert.Null(closed.WinningPrice);
    }

    [Fact]
    public async Task Auction_duration_is_validated_on_the_server()
    {
        var seller = await factory.RegisterUserAsync("seller");

        var past = await seller.Client.PostAsJsonAsync("/api/auctions",
            new { title = "Too late", description = "d", startingPrice = 10m, endsAt = DateTime.UtcNow.AddMinutes(-1) });

        Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);
    }

    private static async Task<AuctionApi.Dtos.AuctionDto> WaitUntilClosedAsync(HttpClient client, Guid id)
    {
        for (var i = 0; i < 40; i++)
        {
            var auction = await client.GetAuctionAsync(id);
            if (auction.Status == "Closed") return auction;
            await Task.Delay(250);
        }

        throw new TimeoutException("The auction was not closed by the background job in time.");
    }
}
