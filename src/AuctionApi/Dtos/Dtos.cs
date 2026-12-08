using System.ComponentModel.DataAnnotations;

namespace AuctionApi.Dtos;

// ---------- Request DTOs (input validation happens here) ----------

public class RegisterDto
{
    [Required, StringLength(30, MinimumLength = 3)]
    [RegularExpression(@"^[A-Za-z0-9_]+$", ErrorMessage = "Username may contain only letters, digits and underscore.")]
    public string Username { get; set; } = string.Empty;

    [Required, EmailAddress, StringLength(254)]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(64, MinimumLength = 8)]
    [RegularExpression(@"^(?=.*[A-Za-z])(?=.*\d).+$", ErrorMessage = "Password must contain at least one letter and one digit.")]
    public string Password { get; set; } = string.Empty;
}

public class LoginDto
{
    [Required, StringLength(30)]
    public string Username { get; set; } = string.Empty;

    [Required, StringLength(64)]
    public string Password { get; set; } = string.Empty;
}

public class CreateAuctionDto
{
    [Required, StringLength(100, MinimumLength = 3)]
    [RegularExpression(@"^[^<>]*$", ErrorMessage = "Characters '<' and '>' are not allowed.")]
    public string Title { get; set; } = string.Empty;

    [StringLength(1000)]
    [RegularExpression(@"^[^<>]*$", ErrorMessage = "Characters '<' and '>' are not allowed.")]
    public string? Description { get; set; }

    [Range(typeof(decimal), "0.01", "1000000")]
    [TwoDecimals]
    public decimal StartingPrice { get; set; }

    /// <summary>Auction deadline in UTC (ISO 8601).</summary>
    [Required]
    public DateTime? EndsAt { get; set; }
}

public class PlaceBidDto
{
    [Range(typeof(decimal), "0.01", "1000000")]
    [TwoDecimals]
    public decimal Amount { get; set; }
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class TwoDecimalsAttribute : ValidationAttribute
{
    public TwoDecimalsAttribute() : base("Amount can have at most two decimal places.") { }

    public override bool IsValid(object? value) =>
        value is not decimal d || decimal.Round(d, 2) == d;
}

// ---------- Response DTOs (entities are never returned directly) ----------

public record UserDto(Guid Id, string Username, string Email, string Role);

public record TokenDto(string AccessToken, DateTime ExpiresAt, string Username, string Role);

public record AuctionDto(
    Guid Id,
    string Title,
    string Description,
    Guid SellerId,
    string SellerName,
    decimal StartingPrice,
    decimal CurrentPrice,
    int BidCount,
    DateTime EndsAt,
    string Status,
    string? WinnerName,
    decimal? WinningPrice);

public record BidDto(Guid Id, int Sequence, string BidderName, decimal Amount, DateTime PlacedAt, string Hash);

public record IntegrityReportDto(bool Valid, int CheckedBids, int? FirstInvalidSequence, string Message);
