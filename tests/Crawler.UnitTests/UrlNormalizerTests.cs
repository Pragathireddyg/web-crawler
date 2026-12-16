using Crawler.Domain;

namespace Crawler.UnitTests;

public class UrlNormalizerTests
{
    private static readonly Uri Base = new("https://example.com/docs/guide/index.html");

    [Theory]
    [InlineData("intro.html", "https://example.com/docs/guide/intro.html")]
    [InlineData("./intro.html", "https://example.com/docs/guide/intro.html")]
    [InlineData("../api/", "https://example.com/docs/api/")]
    [InlineData("/about", "https://example.com/about")]
    [InlineData("//cdn.example.com/lib.js", "https://cdn.example.com/lib.js")]
    [InlineData("?page=2", "https://example.com/docs/guide/index.html?page=2")]
    public void Resolves_relative_links_against_the_base_url(string href, string expected) =>
        Assert.Equal(expected, UrlNormalizer.Normalize(href, Base));

    [Theory]
    [InlineData("https://example.com/page#section", "https://example.com/page")]
    [InlineData("/page#a", "https://example.com/page")]
    [InlineData("other.html#top", "https://example.com/docs/guide/other.html")]
    [InlineData("https://example.com/page?q=1#frag", "https://example.com/page?q=1")]
    public void Drops_the_fragment(string href, string expected) =>
        Assert.Equal(expected, UrlNormalizer.Normalize(href, Base));

    [Theory]
    [InlineData("#")]
    [InlineData("#top")]
    public void Ignores_fragment_only_links(string href) =>
        Assert.Null(UrlNormalizer.Normalize(href, Base));

    [Theory]
    [InlineData("mailto:someone@example.com")]
    [InlineData("tel:+123456")]
    [InlineData("javascript:void(0)")]
    [InlineData("ftp://example.com/file")]
    [InlineData("data:text/html,hello")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Rejects_non_http_schemes_and_empty_values(string? href) =>
        Assert.Null(UrlNormalizer.Normalize(href, Base));

    [Theory]
    [InlineData("HTTPS://Example.COM/Path", "https://example.com/Path")]
    [InlineData("https://example.com:443/a", "https://example.com/a")]
    [InlineData("http://example.com:80/a", "http://example.com/a")]
    [InlineData("http://example.com:8080/a", "http://example.com:8080/a")]
    [InlineData("https://example.com", "https://example.com/")]
    public void Canonicalises_scheme_host_port_and_empty_path(string href, string expected) =>
        Assert.Equal(expected, UrlNormalizer.Normalize(href));

    [Fact]
    public void Equivalent_spellings_normalise_to_the_same_url()
    {
        var variants = new[] { "/docs/a.html", "https://EXAMPLE.com/docs/a.html#x", "../a.html", "https://example.com:443/docs/a.html" };
        var normalized = variants.Select(v => UrlNormalizer.Normalize(v, Base)).Distinct().ToList();
        Assert.Single(normalized);
    }

    [Theory]
    [InlineData("https://user:secret@example.com/")]
    [InlineData("https://user@example.com/")]
    public void Rejects_credential_bearing_urls(string href) =>
        Assert.Null(UrlNormalizer.Normalize(href));

    [Theory]
    [InlineData("https://example.com/a/./b/../c", "https://example.com/a/c")]
    [InlineData("https://bücher.example/katalog", "https://xn--bcher-kva.example/katalog")]
    [InlineData("https://example.com/Docs/Page/", "https://example.com/Docs/Page/")]
    [InlineData("https://example.com/?b=2&a=1", "https://example.com/?b=2&a=1")]
    public void Resolves_dot_segments_idn_and_keeps_path_case_and_query_order(string href, string expected) =>
        Assert.Equal(expected, UrlNormalizer.Normalize(href));

    [Fact]
    public void Relative_link_without_base_is_rejected() =>
        Assert.Null(UrlNormalizer.Normalize("/about", null));

    [Fact]
    public void Rejects_urls_longer_than_the_limit() =>
        Assert.Null(UrlNormalizer.Normalize("https://example.com/" + new string('a', UrlNormalizer.MaxUrlLength)));
}
