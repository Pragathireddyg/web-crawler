using Crawler.Application.Abstractions;
using Crawler.Application.Jobs;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Crawler.Api.Endpoints;

public sealed record CreateJobRequest(string? Url, int? MaxDepth);

public sealed record CreateJobResponse(Guid JobId);

public static class JobEndpoints
{
    public static IEndpointRouteBuilder MapJobEndpoints(this IEndpointRouteBuilder app)
    {
        var jobs = app.MapGroup("/api/jobs").WithTags("Jobs");

        jobs.MapPost("/", CreateAsync);
        jobs.MapGet("/", ListAsync);
        jobs.MapGet("/{jobId:guid}", GetAsync);
        jobs.MapGet("/{jobId:guid}/tree", GetTreeAsync);
        jobs.MapGet("/{jobId:guid}/pages/{pageId:long}/links", GetLinksAsync);
        jobs.MapPost("/{jobId:guid}/cancel", CancelAsync);

        return app;
    }

    private static async Task<Results<Accepted<CreateJobResponse>, ProblemHttpResult>> CreateAsync(
        CreateJobRequest request, JobService service, HttpContext http, CancellationToken ct)
    {
        var correlationId = CorrelationIdMiddleware.Get(http);
        try
        {
            var jobId = await service.CreateJobAsync(request.Url, request.MaxDepth, correlationId, ct);
            return TypedResults.Accepted($"/api/jobs/{jobId}", new CreateJobResponse(jobId));
        }
        catch (JobValidationException ex)
        {
            // Expected client error: answer 400 without going through the (error-logging) exception middleware.
            return TypedResults.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest, title: "Invalid request",
                extensions: new Dictionary<string, object?> { ["correlationId"] = correlationId });
        }
    }

    private static async Task<Ok<PagedResult<JobListItem>>> ListAsync(JobService service, CancellationToken ct, int page = 1, int pageSize = 20) =>
        TypedResults.Ok(await service.ListJobsAsync(page, pageSize, ct));

    private static async Task<Results<Ok<JobSummary>, NotFound>> GetAsync(Guid jobId, JobService service, CancellationToken ct) =>
        await service.GetSummaryAsync(jobId, ct) is { } summary ? TypedResults.Ok(summary) : TypedResults.NotFound();

    private static async Task<Results<Ok<PageTreeNode>, NotFound>> GetTreeAsync(Guid jobId, JobService service, CancellationToken ct) =>
        await service.GetTreeAsync(jobId, ct) is { } tree ? TypedResults.Ok(tree) : TypedResults.NotFound();

    private static async Task<Results<Ok<IReadOnlyList<LinkRow>>, NotFound>> GetLinksAsync(Guid jobId, long pageId, JobService service, CancellationToken ct) =>
        await service.GetPageLinksAsync(jobId, pageId, ct) is { } links ? TypedResults.Ok(links) : TypedResults.NotFound();

    private static async Task<Results<NoContent, Conflict<string>, NotFound>> CancelAsync(Guid jobId, JobService service, CancellationToken ct)
    {
        if (await service.GetSummaryAsync(jobId, ct) is null)
        {
            return TypedResults.NotFound();
        }

        return await service.CancelAsync(jobId, ct)
            ? TypedResults.NoContent()
            : TypedResults.Conflict("Job is already finished.");
    }
}
