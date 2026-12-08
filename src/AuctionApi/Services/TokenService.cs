using System.Security.Claims;
using System.Text;
using AuctionApi.Domain;
using AuctionApi.Infrastructure;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace AuctionApi.Services;

public sealed class TokenService(IConfiguration cfg)
{
    private readonly SigningCredentials _credentials = new(
        new SymmetricSecurityKey(Encoding.UTF8.GetBytes(cfg["Jwt:Key"]!)),
        SecurityAlgorithms.HmacSha256);

    public (string Token, DateTime ExpiresAt) Create(AppUser user)
    {
        var now = DateTime.UtcNow;
        var expires = now.AddMinutes(cfg.GetValue("Jwt:ExpiryMinutes", 30));

        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(new[]
            {
                new Claim("sub", user.Id.ToString()),
                new Claim("name", user.Username),
                new Claim("role", user.Role),
                new Claim("jti", Guid.NewGuid().ToString())
            }),
            Issuer = cfg["Jwt:Issuer"],
            Audience = cfg["Jwt:Audience"],
            NotBefore = now,
            IssuedAt = now,
            Expires = expires,
            SigningCredentials = _credentials
        };

        return (new JsonWebTokenHandler().CreateToken(descriptor), expires);
    }
}
