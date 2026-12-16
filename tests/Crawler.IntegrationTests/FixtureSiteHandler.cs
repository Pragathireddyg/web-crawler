using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;

namespace Crawler.IntegrationTests;

/// <summary>Serves files from Fixtures/site for any host, like a tiny static web server, and counts requests per path.</summary>
public sealed class FixtureSiteHandler : HttpMessageHandler
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "site");

    public ConcurrentDictionary<string, int> Requests { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        Requests.AddOrUpdate(path, 1, (_, n) => n + 1);

        var relative = path.EndsWith('/') ? path + "index.html" : path;
        var file = Path.GetFullPath(Path.Combine(_root, relative.TrimStart('/')));
        if (!file.StartsWith(_root, StringComparison.Ordinal) || !File.Exists(file))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request, Content = new StringContent("not found") };
        }

        var content = new ByteArrayContent(await File.ReadAllBytesAsync(file, ct));
        content.Headers.ContentType = new MediaTypeHeaderValue(Path.GetExtension(file) == ".png" ? "image/png" : "text/html") { CharSet = Path.GetExtension(file) == ".png" ? null : "utf-8" };
        return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = content };
    }
}
