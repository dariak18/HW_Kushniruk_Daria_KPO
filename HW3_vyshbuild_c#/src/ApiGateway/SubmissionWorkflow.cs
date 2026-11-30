using System.Net.Http.Json;
using VyshBuild.Shared;

public sealed class SubmissionWorkflow(JsonRepository<Submission> repository, IHttpClientFactory clients)
{
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public async Task<SubmissionResult> AnalyzeAsync(Submission submission, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/reports")
        {
            Content = JsonContent.Create(new AnalysisRequest(submission.Id, submission.ArtifactId, submission.AssignmentId))
        };
        using var response = await clients.CreateClient("analysis").SendCheckedAsync(request, "Analyze", ct);
        var report = await response.ReadRequiredAsync<BuildReport>("Analyze", ct);
        submission = submission with { Status = "Completed", Error = null };
        await repository.SaveAsync(submission.Id, submission);
        return new(submission, report);
    }

    public async Task<IResult> FailureAsync(Submission submission, DependencyException exception, string status)
    {
        await repository.SaveAsync(submission.Id, submission with { Status = status, Error = exception.Message });
        return Results.Problem(statusCode: exception.Status, title: "Проверка не завершена",
            detail: exception.Message, extensions: new Dictionary<string, object?>
            {
                ["submissionId"] = submission.Id,
                ["artifactId"] = submission.ArtifactId,
                ["service"] = exception.Service,
                ["submissionStatus"] = status,
                ["retryUrl"] = status == "AnalysisUnavailable" ? $"/submissions/{submission.Id}/retry" : null
            });
    }
}
