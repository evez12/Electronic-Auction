using System.Net;
using System.Net.Http.Json;

namespace AuctionApi.Tests;

public class AuthenticationTests(AuctionApiFactory factory) : IClassFixture<AuctionApiFactory>
{
    [Fact]
    public async Task Registration_never_returns_the_password_hash_and_rejects_duplicates()
    {
        var client = factory.CreateClient();
        var name = "dup" + Guid.NewGuid().ToString("N")[..10];
        var payload = new { username = name, email = $"{name}@example.com", password = TestExtensions.Password };

        var first = await client.PostAsJsonAsync("/api/auth/register", payload);
        var body = await first.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.DoesNotContain("passwordHash", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TestExtensions.Password, body);

        var second = await client.PostAsJsonAsync("/api/auth/register", payload);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Login_gives_the_same_answer_for_unknown_users_and_wrong_passwords()
    {
        var user = await factory.RegisterUserAsync("known");
        var client = factory.CreateClient();

        var wrongPassword = await client.PostAsJsonAsync("/api/auth/login", new { username = user.Username, password = "WrongPass999" });
        var unknownUser = await client.PostAsJsonAsync("/api/auth/login", new { username = "nobody" + Guid.NewGuid().ToString("N")[..8], password = "WrongPass999" });

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownUser.StatusCode);
        Assert.Equal(await wrongPassword.TitleOfProblemAsync(), await unknownUser.TitleOfProblemAsync());
    }

    [Fact]
    public async Task Valid_login_returns_a_token_that_works()
    {
        var user = await factory.RegisterUserAsync("worker");

        var response = await user.Client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
