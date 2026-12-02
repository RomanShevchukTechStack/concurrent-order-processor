using System.Net;
using System.Text.Json;

namespace OrderProcessor.App;

/// <summary>
/// Reads product details from the test API. Every API failure is returned, never thrown. The only
/// exception is a cancellation requested by the caller through the token of <see cref="GetAsync"/>.
/// </summary>
public sealed class ProductApiClient(HttpClient http)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Blocking call, used by the sequential baseline.</summary>
    public ProductLookup Get(string productId)
    {
        try
        {
            using var request = CreateRequest(productId);
            using var response = http.Send(request);

            var byStatus = FromStatus(response);
            if (byStatus is not null)
            {
                return byStatus;
            }

            using var stream = response.Content.ReadAsStream();
            return FromBody(JsonSerializer.Deserialize<ProductDto>(stream, JsonOptions));
        }
        catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException or JsonException)
        {
            return FromException(ex);
        }
    }

    /// <summary>
    /// Non-blocking call. For API results (found, not found, error statuses, timeout, network and body
    /// errors) it returns the same values as <see cref="Get"/>. It differs in one case: when the caller
    /// cancels <paramref name="ct"/>, it throws <see cref="OperationCanceledException"/> instead of
    /// returning a "timeout" error. <see cref="Get"/> has no token, so it always maps a canceled task
    /// to "timeout".
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was canceled by the caller.</exception>
    public async Task<ProductLookup> GetAsync(string productId, CancellationToken ct = default)
    {
        try
        {
            using var request = CreateRequest(productId);
            using var response = await http.SendAsync(request, ct);

            var byStatus = FromStatus(response);
            if (byStatus is not null)
            {
                return byStatus;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return FromBody(await JsonSerializer.DeserializeAsync<ProductDto>(stream, JsonOptions, ct));
        }
        // A cancel requested by the caller is not a timeout: let it propagate.
        catch (Exception ex) when (!ct.IsCancellationRequested
            && ex is TaskCanceledException or HttpRequestException or JsonException)
        {
            return FromException(ex);
        }
    }

    private static HttpRequestMessage CreateRequest(string productId) =>
        new(HttpMethod.Get, $"products/{Uri.EscapeDataString(productId)}");

    /// <summary>Returns a result for 404 and error statuses, or null when the body must be read.</summary>
    private static ProductLookup? FromStatus(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return ProductLookup.NotFound();
        }

        return response.IsSuccessStatusCode
            ? null
            : ProductLookup.Error($"HTTP {(int)response.StatusCode}");
    }

    private static ProductLookup FromBody(ProductDto? product) =>
        product is null
            ? ProductLookup.Error("empty response body")
            : ProductLookup.Found(product.Price);

    private static ProductLookup FromException(Exception ex) => ex switch
    {
        // HttpClient.Timeout surfaces as a canceled task.
        TaskCanceledException => ProductLookup.Error("timeout"),
        HttpRequestException => ProductLookup.Error($"request failed: {ex.Message}"),
        _ => ProductLookup.Error($"bad response body: {ex.Message}"),
    };
}
