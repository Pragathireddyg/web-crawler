using System.Net.Http.Headers;
using System.Text;
using Crawler.Application.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Crawler.Infrastructure.Fetching;

/// <summary>
/// Fetches a page through an HttpClient that already has timeouts + retries (Microsoft.Extensions.Http.Resilience).
/// Never throws for HTTP-level problems: they become a failed <see cref="FetchResult"/> so the page is recorded as Failed.
/// </summary>
public sealed class HttpPageFetcher(HttpClient http, IOptions<FetcherOptions> options, ILogger<HttpPageFetcher> logger) : IPageFetcher
{
    private static readonly string[] HtmlMediaTypes = ["text/html", "application/xhtml+xml"];

    static HttpPageFetcher()
    {
        // Enables legacy charsets such as windows-1252 that some sites still declare.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public async Task<FetchResult> FetchAsync(Uri url, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.1");

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)response.StatusCode;
            var finalUri = response.RequestMessage?.RequestUri ?? url;
            var mediaType = response.Content.Headers.ContentType?.MediaType;

            if (!response.IsSuccessStatusCode)
            {
                return FetchResult.Failure($"HTTP {status} {response.ReasonPhrase}", status);
            }

            if (mediaType is not null && !HtmlMediaTypes.Contains(mediaType, StringComparer.OrdinalIgnoreCase))
            {
                return FetchResult.Skipped("Not an HTML page", status, finalUri, mediaType);
            }

            var limit = options.Value.MaxResponseBytes;
            if (response.Content.Headers.ContentLength > limit)
            {
                return FetchResult.Skipped($"Page is larger than {limit / 1024 / 1024} MB", status, finalUri, mediaType);
            }

            var html = await ReadBodyAsync(response.Content, limit, ct);
            if (html is null)
            {
                // Rejected rather than truncated: a partial page would report a misleading ratio.
                return FetchResult.Skipped($"Page is larger than {limit / 1024 / 1024} MB", status, finalUri, mediaType);
            }

            return new FetchResult(true, true, status, finalUri, mediaType ?? "text/html", html, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException or TaskCanceledException or BrokenCircuitException)
        {
            logger.LogInformation("Fetching {Url} failed after retries: {Error}", url, ex.Message);
            var message = ex is TimeoutRejectedException or TaskCanceledException ? "Request timed out" : ex.Message;
            return FetchResult.Failure(message);
        }
    }

    /// <summary>Reads the (decompressed) body, or returns null as soon as it exceeds <paramref name="limit"/> bytes.</summary>
    private static async Task<string?> ReadBodyAsync(HttpContent content, int limit, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return GetEncoding(content.Headers.ContentType).GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static Encoding GetEncoding(MediaTypeHeaderValue? contentType)
    {
        try
        {
            return contentType?.CharSet is { Length: > 0 } charset ? Encoding.GetEncoding(charset.Trim('"')) : Encoding.UTF8;
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }
}
