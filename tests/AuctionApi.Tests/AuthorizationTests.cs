using System.Net;
using System.Net.Http.Json;

namespace AuctionApi.Tests;

/// <summary>Requirement: resource-based authorization (who may do what with which auction).</summary>
public class AuthorizationTests(AuctionApiFactory factory) : IClassFixture<AuctionApiFactory>
{
    [Fact]
    public async Task Vulnerable_endpoint_lets_any_user_close_someone_elses_auction()
    {
        var victim = await factory.RegisterUserAsync("victim");
        var attacker = await factory.RegisterUserAsync("attacker");
        var auction = await victim.CreateAuctionAsync(200m);

        var response = await attacker.Client.PostAsync($"/api/vulnerable/auctions/{auction.Id}/close", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);   // BUG
        Assert.Equal("Closed", (await victim.Client.GetAuctionAsync(auction.Id)).Status);
    }

    [Fact]
    public async Task Secure_endpoint_allows_only_the_owner_or_an_admin_to_close()
    {
        var owner = await factory.RegisterUserAsync("owner");
        var attacker = await factory.RegisterUserAsync("attacker");
        var admin = await factory.LoginAsync(AuctionApiFactory.AdminUsername, AuctionApiFactory.AdminPassword);

        var protectedAuction = await owner.CreateAuctionAsync(200m);
        var denied = await attacker.Client.PostAsync($"/api/auctions/{protectedAuction.Id}/close", null);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("Open", (await owner.Client.GetAuctionAsync(protectedAuction.Id)).Status);

        var byOwner = await owner.Client.PostAsync($"/api/auctions/{protectedAuction.Id}/close", null);
        Assert.Equal(HttpStatusCode.OK, byOwner.StatusCode);
        Assert.Equal("Closed", (await owner.Client.GetAuctionAsync(protectedAuction.Id)).Status);

        var otherAuction = await owner.CreateAuctionAsync(100m);
        var byAdmin = await admin.Client.PostAsync($"/api/auctions/{otherAuction.Id}/close", null);
        Assert.Equal(HttpStatusCode.OK, byAdmin.StatusCode);
    }

    [Fact]
    public async Task Seller_cannot_bid_on_their_own_auction()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var auction = await seller.CreateAuctionAsync(200m);

        var response = await seller.BidAsync(auction.Id, 500m);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(200m, (await seller.Client.GetAuctionAsync(auction.Id)).CurrentPrice);
    }

    [Fact]
    public async Task Anonymous_users_can_read_but_not_write()
    {
        var anonymous = factory.CreateClient();
        var seller = await factory.RegisterUserAsync("seller");
        var auction = await seller.CreateAuctionAsync(200m);

        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/auctions")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync($"/api/auctions/{auction.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsJsonAsync($"/api/auctions/{auction.Id}/bids", new { amount = 300m })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsync($"/api/auctions/{auction.Id}/close", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/admin/users")).StatusCode);
    }

    [Fact]
    public async Task Admin_endpoints_are_closed_to_normal_users()
    {
        var user = await factory.RegisterUserAsync("normal");
        var admin = await factory.LoginAsync(AuctionApiFactory.AdminUsername, AuctionApiFactory.AdminPassword);

        Assert.Equal(HttpStatusCode.Forbidden, (await user.Client.GetAsync("/api/admin/users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.Client.GetAsync("/api/admin/users")).StatusCode);
    }
}
