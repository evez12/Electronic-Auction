namespace AuctionApi.Domain;

public static class Roles
{
    public const string User = "User";
    public const string Admin = "Admin";
}

public enum AuctionStatus
{
    Open,
    Closed
}

public class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string Role { get; set; } = Roles.User;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Auction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    public Guid SellerId { get; set; }
    public AppUser? Seller { get; set; }

    // Money is stored as integer qepik (1 AZN = 100 qepik) to avoid floating point errors.
    public long StartingPriceQepik { get; set; }
    public long CurrentPriceQepik { get; set; }
    public Guid? CurrentBidderId { get; set; }
    public int BidCount { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime EndsAt { get; set; }
    public AuctionStatus Status { get; set; } = AuctionStatus.Open;

    public DateTime? ClosedAt { get; set; }
    public Guid? WinnerId { get; set; }
    public AppUser? Winner { get; set; }
    public long? WinningPriceQepik { get; set; }

    public List<Bid> Bids { get; set; } = new();
}

public class Bid
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid AuctionId { get; set; }
    public Auction? Auction { get; set; }

    public Guid BidderId { get; set; }
    public AppUser? Bidder { get; set; }

    /// <summary>1-based position of the bid inside its auction.</summary>
    public int Sequence { get; set; }
    public long AmountQepik { get; set; }
    public DateTime PlacedAt { get; set; }

    /// <summary>Hash of the previous bid (or GENESIS). Forms an HMAC hash chain.</summary>
    public string PreviousHash { get; set; } = string.Empty;
    public string Hash { get; set; } = string.Empty;
}
