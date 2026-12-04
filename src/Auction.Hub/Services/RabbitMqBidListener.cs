using System.Text;
using System.Text.Json;
using Auction.Hub.Hubs;
using Microsoft.AspNetCore.SignalR;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Shared.Events;

namespace Auction.Hub.Services;

public class RabbitMqBidListener(
    IHubContext<AuctionSignalRHub> hubContext,
    ILogger<RabbitMqBidListener> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory { HostName = "localhost" };
        await using var connection = await factory.CreateConnectionAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

        await channel.ExchangeDeclareAsync(
            exchange: "auction.events",
            type: ExchangeType.Fanout,
            durable: true,
            cancellationToken: stoppingToken);

        var queueName = "auction.hub.queue";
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
                logger.LogInformation(
                    "Auction.Hub nhận BidAccepted: {Bidder} đặt {Amount:N0} cho phiên {AuctionId}",
                    bidEvent.BidderName, bidEvent.Amount, bidEvent.AuctionId);

                // Đẩy real-time tới các client đang xem phiên đó và tất cả client
                await hubContext.Clients.Group(bidEvent.AuctionId.ToString())
                    .SendAsync("BidUpdated", bidEvent, stoppingToken);

                await hubContext.Clients.All
                    .SendAsync("AuctionListUpdated", bidEvent, stoppingToken);
            }
        };

        await channel.BasicConsumeAsync(
            queue: queueName,
            autoAck: true,
            consumer: consumer,
            cancellationToken: stoppingToken);

        logger.LogInformation("Auction.Hub đang lắng nghe sự kiện từ RabbitMQ...");

        // Giữ service chạy cho đến khi tắt app
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }
}