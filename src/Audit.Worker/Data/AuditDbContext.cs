using Microsoft.EntityFrameworkCore;
using Shared.Models;

namespace Audit.Worker.Data;

public class AuditDbContext(DbContextOptions<AuditDbContext> options) : DbContext(options)
{
    public DbSet<BidRecord> BidRecords => Set<BidRecord>();
}