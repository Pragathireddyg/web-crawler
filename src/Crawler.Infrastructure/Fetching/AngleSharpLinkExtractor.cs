using AngleSharp.Html.Parser;
using Crawler.Application.Abstractions;

namespace Crawler.Infrastructure.Fetching;

/// <summary>Extracts raw hrefs (a / area) and the effective base URL (respects &lt;base href&gt;).</summary>
public sealed class AngleSharpLinkExtractor : IHtmlLinkExtractor
{
    private readonly HtmlParser _parser = new();

    public ExtractedPage Extract(string html, Uri pageUri)
    {
        using var document = _parser.ParseDocument(html);

        var baseUri = pageUri;
        var baseHref = document.QuerySelector("base[href]")?.GetAttribute("href");
        if (!string.IsNullOrWhiteSpace(baseHref) && Uri.TryCreate(pageUri, baseHref.Trim(), out var resolved)
            && (resolved.Scheme == Uri.UriSchemeHttp || resolved.Scheme == Uri.UriSchemeHttps))
        {
            baseUri = resolved;
        }

        var hrefs = document.QuerySelectorAll("a[href], area[href]")
            .Select(e => e.GetAttribute("href"))
            .OfType<string>()
            .ToList();

        var title = document.Title?.Trim();
        return new ExtractedPage(string.IsNullOrEmpty(title) ? null : title, hrefs, baseUri);
    }
}
