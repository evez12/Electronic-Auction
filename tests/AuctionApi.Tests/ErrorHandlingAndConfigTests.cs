using System.Net;
using System.Net.Http.Json;

namespace AuctionApi.Tests;

public sealed class LabDisabledFactory : AuctionApiFactory
{
    protected override Dictionary<string, string?> Overrides => new() { ["Lab:EnableVulnerableEndpoints"] = "false" };
}

public sealed class MissingJwtKeyFactory : AuctionApiFactory
{
    protected override Dictionary<string, string?> Overrides => new() { ["Jwt:Key"] = "" };
}

/// <summary>Requirement: secure error handling and logging.</summary>
public class ErrorHandlingTests(AuctionApiFactory factory) : IClassFixture<AuctionApiFactory>
{
    [Fact]
    public async Task Vulnerable_error_response_leaks_stack_trace_connection_string_and_secret_key()
    {
        var response = await factory.CreateClient().GetAsync("/api/vulnerable/crash");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("InvalidOperationException", body);
        Assert.Contains("Data Source", body);
        Assert.Contains(AuctionApiFactory.JwtKey, body);   // BUG: the signing key is exposed
    }

    [Fact]
    public async Task Secure_error_response_is_generic_and_contains_only_a_trace_id()
    {
        var response = await factory.CreateClient().GetAsync("/api/diagnostics/fault");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("traceId", body);
        Assert.DoesNotContain("Sensitive internal detail", body);
        Assert.DoesNotContain("InvalidOperationException", body);
        Assert.DoesNotContain("Data Source", body);
        Assert.DoesNotContain("SuperSecretValue", body);
        Assert.DoesNotContain("   at ", body);
    }

    [Fact]
    public async Task Malformed_json_returns_400_without_internal_details()
    {
        var response = await factory.CreateClient().PostAsync("/api/auth/login", TestExtensions.RawJson("{ this is not json"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("   at ", body);
    }

    [Fact]
    public async Task Responses_carry_security_headers_and_hide_the_server_banner()
    {
        var response = await factory.CreateClient().GetAsync("/api/auctions");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.False(response.Headers.Contains("Server"));
        Assert.Contains("default-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
    }
}

/// <summary>Requirement: protection of secret configuration data.</summary>
public class SecretConfigurationTests
{
    [Fact]
    public void Application_refuses_to_start_without_the_jwt_signing_key()
    {
        var factory = new MissingJwtKeyFactory();
        try
        {
            Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        }
        finally
        {
            try { factory.Dispose(); } catch { /* the host never started */ }
        }
    }

    [Fact]
    public async Task Lab_endpoints_do_not_exist_when_they_are_not_enabled()
    {
        using var factory = new LabDisabledFactory();
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/vulnerable/crash")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/vulnerable/auctions/search?title=x")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/diagnostics/fault")).StatusCode);
    }
}
