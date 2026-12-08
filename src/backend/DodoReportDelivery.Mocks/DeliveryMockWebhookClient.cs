using System.Net.Http.Json;

namespace DodoReportDelivery.Mocks;

/// <summary>
/// Convenience HTTP webhook client backed by <see cref="DeliveryMockHttpMessageHandler"/>.
/// </summary>
public sealed class DeliveryMockWebhookClient : IDisposable
{
    private readonly HttpClient _httpClient = new(new DeliveryMockHttpMessageHandler(), disposeHandler: true);

    public Task<HttpResponseMessage> PostAsync(
        string requestUri,
        HttpContent? content,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestUri);
        return _httpClient.PostAsync(requestUri, content, cancellationToken);
    }

    public Task<HttpResponseMessage> PostAsJsonAsync<TValue>(
        string requestUri,
        TValue value,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestUri);
        return _httpClient.PostAsJsonAsync(requestUri, value, cancellationToken);
    }

    public void Dispose() => _httpClient.Dispose();
}
