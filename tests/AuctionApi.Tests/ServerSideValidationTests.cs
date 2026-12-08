using System.Net;
using System.Net.Http.Json;

namespace AuctionApi.Tests;

/// <summary>Requirement: server-side price and deadline validation (never trust the client).</summary>
public class ServerSideValidationTests(AuctionApiFactory factory) : IClassFixture<AuctionApiFactory>
{
    [Fact]
    public async Task Vulnerable_endpoint_accepts_a_lower_bid_when_the_client_lies_about_the_price()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var alice = await factory.RegisterUserAsync("alice");
        var bob = await factory.RegisterUserAsync("bob");
        var auction = await seller.CreateAuctionAsync(200m);

        Assert.Equal(HttpStatusCode.Created, (await alice.BidAsync(auction.Id, 300m)).StatusCode);

        var attack = await bob.Client.PostAsJsonAsync($"/api/vulnerable/auctions/{auction.Id}/bids",
            new { amount = 150m, knownCurrentPrice = 0m });

        Assert.Equal(HttpStatusCode.OK, attack.StatusCode);                              // accepted (BUG)
        Assert.Equal(150m, (await seller.Client.GetAuctionAsync(auction.Id)).CurrentPrice); // price went DOWN
    }

    [Fact]
    public async Task Secure_endpoint_ignores_client_supplied_price_and_rejects_lower_bids()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var alice = await factory.RegisterUserAsync("alice");
        var bob = await factory.RegisterUserAsync("bob");
        var auction = await seller.CreateAuctionAsync(200m);

        Assert.Equal(HttpStatusCode.Created, (await alice.BidAsync(auction.Id, 300m)).StatusCode);

        var attack = await bob.Client.PostAsync($"/api/auctions/{auction.Id}/bids",
            TestExtensions.RawJson("{\"amount\":150,\"knownCurrentPrice\":0}"));

        Assert.Equal(HttpStatusCode.Conflict, attack.StatusCode);
        Assert.Equal(300m, (await seller.Client.GetAuctionAsync(auction.Id)).CurrentPrice);

        // An equal bid is also rejected: the offer must be strictly higher.
        Assert.Equal(HttpStatusCode.Conflict, (await bob.BidAsync(auction.Id, 300m)).StatusCode);
    }

    [Fact]
    public async Task Vulnerable_endpoint_accepts_a_late_bid_when_the_client_lies_about_the_time()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var bob = await factory.RegisterUserAsync("bob");
        var auction = await seller.CreateAuctionAsync(200m, seconds: 2);

        await Task.Delay(2600);   // the auction is over now

        var attack = await bob.Client.PostAsJsonAsync($"/api/vulnerable/auctions/{auction.Id}/bids",
            new { amount = 999m, submittedAt = DateTime.UtcNow.AddHours(-1) });

        Assert.Equal(HttpStatusCode.OK, attack.StatusCode);   // accepted after the deadline (BUG)
    }

    [Fact]
    public async Task Secure_endpoint_uses_the_server_clock_and_rejects_late_bids()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var bob = await factory.RegisterUserAsync("bob");
        var auction = await seller.CreateAuctionAsync(200m, seconds: 2);

        await Task.Delay(2600);

        var attack = await bob.Client.PostAsync($"/api/auctions/{auction.Id}/bids",
            TestExtensions.RawJson($"{{\"amount\":999,\"submittedAt\":\"{DateTime.UtcNow.AddHours(-1):O}\"}}"));

        Assert.Equal(HttpStatusCode.Conflict, attack.StatusCode);
        Assert.Equal(200m, (await seller.Client.GetAuctionAsync(auction.Id)).CurrentPrice);
    }
}
