using Auction.Api.Data;
using Microsoft.EntityFrameworkCore;
using Shared.Models;

namespace Auction.Api.Services;

public class AuctionClosingService(
    IServiceScopeFactory scopeFactory,
    ILogger<AuctionClosingService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("AuctionClosingService đang chạy (quét phiên hết hạn mỗi 10 giây)...");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();

                var now = DateTime.UtcNow;
                var expiredAuctions = await db.Auctions
                    .Where(a => a.Status == AuctionStatus.Open && a.EndTime <= now)
                    .ToListAsync(stoppingToken);

                if (expiredAuctions.Count > 0)
                {
                    foreach (var auction in expiredAuctions)
                    {
                        auction.Status = AuctionStatus.Closed;
                        logger.LogInformation(
                            "Phiên {AuctionId} ({Product}) đã kết thúc. Người thắng: {Winner} với giá {Price:N0}",
                            auction.Id,
                            auction.ProductName,
                            auction.HighestBidder ?? "Không có người đặt giá",
                            auction.CurrentPrice);
                    }

                    await db.SaveChangesAsync(stoppingToken);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Lỗi khi quét đóng phiên đấu giá.");
            }

            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}