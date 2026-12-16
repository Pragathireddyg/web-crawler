using System.Reflection;
using Crawler.Application.Abstractions;

namespace Crawler.Infrastructure.Fetching;

/// <summary>
/// Serves a small bundled website for the reserved host <see cref="Host"/> (".test" is reserved by RFC 2606, so it can
/// never collide with a real site). Only the fetch step is replaced: sample jobs still go through the API, RabbitMQ,
/// the worker, the parser and PostgreSQL. Every other URL is delegated to the real HTTP fetcher.
/// </summary>
public sealed class SampleSiteFetcher(HttpPageFetcher inner) : IPageFetcher
{
    public const string Host = "sample.crawler.test";
    public const string StartUrl = "https://" + Host + "/";

    private static readonly Dictionary<string, (byte[] Body, string ContentType)> Files = LoadFiles();

    public Task<FetchResult> FetchAsync(Uri url, CancellationToken ct)
    {
        if (!string.Equals(url.Host, Host, StringComparison.OrdinalIgnoreCase))
        {
            return inner.FetchAsync(url, ct);
        }

        var path = url.AbsolutePath.TrimStart('/');
        if (path.Length == 0 || path.EndsWith('/'))
        {
            path += "index.html";
        }

        if (!Files.TryGetValue(path, out var file))
        {
            return Task.FromResult(FetchResult.Failure("HTTP 404 Not Found", 404));
        }

        var isHtml = file.ContentType == "text/html";
        return Task.FromResult(new FetchResult(true, isHtml, 200, url, file.ContentType,
            isHtml ? System.Text.Encoding.UTF8.GetString(file.Body) : null, null,
            isHtml ? null : "Not an HTML page"));
    }

    private static Dictionary<string, (byte[], string)> LoadFiles()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var files = new Dictionary<string, (byte[], string)>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("sample/", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var path = name["sample/".Length..].Replace('\\', '/');
            var contentType = path.EndsWith(".html", StringComparison.Ordinal) ? "text/html" : "image/png";
            files[path] = (buffer.ToArray(), contentType);
        }

        return files;
    }
}
