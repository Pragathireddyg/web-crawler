using Crawler.Domain;
using Crawler.Infrastructure.Fetching;

namespace Crawler.UnitTests;

public class LinkExtractorTests
{
    private readonly AngleSharpLinkExtractor _extractor = new();

    [Fact]
    public void Extracts_anchor_and_area_hrefs_and_title()
    {
        const string html = """
            <html><head><title> Home </title></head>
            <body><a href="/a">A</a><a>no href</a><map><area href="/b"></map><a href="c.html">C</a></body></html>
            """;

        var page = _extractor.Extract(html, new Uri("https://example.com/dir/"));

        Assert.Equal("Home", page.Title);
        Assert.Equal(["/a", "/b", "c.html"], page.Hrefs);
        Assert.Equal(new Uri("https://example.com/dir/"), page.BaseUri);
    }

    [Fact]
    public void Honours_base_href_when_resolving_relative_links()
    {
        const string html = """<html><head><base href="https://example.com/root/"></head><body><a href="x.html">x</a></body></html>""";

        var page = _extractor.Extract(html, new Uri("https://example.com/other/page.html"));
        var analysis = PageLinkAnalysis.Analyze(page.Hrefs, page.BaseUri, "example.com");

        Assert.Equal("https://example.com/root/x.html", Assert.Single(analysis.Links).Url);
    }

    [Fact]
    public void Tolerates_malformed_html()
    {
        var page = _extractor.Extract("<div><a href='/ok'>ok<a href=/also-ok>", new Uri("https://example.com/"));
        Assert.Equal(2, page.Hrefs.Count);
    }
}
