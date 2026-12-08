using System.Net;
using System.Net.Http.Json;

namespace AuctionApi.Tests;

public sealed class AuthLimitedFactory : AuctionApiFactory
{
    protected override Dictionary<string, string?> Overrides => new()
    {
        ["RateLimiting:Auth:PermitLimit"] = "5",
        ["RateLimiting:Auth:WindowSeconds"] = "60"
    };
}

public sealed class BidLimitedFactory : AuctionApiFactory
{
    protected override Dictionary<string, string?> Overrides => new()
    {
        ["RateLimiting:Bids:PermitLimit"] = "3",
        ["RateLimiting:Bids:WindowSeconds"] = "60"
    };
}

/// <summary>Requirement: rate limiting (brute force on login, bid flooding).</summary>
public class LoginRateLimitTests(AuthLimitedFactory factory) : IClassFixture<AuthLimitedFactory>
{
    [Fact]
    public async Task Password_guessing_is_stopped_after_five_attempts()
    {
        var client = factory.CreateClient();
        var statuses = new List<HttpStatusCode>();

        for (var i = 0; i < 8; i++)
        {
            var response = await client.PostAsJsonAsync("/api/auth/login",
                new { username = AuctionApiFactory.AdminUsername, password = $"wrong-guess-{i}" });
            statuses.Add(response.StatusCode);
        }

        Assert.All(statuses.Take(5), s => Assert.Equal(HttpStatusCode.Unauthorized, s));
        Assert.All(statuses.Skip(5), s => Assert.Equal(HttpStatusCode.TooManyRequests, s));
    }
}

public class BidRateLimitTests(BidLimitedFactory factory) : IClassFixture<BidLimitedFactory>
{
    [Fact]
    public async Task Secure_bid_endpoint_limits_a_user_while_the_vulnerable_one_does_not()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var alice = await factory.RegisterUserAsync("alice");
        var bob = await factory.RegisterUserAsync("bob");

        var secureAuction = await seller.CreateAuctionAsync(200m);
        var secure = new List<HttpStatusCode>();
        for (var i = 1; i <= 6; i++)
        {
            secure.Add((await alice.BidAsync(secureAuction.Id, 200m + i)).StatusCode);
        }

        Assert.All(secure.Take(3), s => Assert.Equal(HttpStatusCode.Created, s));
        Assert.All(secure.Skip(3), s => Assert.Equal(HttpStatusCode.TooManyRequests, s));

        var labAuction = await seller.CreateAuctionAsync(200m);
        for (var i = 1; i <= 6; i++)
        {
            var response = await bob.Client.PostAsJsonAsync($"/api/vulnerable/auctions/{labAuction.Id}/bids", new { amount = 200m + i });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);   // no limit at all (BUG)
        }
    }
}
