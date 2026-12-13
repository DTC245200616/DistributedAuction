using System.Text;
using System.Text.Json;
using Audit.Worker.Data;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Shared.Events;
using Shared.Models;

namespace Audit.Worker;

public class Worker(IServiceScopeFactory scopeFactory, ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Tự động tạo bảng BidRecords trong PostgreSQL nếu chưa có
        using (var scope = scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "BidRecords" (
                    "Id" uuid PRIMARY KEY,
                    "AuctionId" uuid NOT NULL,
                    "ProductName" text NOT NULL,
                    "BidderName" text NOT NULL,
                    "Amount" numeric NOT NULL,
                    "Timestamp" timestamp with time zone NOT NULL
                );
                """, stoppingToken);
        }

        var factory = new ConnectionFactory { HostName = "localhost" };
        await using var connection = await factory.CreateConnectionAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

        await channel.ExchangeDeclareAsync(
            exchange: "auction.events",
            type: ExchangeType.Fanout,
            durable: true,
            cancellationToken: stoppingToken);

        var queueName = "audit.worker.queue";
        await channel.QueueDeclareAsync(
            queue: queueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: stoppingToken);

        await channel.QueueBindAsync(
            queue: queueName,
            exchange: "auction.events",
            routingKey: string.Empty,
            cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, ea) =>
        {
            var json = Encoding.UTF8.GetString(ea.Body.ToArray());
            var bidEvent = JsonSerializer.Deserialize<BidAcceptedEvent>(json);

            if (bidEvent is not null)
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AuditDbContext>();

                db.BidRecords.Add(new BidRecord
                {
                    AuctionId = bidEvent.AuctionId,
                    ProductName = bidEvent.ProductName,
                    BidderName = bidEvent.BidderName,
                    Amount = bidEvent.Amount,
                    Timestamp = bidEvent.Timestamp
                });

                await db.SaveChangesAsync(stoppingToken);

                logger.LogInformation(
                    "Audit.Worker đã lưu lịch sử: {Bidder} đặt {Amount:N0} cho phiên {AuctionId}",
                    bidEvent.BidderName, bidEvent.Amount, bidEvent.AuctionId);
            }
        };

        await channel.BasicConsumeAsync(
            queue: queueName,
            autoAck: true,
            consumer: consumer,
            cancellationToken: stoppingToken);

        logger.LogInformation("Audit.Worker đang lắng nghe sự kiện từ RabbitMQ...");

        await Task.Delay(Timeout.Infinite, stoppingToken);
    }
}