using DodoReportDelivery.Application.Common.Interfaces;
using DodoReportDelivery.Application.Common.Models;
using DodoReportDelivery.Domain.Enums;
using Microsoft.Extensions.Options;

namespace DodoReportDelivery.Infrastructure.Routing;

public sealed class ConfigReportRoutingProvider(IOptionsMonitor<ReportRoutingOptions> options) : IReportRoutingProvider
{
    public IReadOnlyList<ResolvedDeliveryTarget>? GetTargets(string reportName)
    {
        if (string.IsNullOrWhiteSpace(reportName))
            return null;

        if (!options.CurrentValue.Reports.TryGetValue(reportName, out var rules))
            return null;

        var targets = new List<ResolvedDeliveryTarget>();
        foreach (var rule in rules)
        {
            foreach (var channel in rule.Channels.Distinct())
            {
                var destination = channel switch
                {
                    DeliveryChannel.Email => rule.Email,
                    DeliveryChannel.Bitrix24 => rule.BitrixDialogId,
                    _ => null
                };

                if (!string.IsNullOrWhiteSpace(destination))
                {
                    targets.Add(new ResolvedDeliveryTarget(rule.RecipientId, rule.Role, channel, destination));
                }
            }
        }

        return targets;
    }
}
