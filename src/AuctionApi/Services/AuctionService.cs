using AuctionApi.Data;
using AuctionApi.Domain;
using AuctionApi.Dtos;
using AuctionApi.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AuctionApi.Services;

public sealed class AuctionService(AuctionDbContext db, IConfiguration cfg, ILogger<AuctionService> log)
{
    public async Task<IReadOnlyList<AuctionDto>> ListAsync(string? search, string? status, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        IQueryable<Auction> query = db.Auctions.AsNoTracking().Include(a => a.Seller).Include(a => a.Winner);

        query = status?.ToLowerInvariant() switch
        {
            "closed" => query.Where(a => a.Status == AuctionStatus.Closed),
            "all" => query,
            _ => query.Where(a => a.Status == AuctionStatus.Open)
        };

        if (!string.IsNullOrWhiteSpace(search))
        {
            // Parameterized LIKE; user supplied wildcard characters are escaped.
            var pattern = "%" + EscapeLike(search.Trim()) + "%";
            query = query.Where(a => EF.Functions.Like(a.Title, pattern, "\\"));
        }

        var items = await query
            .OrderBy(a => a.EndsAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return items.Select(a => a.ToDto()).ToList();
    }

    public async Task<AuctionDto?> GetAsync(Guid id, CancellationToken ct)
    {
        var auction = await db.Auctions.AsNoTracking()
            .Include(a => a.Seller)
            .Include(a => a.Winner)
            .FirstOrDefaultAsync(a => a.Id == id, ct);
        return auction?.ToDto();
    }

    public async Task<(AuctionDto? Auction, string? Error)> CreateAsync(Guid sellerId, CreateAuctionDto dto, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var raw = dto.EndsAt!.Value;
        var endsAt = raw.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(raw, DateTimeKind.Utc)
            : raw.ToUniversalTime();

        var minSeconds = cfg.GetValue("Auction:MinDurationSeconds", 60);
        var maxDays = cfg.GetValue("Auction:MaxDurationDays", 30);

        if (endsAt < now.AddSeconds(minSeconds))
        {
            return (null, $"The auction must last at least {minSeconds} seconds.");
        }

        if (endsAt > now.AddDays(maxDays))
        {
            return (null, $"The auction can last at most {maxDays} days.");
        }

        var startQepik = Money.ToQepik(dto.StartingPrice);
        var auction = new Auction
        {
            Title = dto.Title.Trim(),
            Description = (dto.Description ?? string.Empty).Trim(),
            SellerId = sellerId,
            StartingPriceQepik = startQepik,
            CurrentPriceQepik = startQepik,
            CreatedAt = now,
            EndsAt = endsAt
        };

        db.Auctions.Add(auction);
        await db.SaveChangesAsync(ct);

        log.LogInformation("Auction created: {AuctionId} by {SellerId}", auction.Id, sellerId);
        return (await GetAsync(auction.Id, ct), null);
    }

    /// <summary>Closes one open auction immediately and fixes the winner. Returns false if it was not open.</summary>
    public async Task<bool> CloseNowAsync(Guid id, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var changed = await db.Auctions
            .Where(a => a.Id == id && a.Status == AuctionStatus.Open)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, AuctionStatus.Closed)
                .SetProperty(a => a.ClosedAt, (DateTime?)now)
                .SetProperty(a => a.WinnerId, a => a.CurrentBidderId)
                .SetProperty(a => a.WinningPriceQepik, a => (long?)a.CurrentPriceQepik), ct);

        if (changed > 0)
        {
            log.LogInformation("Auction closed manually: {AuctionId}", id);
        }

        return changed > 0;
    }

    /// <summary>Closes every auction whose deadline has passed and determines the winners.</summary>
    public async Task<int> CloseExpiredAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return await db.Auctions
            .Where(a => a.Status == AuctionStatus.Open && a.EndsAt <= now)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, AuctionStatus.Closed)
                .SetProperty(a => a.ClosedAt, (DateTime?)now)
                .SetProperty(a => a.WinnerId, a => a.CurrentBidderId)
                .SetProperty(a => a.WinningPriceQepik, a => (long?)a.CurrentPriceQepik), ct);
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}

/// <summary>Background worker: determines winners when the auction time is over.</summary>
public sealed class AuctionClosingService(IServiceScopeFactory scopes, IConfiguration cfg, ILogger<AuctionClosingService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, cfg.GetValue("Auction:ClosingIntervalSeconds", 5)));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<AuctionService>();
                var closed = await service.CloseExpiredAsync(stoppingToken);
                if (closed > 0)
                {
                    log.LogInformation("{Count} auction(s) finished and winners determined.", closed);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Auction closing job failed.");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
