using AuctionApi.Data;
using AuctionApi.Domain;
using AuctionApi.Dtos;
using AuctionApi.Infrastructure;
using AuctionApi.Security;
using AuctionApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace AuctionApi.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(
    AuctionDbContext db,
    IPasswordHasher<AppUser> hasher,
    TokenService tokens,
    ILogger<AuthController> log) : ControllerBase
{
    // Used to spend the same CPU time when the username does not exist (no user enumeration by timing).
    private static readonly string DummyHash =
        new PasswordHasher<AppUser>().HashPassword(new AppUser(), "dummy-password-1");

    /// <summary>Creates a normal user account. The role can NOT be chosen by the client.</summary>
    [HttpPost("register")]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<UserDto>> Register(RegisterDto dto, CancellationToken ct)
    {
        var username = dto.Username.Trim();
        var email = dto.Email.Trim();

        if (await db.Users.AnyAsync(u => u.Username == username || u.Email == email, ct))
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Username or email is already registered.");
        }

        var user = new AppUser { Username = username, Email = email, Role = Roles.User };
        user.PasswordHash = hasher.HashPassword(user, dto.Password);

        db.Users.Add(user);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Username or email is already registered.");
        }

        log.LogInformation("User registered: {UserId}", user.Id);
        return StatusCode(StatusCodes.Status201Created, new UserDto(user.Id, user.Username, user.Email, user.Role));
    }

    /// <summary>Returns a short-lived JWT access token.</summary>
    [HttpPost("login")]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<TokenDto>> Login(LoginDto dto, CancellationToken ct)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Username == dto.Username, ct);
        var verification = hasher.VerifyHashedPassword(user ?? new AppUser(), user?.PasswordHash ?? DummyHash, dto.Password);

        if (user is null || verification == PasswordVerificationResult.Failed)
        {
            log.LogWarning("Failed login attempt for username {Username}", LogSanitizer.Clean(dto.Username));
            // Same message for "unknown user" and "wrong password".
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid username or password.");
        }

        var (token, expires) = tokens.Create(user);
        log.LogInformation("User logged in: {UserId}", user.Id);
        return new TokenDto(token, Mapping.Utc(expires), user.Username, user.Role);
    }

    [HttpGet("me")]
    [Authorize]
    public ActionResult<UserDto> Me()
    {
        var id = User.GetUserId();
        return new UserDto(id, User.GetUserName(), string.Empty, User.FindFirst("role")?.Value ?? Roles.User);
    }
}
