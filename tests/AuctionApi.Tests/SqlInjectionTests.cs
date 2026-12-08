using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace AuctionApi.Tests;

/// <summary>Requirement: SQL injection protection.</summary>
public class SqlInjectionTests(AuctionApiFactory factory) : IClassFixture<AuctionApiFactory>
{
    // Turns: ... AND Title LIKE '%<payload>%'  into a condition that is true for closed auctions as well.
    private const string Payload = "' OR Status = 'Closed' OR 'a'='a";

    [Fact]
    public async Task Vulnerable_search_returns_hidden_closed_auctions_when_the_input_contains_SQL()
    {
        var seller = await factory.RegisterUserAsync("seller");
        var token = Guid.NewGuid().ToString("N");
        await seller.CreateAuctionAsync(100m, title: $"Open {token}");
        var closed = await seller.CreateAuctionAsync(100m, title: $"Closed {token}");
        await seller.Client.PostAsync($"/api/auctions/{closed.Id}/close", null);

        var anonymous = factory.CreateClient();

        // Normal use: only open auctions match.
        var normal = await SearchTitlesAsync(anonymous, $"/api/vulnerable/auctions/search?title={token}");
        Assert.Contains($"Open {token}", normal);
        Assert.DoesNotContain($"Closed {token}", normal);

        // Injection: the WHERE clause is rewritten, the "Open" filter disappears.
        var injected = await SearchTitlesAsync(anonymous, $"/api/vulnerable/auctions/search?title={Uri.EscapeDataString(Payload)}");
        Assert.Contains($"Closed {token}", injected);   // BUG
    }

    [Fact]
    public async Task Secure_search_treats_the_payload_as_plain_text()
    {
        var seller = await factory.RegisterUserAsync("seller");
        await seller.CreateAuctionAsync(100m, title: $"Normal {Guid.NewGuid():N}");

        var anonymous = factory.CreateClient();
        var response = await anonymous.GetAsync($"/api/auctions?status=all&search={Uri.EscapeDataString(Payload)}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = await response.Content.ReadFromJsonAsync<List<JsonElement>>();
        Assert.Empty(items!);   // nothing has a title containing that literal text
    }

    [Fact]
    public async Task Secure_search_escapes_LIKE_wildcards()
    {
        var seller = await factory.RegisterUserAsync("seller");
        await seller.CreateAuctionAsync(100m, title: $"Plain {Guid.NewGuid():N}");

        var response = await factory.CreateClient().GetAsync("/api/auctions?status=all&search=%25");   // a lone "%"

        var items = await response.Content.ReadFromJsonAsync<List<JsonElement>>();
        Assert.Empty(items!);   // "%" is matched literally, it is not "match everything"
    }

    private static async Task<List<string>> SearchTitlesAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = await response.Content.ReadFromJsonAsync<List<JsonElement>>();
        return items!.Select(i => i.GetProperty("title").GetString()!).ToList();
    }
}
