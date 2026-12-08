using DodoReportDelivery.Domain.Entities;
using DodoReportDelivery.Domain.Enums;
using DodoReportDelivery.Domain.Repositories;
using DodoReportDelivery.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DodoReportDelivery.Infrastructure.Repositories;

public sealed class DeliveryRunRepository(AppDbContext dbContext) : IDeliveryRunRepository
{
    public async Task<DeliveryRun?> GetByIdWithAttemptsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await dbContext.DeliveryRuns
            .AsNoTracking()
            .Include(x => x.Attempts.OrderBy(a => a.AttemptedAtUtc))
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    public async Task<IReadOnlySet<(string RecipientId, DeliveryChannel Channel)>> GetAcceptedKeysByPayloadHashAsync(
        string payloadHash,
        CancellationToken cancellationToken = default)
    {
        var keys = await dbContext.DeliveryAttempts
            .AsNoTracking()
            .Where(a => a.DeliveryRun != null
                        && a.DeliveryRun.PayloadHash == payloadHash
                        && a.Status == DeliveryAttemptStatus.Accepted)
            .Select(a => new { a.RecipientId, a.Channel })
            .Distinct()
            .ToListAsync(cancellationToken);

        return keys.Select(k => (k.RecipientId, k.Channel)).ToHashSet();
    }

    public async Task<(IReadOnlyList<DeliveryRun> Items, int Total)> GetPagedAsync(
        string? reportName,
        DeliveryRunStatus? status,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.DeliveryRuns.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(reportName))
            query = query.Where(x => x.ReportName == reportName);

        if (status.HasValue)
            query = query.Where(x => x.Status == status.Value);

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(x => x.CreatedAtUtc)
            .Skip(offset)
            .Take(limit)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    public Task AddAsync(DeliveryRun run, CancellationToken cancellationToken = default) =>
        dbContext.DeliveryRuns.AddAsync(run, cancellationToken).AsTask();

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        dbContext.SaveChangesAsync(cancellationToken);
}
