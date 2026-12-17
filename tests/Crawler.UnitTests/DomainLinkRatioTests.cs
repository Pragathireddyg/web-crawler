using Crawler.Domain;

namespace Crawler.UnitTests;

public class DomainLinkRatioTests
{
    [Theory]
    [InlineData(0, 0, 0d)]
    [InlineData(0, 4, 0d)]
    [InlineData(4, 4, 1d)]
    [InlineData(3, 4, 0.75d)]
    [InlineData(1, 3, 0.3333d)]
    public void Calculates_internal_over_total(int internalLinks, int total, double expected) =>
        Assert.Equal(expected, DomainLinkRatioCalculator.Calculate(internalLinks, total));

    [Fact]
    public void Rejects_more_internal_links_than_total() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => DomainLinkRatioCalculator.Calculate(5, 4));

    [Fact]
    public void Analysis_counts_unique_http_links_and_ignores_other_schemes()
    {
        var hrefs = new[]
        {
            "/a", "/a#again", "b.html", "https://other.org/", "mailto:x@example.com", "tel:1", "javascript:void(0)", "#top"
        };

        var analysis = PageLinkAnalysis.Analyze(hrefs, new Uri("https://example.com/"), "example.com");

        Assert.Equal(3, analysis.Links.Count);
        Assert.Equal(2, analysis.InternalCount);
        Assert.Equal(0.6667d, analysis.DomainLinkRatio);
    }

    [Fact]
    public void Page_without_links_has_ratio_zero()
    {
        var analysis = PageLinkAnalysis.Analyze(["mailto:a@b.c", "#x"], new Uri("https://example.com/"), "example.com");
        Assert.Empty(analysis.Links);
        Assert.Equal(0d, analysis.DomainLinkRatio);
    }

    [Theory]
    [InlineData("https://example.com/x", "example.com", true)]
    [InlineData("https://www.example.com/x", "example.com", false)]
    [InlineData("https://example.com/x", "www.example.com", false)]
    [InlineData("https://www.example.com/x", "WWW.example.com", true)]
    [InlineData("https://bücher.example/", "xn--bcher-kva.example", true)]
    [InlineData("http://EXAMPLE.com/x", "example.com", true)]
    [InlineData("https://blog.example.com/x", "example.com", false)]
    [InlineData("https://example.org/x", "example.com", false)]
    [InlineData("https://notexample.com/x", "example.com", false)]
    public void Starting_domain_matching(string url, string startingHost, bool expected) =>
        Assert.Equal(expected, DomainMatcher.IsSameDomain(new Uri(url), startingHost));
}
