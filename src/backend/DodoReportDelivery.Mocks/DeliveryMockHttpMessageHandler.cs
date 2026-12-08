using System.Net;
using System.Text;

namespace DodoReportDelivery.Mocks;

/// <summary>
/// <see cref="HttpMessageHandler"/> that intercepts outbound webhook requests without network I/O,
/// logs attempts to the JSONL journal, and returns Bitrix24-compatible 200 or 503 JSON responses.
/// </summary>
public sealed class DeliveryMockHttpMessageHandler : HttpMessageHandler
{
    public const string ChannelName = "webhook";
    public const string SuccessResponseJson = """{"result":{"file":{"id":501},"messageId":701}}""";
    public const string FailureResponseJson = """{"error":"MOCK_UNAVAILABLE","error_description":"Simulated webhook failure"}""";

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var failed = DeliveryMockJournal.Attempt(ChannelName);
        return CreateResponse(request, failed);
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var failed = await DeliveryMockJournal.AttemptAsync(ChannelName, cancellationToken).ConfigureAwait(false);
        return CreateResponse(request, failed);
    }

    private static HttpResponseMessage CreateResponse(HttpRequestMessage request, bool failed)
    {
        var status = failed ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
        var body = failed ? FailureResponseJson : SuccessResponseJson;

        return new HttpResponseMessage(status)
        {
            RequestMessage = request,
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }
}
