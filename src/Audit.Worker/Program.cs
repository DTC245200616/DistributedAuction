using Audit.Worker;
using Audit.Worker.Data;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);

var connStr = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=auction_db;Username=admin;Password=password123";

builder.Services.AddDbContext<AuditDbContext>(opt => opt.UseNpgsql(connStr));
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();