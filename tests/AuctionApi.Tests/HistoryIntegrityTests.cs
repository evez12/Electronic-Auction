using System.Net;
using System.Net.Http.Json;

namespace AuctionApi.Tests;

/// <summary>Requirement: bid history integrity.</summary>
public class HistoryIntegrityTests(AuctionApiFactory factory) : IClassFixture<AuctionApiFactory>
{
    [Fact]
    public async Task Tampering_with_a_stored_bid_is_detected_by_the_hash_chain()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var alice = await factory.RegisterUserAsync("alice");
        var bob = await factory.RegisterUserAsync("bob");
        var auction = await seller.CreateAuctionAsync(200m);

        Assert.Equal(HttpStatusCode.Created, (await alice.BidAsync(auction.Id, 210m)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bob.BidAsync(auction.Id, 220m)).StatusCode);

        var before = await seller.Client.VerifyAsync(auction.Id);
        Assert.True(before.Valid);
        Assert.Equal(2, before.CheckedBids);

        // The lab endpoint lets anybody rewrite a bid directly in the database.
        var firstBid = (await seller.Client.GetBidsAsync(auction.Id))[0];
        var tamper = await bob.Client.PutAsJsonAsync($"/api/vulnerable/bids/{firstBid.Id}", new { amount = 1m });
        Assert.Equal(HttpStatusCode.OK, tamper.StatusCode);

        // Even with the database modified, the verification endpoint exposes the manipulation.
        var after = await seller.Client.VerifyAsync(auction.Id);
        Assert.False(after.Valid);
        Assert.Equal(1, after.FirstInvalidSequence);
    }

    [Fact]
    public async Task Secure_api_offers_no_way_to_edit_or_delete_a_bid()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var alice = await factory.RegisterUserAsync("alice");
        var auction = await seller.CreateAuctionAsync(200m);
        await alice.BidAsync(auction.Id, 210m);
        var bid = (await seller.Client.GetBidsAsync(auction.Id))[0];

        var put = await alice.Client.PutAsJsonAsync($"/api/auctions/{auction.Id}/bids/{bid.Id}", new { amount = 1m });
        var delete = await alice.Client.DeleteAsync($"/api/auctions/{auction.Id}/bids/{bid.Id}");

        Assert.Contains(put.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Contains(delete.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.True((await seller.Client.VerifyAsync(auction.Id)).Valid);
    }
}
