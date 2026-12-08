using DodoReportDelivery.Domain.Entities;
using DodoReportDelivery.Domain.Enums;

namespace DodoReportDelivery.Domain.Repositories;

public interface IDeliveryRunRepository
{
    Task<DeliveryRun?> GetByIdWithAttemptsAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlySet<(string RecipientId, DeliveryChannel Channel)>> GetAcceptedKeysByPayloadHashAsync(
        string payloadHash,
        CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<DeliveryRun> Items, int Total)> GetPagedAsync(
        string? reportName,
        DeliveryRunStatus? status,
        int offset,
        int limit,
        CancellationToken cancellationToken = default);

    Task AddAsync(DeliveryRun run, CancellationToken cancellationToken = default);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
