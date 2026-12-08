using System.Net;
using System.Net.Http.Json;

namespace AuctionApi.Tests;

/// <summary>Requirement: input validation and DTO models (mass assignment / over-posting).</summary>
public class InputValidationTests(AuctionApiFactory factory) : IClassFixture<AuctionApiFactory>
{
    [Fact]
    public async Task Vulnerable_registration_lets_the_client_choose_the_admin_role()
    {
        var client = factory.CreateClient();
        var name = "evil" + Guid.NewGuid().ToString("N")[..10];

        var register = await client.PostAsJsonAsync("/api/vulnerable/register",
            new { username = name, email = $"{name}@example.com", password = TestExtensions.Password, role = "Admin" });
        Assert.Equal(HttpStatusCode.OK, register.StatusCode);

        var attacker = await factory.LoginAsync(name, TestExtensions.Password);
        Assert.Equal(HttpStatusCode.OK, (await attacker.Client.GetAsync("/api/admin/users")).StatusCode);   // BUG: privilege escalation
    }

    [Fact]
    public async Task Secure_registration_ignores_a_role_sent_by_the_client()
    {
        var client = factory.CreateClient();
        var name = "evil" + Guid.NewGuid().ToString("N")[..10];

        var register = await client.PostAsync("/api/auth/register", TestExtensions.RawJson(
            $"{{\"username\":\"{name}\",\"email\":\"{name}@example.com\",\"password\":\"{TestExtensions.Password}\",\"role\":\"Admin\"}}"));
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        Assert.Contains("\"role\":\"User\"", await register.Content.ReadAsStringAsync());

        var user = await factory.LoginAsync(name, TestExtensions.Password);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.Client.GetAsync("/api/admin/users")).StatusCode);
    }

    [Theory]
    [InlineData("ab", "a@example.com", "Passw0rd123")]                    // username too short
    [InlineData("bad name!", "a@example.com", "Passw0rd123")]             // illegal characters
    [InlineData("validname", "not-an-email", "Passw0rd123")]              // invalid email
    [InlineData("validname", "a@example.com", "short1")]                  // password too short
    [InlineData("validname", "a@example.com", "onlyletterspassword")]     // no digit
    [InlineData("x' OR '1'='1", "a@example.com", "Passw0rd123")]          // SQL meta characters
    public async Task Invalid_registrations_are_rejected(string username, string email, string password)
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/register", new { username, email, password });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Invalid_auctions_and_bids_are_rejected()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var bidder = await factory.RegisterUserAsync("bidder");
        var valid = await seller.CreateAuctionAsync(100m);
        var ends = DateTime.UtcNow.AddMinutes(5);

        var bad = new object[]
        {
            new { title = "ok title", description = "d", startingPrice = -5m, endsAt = ends },          // negative price
            new { title = "ok title", description = "d", startingPrice = 1.234m, endsAt = ends },       // three decimals
            new { title = "<script>alert(1)</script>", description = "d", startingPrice = 10m, endsAt = ends }, // markup
            new { title = "ab", description = "d", startingPrice = 10m, endsAt = ends },                // title too short
            new { title = "ok title", description = new string('x', 1001), startingPrice = 10m, endsAt = ends },
            new { title = "ok title", description = "d", startingPrice = 10m, endsAt = DateTime.UtcNow.AddDays(400) }
        };

        foreach (var payload in bad)
        {
            var response = await seller.Client.PostAsJsonAsync("/api/auctions", payload);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await bidder.BidAsync(valid.Id, 0m)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await bidder.BidAsync(valid.Id, -10m)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await bidder.BidAsync(valid.Id, 150.555m)).StatusCode);
    }
}
