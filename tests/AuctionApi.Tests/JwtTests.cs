using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AuctionApi.Tests;

/// <summary>Requirement: JWT authentication (signature, issuer, audience, lifetime, algorithm).</summary>
public class JwtTests(AuctionApiFactory factory) : IClassFixture<AuctionApiFactory>
{
    private static readonly string[] AdminOnlyPath = { "/api/admin/users" };

    [Fact]
    public async Task Requests_without_a_token_or_with_garbage_are_rejected()
    {
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(AdminOnlyPath[0])).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, "not.a.jwt")).StatusCode);
    }

    [Fact]
    public async Task Control_test_a_correctly_signed_token_is_accepted()
    {
        // Proves that the forging helper is correct, so the rejections below are caused by the tampering itself.
        var token = Forge(AuctionApiFactory.JwtKey, AuctionApiFactory.Issuer, AuctionApiFactory.Audience, DateTimeOffset.UtcNow.AddHours(1));
        Assert.Equal(HttpStatusCode.OK, (await Send(factory.CreateClient(), token)).StatusCode);
    }

    [Fact]
    public async Task Token_signed_with_a_different_key_is_rejected()
    {
        var token = Forge("another-secret-key-0123456789-abcdefghijk", AuctionApiFactory.Issuer, AuctionApiFactory.Audience, DateTimeOffset.UtcNow.AddHours(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(factory.CreateClient(), token)).StatusCode);
    }

    [Fact]
    public async Task Token_with_algorithm_none_is_rejected()
    {
        var token = Forge(AuctionApiFactory.JwtKey, AuctionApiFactory.Issuer, AuctionApiFactory.Audience, DateTimeOffset.UtcNow.AddHours(1), algorithm: "none");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(factory.CreateClient(), token)).StatusCode);
    }

    [Fact]
    public async Task Token_with_wrong_issuer_or_audience_is_rejected()
    {
        var client = factory.CreateClient();
        var wrongIssuer = Forge(AuctionApiFactory.JwtKey, "evil-issuer", AuctionApiFactory.Audience, DateTimeOffset.UtcNow.AddHours(1));
        var wrongAudience = Forge(AuctionApiFactory.JwtKey, AuctionApiFactory.Issuer, "evil-audience", DateTimeOffset.UtcNow.AddHours(1));

        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, wrongIssuer)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, wrongAudience)).StatusCode);
    }

    [Fact]
    public async Task Expired_token_is_rejected()
    {
        var token = Forge(AuctionApiFactory.JwtKey, AuctionApiFactory.Issuer, AuctionApiFactory.Audience, DateTimeOffset.UtcNow.AddMinutes(-10));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(factory.CreateClient(), token)).StatusCode);
    }

    [Fact]
    public async Task Modified_payload_invalidates_the_signature()
    {
        var token = Forge(AuctionApiFactory.JwtKey, AuctionApiFactory.Issuer, AuctionApiFactory.Audience, DateTimeOffset.UtcNow.AddHours(1), role: "User");
        var parts = token.Split('.');
        var tamperedPayload = Base64Url(Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(Convert.FromBase64String(Pad(parts[1]))).Replace("\"User\"", "\"Admin\"")));
        var tampered = $"{parts[0]}.{tamperedPayload}.{parts[2]}";

        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(factory.CreateClient(), tampered)).StatusCode);
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, AdminOnlyPath[0]);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    private static string Forge(string key, string issuer, string audience, DateTimeOffset expires, string role = "Admin", string algorithm = "HS256")
    {
        var header = Base64Url(Encoding.UTF8.GetBytes($"{{\"alg\":\"{algorithm}\",\"typ\":\"JWT\"}}"));
        var payload = Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["sub"] = Guid.NewGuid().ToString(),
            ["name"] = "forged",
            ["role"] = role,
            ["iss"] = issuer,
            ["aud"] = audience,
            ["nbf"] = expires.AddHours(-2).ToUnixTimeSeconds(),
            ["exp"] = expires.ToUnixTimeSeconds()
        })));
        var signingInput = $"{header}.{payload}";
        var signature = algorithm == "none"
            ? string.Empty
            : Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(signingInput)));
        return $"{signingInput}.{signature}";
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Pad(string base64Url)
    {
        var s = base64Url.Replace('-', '+').Replace('_', '/');
        return s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
    }
}
