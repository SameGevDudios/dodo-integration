using System.Text;
using DodoReportDelivery.Api;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DodoReportDelivery.Tests;

public sealed class ProcessSupersetWebhookTests
{
    private static readonly byte[] SampleCsvBytes =
        Encoding.UTF8.GetBytes("Точка,Выручка,Комментарий\nЮг,9800.00,\n");

    private static IReportRoutingProvider CreateDefaultRoutingProvider()
    {
        var options = new ReportRoutingOptions
        {
            Reports = new Dictionary<string, List<ReportRecipientRule>>(StringComparer.Ordinal)
            {
                ["Отчёт 1"] =
                [
                    new() { RecipientId = "User1", Role = "собственник", Email = "user1@example.test", BitrixDialogId = "101", Channels = [DeliveryChannel.Email, DeliveryChannel.Bitrix24] },
                    new() { RecipientId = "User2", Role = "финансовый директор", Email = "user2@example.test", BitrixDialogId = "102", Channels = [DeliveryChannel.Email, DeliveryChannel.Bitrix24] }
                ],
                ["Отчёт 2"] = Enumerable.Range(10, 11)
                    .Select(i => new ReportRecipientRule
                    {
                        RecipientId = $"User{i}",
                        Role = "управляющий",
                        BitrixDialogId = $"1{i}",
                        Channels = [DeliveryChannel.Bitrix24]
                    })
                    .ToList(),
                ["Отчёт 3"] =
                [
                    new() { RecipientId = "User1", Role = "собственник", Email = "user1@example.test", BitrixDialogId = "101", Channels = [DeliveryChannel.Email, DeliveryChannel.Bitrix24] },
                    new() { RecipientId = "User3", Role = "операционный директор", Email = "user3@example.test", BitrixDialogId = "103", Channels = [DeliveryChannel.Email, DeliveryChannel.Bitrix24] }
                ]
            }
        };

        var monitor = Substitute.For<IOptionsMonitor<ReportRoutingOptions>>();
        monitor.CurrentValue.Returns(options);
        return new ConfigReportRoutingProvider(monitor);
    }

    private static IDeliveryRunRepository CreateEmptyRepository()
    {
        var repo = Substitute.For<IDeliveryRunRepository>();
        repo.GetAcceptedKeysByPayloadHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<(string, DeliveryChannel)>());
        return repo;
    }

    [Fact]
    public async Task Handle_Report1_SendsEmailAndBitrixToUser1AndUser2()
    {
        var email = Substitute.For<IEmailDeliveryService>();
        email.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(ChannelDeliveryResult.Success("smtp-1"));

        var bitrix = Substitute.For<IBitrixDeliveryService>();
        bitrix.SendFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(ChannelDeliveryResult.Success("701"));

        var handler = new ReportDeliveryService(
            CreateDefaultRoutingProvider(),
            new CsvToXlsxConverter(),
            email,
            bitrix,
            CreateEmptyRepository(),
            NullLogger<ReportDeliveryService>.Instance);

        var result = await handler.ProcessAsync("Отчёт 1", SampleCsvBytes, "report.csv", CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal("Succeeded", result.Detail!.Status);
        Assert.Equal(4, result.Detail.SucceededCount);

        await email.Received(1).SendAsync("user1@example.test", Arg.Any<string>(), Arg.Any<string>(), "report.xlsx", Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
        await email.Received(1).SendAsync("user2@example.test", Arg.Any<string>(), Arg.Any<string>(), "report.xlsx", Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
        await bitrix.Received(1).SendFileAsync("101", "Отчёт 1", "report.xlsx", Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
        await bitrix.Received(1).SendFileAsync("102", "Отчёт 1", "report.xlsx", Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_Report2_SendsBitrixOnlyToUser10ThroughUser20()
    {
        var email = Substitute.For<IEmailDeliveryService>();
        var bitrix = Substitute.For<IBitrixDeliveryService>();
        bitrix.SendFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(ChannelDeliveryResult.Success("701"));

        var handler = new ReportDeliveryService(
            CreateDefaultRoutingProvider(),
            new CsvToXlsxConverter(),
            email,
            bitrix,
            CreateEmptyRepository(),
            NullLogger<ReportDeliveryService>.Instance);

        var result = await handler.ProcessAsync("Отчёт 2", SampleCsvBytes, "report.csv", CancellationToken.None);

        Assert.Equal(200, result.StatusCode);
        Assert.Equal(11, result.Detail!.SucceededCount);
        await email.DidNotReceiveWithAnyArgs().SendAsync(default!, default!, default!, default!, default!, default);
        await bitrix.Received(11).SendFileAsync(Arg.Any<string>(), "Отчёт 2", "report.xlsx", Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_UnknownReport_DoesNotDeliverAndReturnsIgnored200()
    {
        var email = Substitute.For<IEmailDeliveryService>();
        var bitrix = Substitute.For<IBitrixDeliveryService>();
        var repo = CreateEmptyRepository();

        var handler = new ReportDeliveryService(
            CreateDefaultRoutingProvider(),
            new CsvToXlsxConverter(),
            email,
            bitrix,
            repo,
            NullLogger<ReportDeliveryService>.Instance);

        var result = await handler.ProcessAsync("Неизвестный отчёт", SampleCsvBytes, "report.csv", CancellationToken.None);

        Assert.Equal(200, result.StatusCode);
        Assert.Equal("Ignored", result.Detail!.Status);
        await email.DidNotReceiveWithAnyArgs().SendAsync(default!, default!, default!, default!, default!, default);
        await bitrix.DidNotReceiveWithAnyArgs().SendFileAsync(default!, default!, default!, default!, default);
        await repo.Received(1).AddAsync(Arg.Is<DeliveryRun>(r => r.Status == DeliveryRunStatus.Ignored), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_PartialFailure_ContinuesBitrixAndReturns207()
    {
        var email = Substitute.For<IEmailDeliveryService>();
        email.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(ChannelDeliveryResult.Failure("451", "Simulated SMTP failure"));

        var bitrix = Substitute.For<IBitrixDeliveryService>();
        bitrix.SendFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(ChannelDeliveryResult.Success("701"));

        var handler = new ReportDeliveryService(
            CreateDefaultRoutingProvider(),
            new CsvToXlsxConverter(),
            email,
            bitrix,
            CreateEmptyRepository(),
            NullLogger<ReportDeliveryService>.Instance);

        var result = await handler.ProcessAsync("Отчёт 3", SampleCsvBytes, "report.csv", CancellationToken.None);

        Assert.Equal(207, result.StatusCode);
        Assert.Equal("PartialFailure", result.Detail!.Status);
        Assert.Equal(2, result.Detail.SucceededCount);
        Assert.Equal(2, result.Detail.FailedCount);
    }

    [Fact]
    public async Task Handle_TotalFailure_Returns502()
    {
        var email = Substitute.For<IEmailDeliveryService>();
        email.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(ChannelDeliveryResult.Failure("451", "SMTP down"));

        var bitrix = Substitute.For<IBitrixDeliveryService>();
        bitrix.SendFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(ChannelDeliveryResult.Failure("503", "Bitrix down"));

        var handler = new ReportDeliveryService(
            CreateDefaultRoutingProvider(),
            new CsvToXlsxConverter(),
            email,
            bitrix,
            CreateEmptyRepository(),
            NullLogger<ReportDeliveryService>.Instance);

        var result = await handler.ProcessAsync("Отчёт 1", SampleCsvBytes, "report.csv", CancellationToken.None);

        Assert.Equal(502, result.StatusCode);
        Assert.Equal("Failed", result.Detail!.Status);
        Assert.Equal(0, result.Detail.SucceededCount);
        Assert.Equal(4, result.Detail.FailedCount);
    }

    [Fact]
    public async Task Handle_RetryAfterPartialFailure_SkipsAlreadyAcceptedAttempts()
    {
        var repo = Substitute.For<IDeliveryRunRepository>();
        repo.GetAcceptedKeysByPayloadHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<(string, DeliveryChannel)>
            {
                ("User1", DeliveryChannel.Bitrix24),
                ("User2", DeliveryChannel.Bitrix24)
            });

        var email = Substitute.For<IEmailDeliveryService>();
        email.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(ChannelDeliveryResult.Success("smtp-retry"));

        var bitrix = Substitute.For<IBitrixDeliveryService>();

        var handler = new ReportDeliveryService(
            CreateDefaultRoutingProvider(),
            new CsvToXlsxConverter(),
            email,
            bitrix,
            repo,
            NullLogger<ReportDeliveryService>.Instance);

        var result = await handler.ProcessAsync("Отчёт 1", SampleCsvBytes, "report.csv", CancellationToken.None);

        Assert.Equal(200, result.StatusCode);
        Assert.Equal("Succeeded", result.Detail!.Status);
        Assert.Equal(2, result.Detail.SucceededCount);
        Assert.Equal(2, result.Detail.SkippedCount);

        await bitrix.DidNotReceiveWithAnyArgs().SendFileAsync(default!, default!, default!, default!, default);
        await email.Received(2).SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
    }
}
