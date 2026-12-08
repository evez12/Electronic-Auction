using AuctionApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace AuctionApi.Data;

public class AuctionDbContext(DbContextOptions<AuctionDbContext> options) : DbContext(options)
{
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Auction> Auctions => Set<Auction>();
    public DbSet<Bid> Bids => Set<Bid>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<AppUser>(e =>
        {
            e.Property(u => u.Username).HasMaxLength(30).UseCollation("NOCASE");
            e.Property(u => u.Email).HasMaxLength(254).UseCollation("NOCASE");
            e.Property(u => u.PasswordHash).HasMaxLength(512);
            e.Property(u => u.Role).HasMaxLength(16);
            e.HasIndex(u => u.Username).IsUnique();
            e.HasIndex(u => u.Email).IsUnique();
        });

        b.Entity<Auction>(e =>
        {
            e.Property(a => a.Title).HasMaxLength(100);
            e.Property(a => a.Description).HasMaxLength(1000);
            e.Property(a => a.Status).HasConversion<string>().HasMaxLength(16);
            e.HasOne(a => a.Seller).WithMany().HasForeignKey(a => a.SellerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(a => a.Winner).WithMany().HasForeignKey(a => a.WinnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(a => new { a.Status, a.EndsAt });
        });

        b.Entity<Bid>(e =>
        {
            e.Property(x => x.PreviousHash).HasMaxLength(64);
            e.Property(x => x.Hash).HasMaxLength(64);
            e.HasOne(x => x.Auction).WithMany(a => a.Bids).HasForeignKey(x => x.AuctionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Bidder).WithMany().HasForeignKey(x => x.BidderId).OnDelete(DeleteBehavior.Restrict);
            // One bid per sequence number per auction: protects the history order at database level.
            e.HasIndex(x => new { x.AuctionId, x.Sequence }).IsUnique();
        });
    }
}
