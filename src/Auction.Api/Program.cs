using System.Text;
using System.Text.Json;
using Auction.Api.Data;
using Auction.Api.Services;
using BidValidator.Grpc;
using Grpc.Net.Client;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using Shared.Events;
using Shared.Models;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<AuctionDbContext>(opt =>
    opt.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

// Đăng ký service tự động đóng phiên hết giờ
builder.Services.AddHostedService<AuctionClosingService>();

// Mở CORS để giao diện web (demo.html) gọi được API
builder.Services.AddCors(opt =>
{
    opt.AddDefaultPolicy(policy =>
        policy.AllowAnyHeader()
              .AllowAnyMethod()
              .AllowAnyOrigin());
});

var app = builder.Build();

app.UseCors();

// Tự động tạo bảng trong PostgreSQL khi khởi chạy
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
    db.Database.EnsureCreated();
}

// 1. Tạo phiên đấu giá mới
app.MapPost("/auctions", async (CreateAuctionRequest req, AuctionDbContext db, ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(req.ProductName) || req.StartingPrice <= 0 || req.DurationMinutes <= 0)
        return Results.BadRequest("Thông tin phiên đấu giá không hợp lệ.");

    var auction = new AuctionItem
    {
        ProductName = req.ProductName,
        Description = req.Description,
        StartingPrice = req.StartingPrice,
        CurrentPrice = req.StartingPrice,
        MinStep = req.MinStep > 0 ? req.MinStep : 10,
        StartTime = DateTime.UtcNow,
        EndTime = DateTime.UtcNow.AddMinutes(req.DurationMinutes),
        Status = AuctionStatus.Open
    };

    db.Auctions.Add(auction);
    await db.SaveChangesAsync();

    logger.LogInformation("Đã tạo phiên đấu giá {AuctionId} - {ProductName}", auction.Id, auction.ProductName);
    return Results.Created($"/auctions/{auction.Id}", auction);
});

// 2. Tra cứu danh sách phiên đấu giá
app.MapGet("/auctions", async (AuctionDbContext db) =>
{
    var list = await db.Auctions.OrderByDescending(a => a.StartTime).ToListAsync();
    return Results.Ok(list);
});

// 3. Tra cứu chi tiết 1 phiên đấu giá
app.MapGet("/auctions/{id:guid}", async (Guid id, AuctionDbContext db) =>
{
    var auction = await db.Auctions.FindAsync(id);
    return auction is not null ? Results.Ok(auction) : Results.NotFound("Không tìm thấy phiên đấu giá.");
});

// 4. Gửi mức giá mới (gọi BidValidator.Grpc kiểm tra -> lưu DB -> phát BidAccepted qua RabbitMQ)
app.MapPost("/auctions/{id:guid}/bids", async (Guid id, PlaceBidRequest req, AuctionDbContext db, ILogger<Program> logger) =>
{
    var auction = await db.Auctions.FindAsync(id);
    if (auction is null)
        return Results.NotFound("Không tìm thấy phiên đấu giá.");

    // Gọi sang BidValidator.Grpc (cổng 5088) để kiểm tra lượt trả giá
    using var grpcChannel = GrpcChannel.ForAddress("http://localhost:5088");
    var grpcClient = new BidValidator.Grpc.BidValidator.BidValidatorClient(grpcChannel);

    var validationReply = await grpcClient.ValidateBidAsync(new ValidateBidRequest
    {
        BidderName = req.BidderName ?? "",
        BidAmount = (double)req.Amount,
        CurrentPrice = (double)auction.CurrentPrice,
        MinStep = (double)auction.MinStep,
        EndTimeUnix = new DateTimeOffset(auction.EndTime).ToUnixTimeSeconds(),
        Status = (int)auction.Status
    });

    if (!validationReply.IsValid)
        return Results.BadRequest(validationReply.Message);

    auction.CurrentPrice = req.Amount;
    auction.HighestBidder = req.BidderName;
    await db.SaveChangesAsync();

    // Phát sự kiện BidAccepted qua RabbitMQ
    var factory = new ConnectionFactory { HostName = "localhost" };
    await using var rmqConnection = await factory.CreateConnectionAsync();
    await using var rmqChannel = await rmqConnection.CreateChannelAsync();

    await rmqChannel.ExchangeDeclareAsync(exchange: "auction.events", type: ExchangeType.Fanout, durable: true);

    var bidEvent = new BidAcceptedEvent
    {
        AuctionId = auction.Id,
        ProductName = auction.ProductName,
        BidderName = req.BidderName!,
        Amount = req.Amount,
        Timestamp = DateTime.UtcNow
    };

    var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(bidEvent));
    await rmqChannel.BasicPublishAsync(exchange: "auction.events", routingKey: string.Empty, body: body);

    logger.LogInformation("{Bidder} đã đặt giá {Amount} cho phiên {AuctionId} và phát sự kiện BidAccepted", req.BidderName, req.Amount, id);
    return Results.Ok(auction);
});

// 5. Tra cứu lịch sử trả giá của 1 phiên đấu giá (từ bảng BidRecords của Audit.Worker)
app.MapGet("/auctions/{id:guid}/bids", async (Guid id, AuctionDbContext db) =>
{
    try
    {
        var bids = await db.Database
            .SqlQueryRaw<BidRecord>(
                """SELECT "Id", "AuctionId", "ProductName", "BidderName", "Amount", "Timestamp" FROM "BidRecords" WHERE "AuctionId" = {0} ORDER BY "Timestamp" DESC""",
                id)
            .ToListAsync();
        return Results.Ok(bids);
    }
    catch
    {
        return Results.Ok(Array.Empty<BidRecord>());
    }
});

// 6. Đóng phiên đấu giá thủ công và chốt người thắng
app.MapPost("/auctions/{id:guid}/close", async (Guid id, AuctionDbContext db, ILogger<Program> logger) =>
{
    var auction = await db.Auctions.FindAsync(id);
    if (auction is null)
        return Results.NotFound("Không tìm thấy phiên đấu giá.");

    if (auction.Status == AuctionStatus.Closed)
        return Results.BadRequest("Phiên đấu giá này đã đóng từ trước.");

    auction.Status = AuctionStatus.Closed;
    await db.SaveChangesAsync();

    logger.LogInformation("Đã đóng thủ công phiên {AuctionId}. Người thắng: {Winner}", id, auction.HighestBidder ?? "Không có");

    return Results.Ok(new
    {
        auction.Id,
        auction.ProductName,
        Status = auction.Status.ToString(),
        Winner = auction.HighestBidder ?? "Không có người đặt giá",
        FinalPrice = auction.CurrentPrice
    });
});

app.Run();