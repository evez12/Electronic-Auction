using System.Net;
using System.Net.Http.Json;
using AuctionApi.Dtos;

namespace AuctionApi.Tests;

/// <summary>Requirement: Race Condition. Current price 200, two users bid 220 and 250 at the same moment.</summary>
public class RaceConditionTests(AuctionApiFactory factory) : IClassFixture<AuctionApiFactory>
{
    [Fact]
    public async Task Vulnerable_endpoint_loses_the_higher_bid_when_two_bids_race()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var alice = await factory.RegisterUserAsync("alice");
        var bob = await factory.RegisterUserAsync("bob");
        var auction = await seller.CreateAuctionAsync(200m);

        // Both requests read the price 200 before either one writes (the lab endpoint widens the window).
        var bobBid = bob.Client.PostAsJsonAsync($"/api/vulnerable/auctions/{auction.Id}/bids", new { amount = 250m, delayMs = 300 });
        var aliceBid = alice.Client.PostAsJsonAsync($"/api/vulnerable/auctions/{auction.Id}/bids", new { amount = 220m, delayMs = 1000 });
        var responses = await Task.WhenAll(bobBid, aliceBid);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        var bids = await seller.Client.GetBidsAsync(auction.Id);
        var final = await seller.Client.GetAuctionAsync(auction.Id);

        Assert.Equal(250m, bids.Max(b => b.Amount));   // 250 AZN really was offered ...
        Assert.Equal(220m, final.CurrentPrice);        // ... but the final price is 220: lost update (BUG)
    }

    [Fact]
    public async Task Secure_endpoint_final_price_is_250_when_220_and_250_arrive_together()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var alice = await factory.RegisterUserAsync("alice");
        var bob = await factory.RegisterUserAsync("bob");

        for (var round = 0; round < 10; round++)
        {
            var auction = await seller.CreateAuctionAsync(200m);

            var responses = await Task.WhenAll(alice.BidAsync(auction.Id, 220m), bob.BidAsync(auction.Id, 250m));

            // 250 is always accepted; 220 is accepted only if it was processed first.
            Assert.Equal(HttpStatusCode.Created, responses[1].StatusCode);
            Assert.Contains(responses[0].StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict });

            var final = await seller.Client.GetAuctionAsync(auction.Id);
            var bids = await seller.Client.GetBidsAsync(auction.Id);

            Assert.Equal(250m, final.CurrentPrice);
            Assert.Equal(250m, bids[^1].Amount);
            Assert.True((await seller.Client.VerifyAsync(auction.Id)).Valid);
        }
    }

    [Fact]
    public async Task Secure_endpoint_keeps_history_ordered_under_heavy_concurrency()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var bidders = new List<TestUser>();
        for (var i = 0; i < 5; i++) bidders.Add(await factory.RegisterUserAsync($"b{i}"));

        var auction = await seller.CreateAuctionAsync(200m);

        // 20 bids (201 .. 220) sent at the same time from 5 users.
        var tasks = Enumerable.Range(1, 20)
            .Select(i => bidders[i % bidders.Count].BidAsync(auction.Id, 200m + i))
            .ToList();
        var responses = await Task.WhenAll(tasks);

        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));

        var final = await seller.Client.GetAuctionAsync(auction.Id);
        var bids = await seller.Client.GetBidsAsync(auction.Id);

        Assert.Equal(220m, final.CurrentPrice);                                   // the highest offer always wins
        Assert.Equal(responses.Count(r => r.StatusCode == HttpStatusCode.Created), bids.Count);
        Assert.Equal(Enumerable.Range(1, bids.Count), bids.Select(b => b.Sequence)); // no gaps, no duplicates
        for (var i = 1; i < bids.Count; i++)
        {
            Assert.True(bids[i].Amount > bids[i - 1].Amount, "History must be strictly increasing.");
        }
        Assert.True((await seller.Client.VerifyAsync(auction.Id)).Valid);
    }
}
