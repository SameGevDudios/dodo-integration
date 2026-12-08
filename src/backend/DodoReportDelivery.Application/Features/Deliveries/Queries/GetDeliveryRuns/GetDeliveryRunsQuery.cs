using DodoReportDelivery.Application.Common.Models;
using DodoReportDelivery.Application.DTOs;
using DodoReportDelivery.Domain.Enums;
using DodoReportDelivery.Domain.Repositories;
using FluentValidation;
using MediatR;

namespace DodoReportDelivery.Application.Features.Deliveries.Queries.GetDeliveryRuns;

public sealed record GetDeliveryRunsQuery(
    string? ReportName,
    DeliveryRunStatus? Status,
    int Offset = 0,
    int Limit = 20) : IRequest<Result<PagedDeliveryRunsDto>>;

public sealed class GetDeliveryRunsQueryValidator : AbstractValidator<GetDeliveryRunsQuery>
{
    public GetDeliveryRunsQueryValidator()
    {
        RuleFor(x => x.Offset).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Limit).InclusiveBetween(1, 100);
    }
}

public sealed class GetDeliveryRunsQueryHandler(IDeliveryRunRepository repository)
    : IRequestHandler<GetDeliveryRunsQuery, Result<PagedDeliveryRunsDto>>
{
    public async Task<Result<PagedDeliveryRunsDto>> Handle(
        GetDeliveryRunsQuery request,
        CancellationToken cancellationToken)
    {
        var (items, total) = await repository.GetPagedAsync(
            request.ReportName,
            request.Status,
            request.Offset,
            request.Limit,
            cancellationToken);

        var dto = new PagedDeliveryRunsDto(
            items.Select(x => x.ToSummaryDto()).ToList(),
            request.Offset,
            request.Limit,
            total);

        return Result<PagedDeliveryRunsDto>.Success(dto);
    }
}
