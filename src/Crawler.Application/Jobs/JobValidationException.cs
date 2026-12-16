namespace Crawler.Application.Jobs;

public sealed class JobValidationException(string message) : Exception(message);
