namespace Crawler.Infrastructure.Fetching;

public sealed class FetcherOptions
{
    public const string SectionName = "Fetcher";

    public int AttemptTimeoutSeconds { get; set; } = 10;
    public int TotalTimeoutSeconds { get; set; } = 30;
    /// <summary>Retries on top of the first attempt for transient HTTP failures (5xx, 408, 429, network errors, timeouts).</summary>
    public int MaxRetries { get; set; } = 2;
    public int MaxRedirects { get; set; } = 5;
    public int MaxResponseBytes { get; set; } = 2 * 1024 * 1024;
    public string UserAgent { get; set; } = "WebCrawlerAssessmentBot/1.0";
    /// <summary>
    /// SSRF guard: when false (default) only public IP addresses on ports 80/443 can be fetched.
    /// Set to true only for local experiments against private hosts.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }
}
