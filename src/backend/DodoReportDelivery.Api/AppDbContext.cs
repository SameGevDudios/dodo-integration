using Microsoft.EntityFrameworkCore;

namespace DodoReportDelivery.Api;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<DeliveryRun> DeliveryRuns => Set<DeliveryRun>();
    public DbSet<DeliveryAttempt> DeliveryAttempts => Set<DeliveryAttempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DeliveryRun>(b =>
        {
            b.ToTable("delivery_runs").HasKey(x => x.Id);
            b.Property(x => x.Status).HasConversion<string>();
            b.HasIndex(x => x.PayloadHash);
            b.HasIndex(x => x.ReportName);
            b.HasMany(x => x.Attempts).WithOne(x => x.DeliveryRun).HasForeignKey(x => x.DeliveryRunId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeliveryAttempt>(b =>
        {
            b.ToTable("delivery_attempts").HasKey(x => x.Id);
            b.Property(x => x.Channel).HasConversion<string>();
            b.Property(x => x.Status).HasConversion<string>();
            b.HasIndex(x => new { x.DeliveryRunId, x.RecipientId, x.Channel });
        });
    }
}

public interface IDeliveryRunRepository
{
    Task<DeliveryRun?> GetByIdWithAttemptsAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlySet<(string RecipientId, DeliveryChannel Channel)>> GetAcceptedKeysByPayloadHashAsync(string payloadHash, CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<DeliveryRun> Items, int Total)> GetPagedAsync(string? reportName, DeliveryRunStatus? status, int offset, int limit, CancellationToken cancellationToken = default);
    Task AddAsync(DeliveryRun run, CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public sealed class DeliveryRunRepository(AppDbContext db) : IDeliveryRunRepository
{
    public Task<DeliveryRun?> GetByIdWithAttemptsAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.DeliveryRuns.AsNoTracking().Include(x => x.Attempts.OrderBy(a => a.AttemptedAtUtc)).FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public async Task<IReadOnlySet<(string RecipientId, DeliveryChannel Channel)>> GetAcceptedKeysByPayloadHashAsync(string payloadHash, CancellationToken cancellationToken = default)
    {
        var keys = await db.DeliveryAttempts.AsNoTracking()
            .Where(a => a.DeliveryRun != null && a.DeliveryRun.PayloadHash == payloadHash && a.Status == DeliveryAttemptStatus.Accepted)
            .Select(a => new { a.RecipientId, a.Channel }).Distinct().ToListAsync(cancellationToken);
        return keys.Select(k => (k.RecipientId, k.Channel)).ToHashSet();
    }

    public async Task<(IReadOnlyList<DeliveryRun> Items, int Total)> GetPagedAsync(string? reportName, DeliveryRunStatus? status, int offset, int limit, CancellationToken cancellationToken = default)
    {
        var query = db.DeliveryRuns.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(reportName)) query = query.Where(x => x.ReportName == reportName);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        return (await query.OrderByDescending(x => x.CreatedAtUtc).Skip(offset).Take(limit).ToListAsync(cancellationToken), await query.CountAsync(cancellationToken));
    }

    public Task AddAsync(DeliveryRun run, CancellationToken cancellationToken = default) => db.DeliveryRuns.AddAsync(run, cancellationToken).AsTask();
    public Task SaveChangesAsync(CancellationToken cancellationToken = default) => db.SaveChangesAsync(cancellationToken);
}
