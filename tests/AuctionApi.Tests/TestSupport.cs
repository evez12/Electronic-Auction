using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AuctionApi.Dtos;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace AuctionApi.Tests;

/// <summary>Starts the real API in memory with a throw-away SQLite file and test secrets.</summary>
public class AuctionApiFactory : WebApplicationFactory<Program>
{
    public const string JwtKey = "test-jwt-signing-key-0123456789-abcdefghij";
    public const string IntegrityKey = "test-integrity-key-0123456789-abcdefghij";
    public const string Issuer = "ElectronicAuction";
    public const string Audience = "ElectronicAuctionClients";
    public const string AdminUsername = "admin";
    public const string AdminPassword = "AdminPass123";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"auction-test-{Guid.NewGuid():N}.db");

    /// <summary>Per-test-class configuration changes (rate limits, missing secrets, ...).</summary>
    protected virtual Dictionary<string, string?> Overrides => new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = $"Data Source={_dbPath}",
                ["Jwt:Key"] = JwtKey,
                ["Integrity:Key"] = IntegrityKey,
                ["Seed:AdminUsername"] = AdminUsername,
                ["Seed:AdminPassword"] = AdminPassword,
                ["Auction:MinDurationSeconds"] = "1",
                ["Auction:ClosingIntervalSeconds"] = "1",
                ["RateLimiting:Auth:PermitLimit"] = "1000",
                ["RateLimiting:Bids:PermitLimit"] = "1000",
                ["Lab:EnableVulnerableEndpoints"] = "true"
            };
            foreach (var item in Overrides) settings[item.Key] = item.Value;
            config.AddInMemoryCollection(settings);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;

        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(_dbPath + suffix); } catch { /* best effort cleanup */ }
        }
    }
}

public sealed class TestUser(HttpClient client, string username)
{
    public HttpClient Client { get; } = client;
    public string Username { get; } = username;
}

public static class TestExtensions
{
    public const string Password = "Passw0rd123";

    public static async Task<TestUser> RegisterUserAsync(this WebApplicationFactory<Program> factory, string prefix = "user")
    {
        var name = prefix[..Math.Min(prefix.Length, 8)] + Guid.NewGuid().ToString("N")[..12];
        var client = factory.CreateClient();

        var register = await client.PostAsJsonAsync("/api/auth/register",
            new { username = name, email = $"{name}@example.com", password = Password });
        register.EnsureSuccessStatusCode();

        return await factory.LoginAsync(name, Password);
    }

    public static async Task<TestUser> LoginAsync(this WebApplicationFactory<Program> factory, string username, string password)
    {
        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { username, password });
        login.EnsureSuccessStatusCode();

        var token = (await login.Content.ReadFromJsonAsync<TokenDto>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return new TestUser(client, username);
    }

    public static async Task<AuctionDto> CreateAuctionAsync(this TestUser seller, decimal startingPrice = 200m, double seconds = 120, string? title = null)
    {
        var response = await seller.Client.PostAsJsonAsync("/api/auctions", new
        {
            title = title ?? $"Lot {Guid.NewGuid():N}",
            description = "integration test lot",
            startingPrice,
            endsAt = DateTime.UtcNow.AddSeconds(seconds)
        });
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuctionDto>())!;
    }

    public static Task<HttpResponseMessage> BidAsync(this TestUser user, Guid auctionId, decimal amount) =>
        user.Client.PostAsJsonAsync($"/api/auctions/{auctionId}/bids", new { amount });

    public static async Task<AuctionDto> GetAuctionAsync(this HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<AuctionDto>($"/api/auctions/{id}"))!;

    public static async Task<List<BidDto>> GetBidsAsync(this HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<List<BidDto>>($"/api/auctions/{id}/bids"))!;

    public static async Task<IntegrityReportDto> VerifyAsync(this HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<IntegrityReportDto>($"/api/auctions/{id}/bids/verify"))!;

    public static StringContent RawJson(string json) => new(json, Encoding.UTF8, "application/json");

    public static async Task<string> TitleOfProblemAsync(this HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("title").GetString() ?? string.Empty;
    }
}
