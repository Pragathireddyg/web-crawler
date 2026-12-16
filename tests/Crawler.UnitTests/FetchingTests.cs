using System.Net;
using System.Text;
using Crawler.Domain;
using Crawler.Infrastructure.Fetching;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Crawler.UnitTests;

public class NetworkGuardTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.10")]
    [InlineData("169.254.169.254")] // cloud metadata endpoint
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("2001:db8::1")]
    public void Blocks_private_loopback_link_local_and_reserved_addresses(string ip) =>
        Assert.False(NetworkGuard.IsPublic(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("93.184.215.14")]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("2606:4700:4700::1111")]
    public void Allows_public_addresses(string ip) =>
        Assert.True(NetworkGuard.IsPublic(IPAddress.Parse(ip)));

    [Theory]
    [InlineData(80, true)]
    [InlineData(443, true)]
    [InlineData(22, false)]
    [InlineData(5432, false)]
    public void Only_standard_web_ports_are_allowed(int port, bool allowed) =>
        Assert.Equal(allowed, NetworkGuard.IsAllowedPort(port));

    [Fact]
    public async Task Refuses_to_connect_to_localhost()
    {
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            NetworkGuard.ConnectToPublicAddressAsync(new DnsEndPoint("localhost", 80), allowPrivateNetworks: false, default).AsTask());
        Assert.Contains("public IP", ex.Message);
    }
}

public class HttpPageFetcherTests
{
    private static HttpPageFetcher Fetcher(HttpResponseMessage response, int maxBytes = 1024) =>
        new(new HttpClient(new StubHandler(response)), Options.Create(new FetcherOptions { MaxResponseBytes = maxBytes }), NullLogger<HttpPageFetcher>.Instance);

    private static HttpResponseMessage Html(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/html") };

    [Fact]
    public async Task Returns_html()
    {
        var result = await Fetcher(Html("<a href='/x'>x</a>")).FetchAsync(new Uri("https://example.com/"), default);
        Assert.True(result is { Success: true, IsHtml: true });
        Assert.Contains("/x", result.Html);
    }

    [Fact]
    public async Task Rejects_oversized_pages_instead_of_truncating()
    {
        var result = await Fetcher(Html(new string('a', 5000)), maxBytes: 1024).FetchAsync(new Uri("https://example.com/"), default);
        Assert.True(result is { Success: true, IsHtml: false });
        Assert.Contains("larger than", result.SkipReason);
    }

    [Fact]
    public async Task Skips_non_html_content()
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
        response.Content.Headers.ContentType = new("application/pdf");
        var result = await Fetcher(response).FetchAsync(new Uri("https://example.com/file.pdf"), default);
        Assert.Equal("Not an HTML page", result.SkipReason);
    }

    [Fact]
    public async Task Http_errors_become_failed_results()
    {
        var result = await Fetcher(new HttpResponseMessage(HttpStatusCode.NotFound)).FetchAsync(new Uri("https://example.com/x"), default);
        Assert.False(result.Success);
        Assert.Equal(404, result.StatusCode);
    }

    private sealed class StubHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }
}

public class SampleSiteFetcherTests
{
    private readonly SampleSiteFetcher _fetcher = new(null!); // inner fetcher is never used for the sample host

    [Fact]
    public async Task Serves_bundled_pages_for_the_sample_host()
    {
        var root = await _fetcher.FetchAsync(new Uri(SampleSiteFetcher.StartUrl), default);
        var products = await _fetcher.FetchAsync(new Uri(SampleSiteFetcher.StartUrl + "products/"), default);

        Assert.True(root is { Success: true, IsHtml: true });
        Assert.Contains("about.html", root.Html);
        Assert.Contains("item1.html", products.Html);
    }

    [Fact]
    public async Task Unknown_sample_path_is_a_404_and_png_is_skipped()
    {
        Assert.Equal(404, (await _fetcher.FetchAsync(new Uri(SampleSiteFetcher.StartUrl + "missing.html"), default)).StatusCode);
        Assert.False((await _fetcher.FetchAsync(new Uri(SampleSiteFetcher.StartUrl + "logo.png"), default)).IsHtml);
    }

    [Fact]
    public void Link_analysis_caps_links_per_page()
    {
        var hrefs = Enumerable.Range(0, PageLinkAnalysis.MaxLinksPerPage + 100).Select(i => $"/p{i}");
        Assert.Equal(PageLinkAnalysis.MaxLinksPerPage, PageLinkAnalysis.Analyze(hrefs, new Uri("https://e.com/"), "e.com").Links.Count);
    }
}
