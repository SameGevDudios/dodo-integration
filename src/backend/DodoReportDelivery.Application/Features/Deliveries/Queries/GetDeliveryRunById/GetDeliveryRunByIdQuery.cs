using DodoReportDelivery.Application.Common.Models;
using DodoReportDelivery.Application.DTOs;
using DodoReportDelivery.Domain.Repositories;
using MediatR;

namespace DodoReportDelivery.Application.Features.Deliveries.Queries.GetDeliveryRunById;

public sealed record GetDeliveryRunByIdQuery(Guid Id) : IRequest<Result<DeliveryRunDetailDto>>;

public sealed class GetDeliveryRunByIdQueryHandler(IDeliveryRunRepository repository)
    : IRequestHandler<GetDeliveryRunByIdQuery, Result<DeliveryRunDetailDto>>
{
    public async Task<Result<DeliveryRunDetailDto>> Handle(
        GetDeliveryRunByIdQuery request,
        CancellationToken cancellationToken)
    {
        var run = await repository.GetByIdWithAttemptsAsync(request.Id, cancellationToken);
        if (run is null)
        {
            return Result<DeliveryRunDetailDto>.Failure($"Delivery run '{request.Id}' not found.", 404);
        }

        return Result<DeliveryRunDetailDto>.Success(run.ToDetailDto());
    }
}
