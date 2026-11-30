using System.Net.Http.Json;
using VyshBuild.Analysis;
using VyshBuild.Shared;

var builder = WebApplication.CreateBuilder(args);
builder.ConfigureApi();
builder.Services.AddSingleton(new JsonRepository<BuildReport>(builder.Configuration["DataPath"] ?? "data/reports"));
builder.Services.AddSingleton<BuildAnalyzer>();
builder.Services.AddSingleton(new SemaphoreSlim(1, 1));
builder.Services.AddHttpClient("store", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["StoreUrl"] ?? "http://localhost:8081");
    client.Timeout = TimeSpan.FromSeconds(10);
    client.MaxResponseContentBufferSize = Limits.RequestBytes;
});
var app = builder.Build();
app.UseApiErrors();
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "analysis" }));
app.MapPost("/reports", async (AnalysisRequest request, JsonRepository<BuildReport> repository,
    BuildAnalyzer analyzer, IHttpClientFactory clients, SemaphoreSlim gate, CancellationToken ct) =>
{
    if (request.SubmissionId == Guid.Empty || request.ArtifactId == Guid.Empty
        || string.IsNullOrWhiteSpace(request.AssignmentId) || request.AssignmentId.Length > 100)
        return Results.Problem(statusCode: 400, title: "Некорректные метаданные сдачи");
    await gate.WaitAsync(ct);
    try
    {
        var existing = await repository.GetAsync(request.SubmissionId);
        if (existing is not null)
            return existing.ArtifactId == request.ArtifactId && existing.AssignmentId == request.AssignmentId
                ? Results.Ok(existing) : Results.Conflict(new { error = "SubmissionId уже использован." });
        var client = clients.CreateClient("store");
        using var metadataRequest = new HttpRequestMessage(HttpMethod.Get, $"/artifacts/{request.ArtifactId}");
        using var metadataResponse = await client.SendCheckedAsync(metadataRequest, "Store", ct);
        var artifact = await metadataResponse.ReadRequiredAsync<Artifact>("Store", ct);
        using var contentRequest = new HttpRequestMessage(HttpMethod.Get, $"/artifacts/{request.ArtifactId}/content");
        using var contentResponse = await client.SendCheckedAsync(contentRequest, "Store", ct);
        var bytes = await contentResponse.Content.ReadAsByteArrayAsync(ct);
        var checks = analyzer.Analyze(artifact.FileName, bytes);
        var success = checks.All(c => c.Passed);
        var report = new BuildReport(request.SubmissionId, request.SubmissionId, request.ArtifactId,
            request.AssignmentId, DateTimeOffset.UtcNow, success ? "Passed" : "Failed", success, checks);
        await repository.SaveAsync(report.Id, report);
        return Results.Created($"/reports/{report.Id}", report);
    }
    finally { gate.Release(); }
});
app.MapGet("/reports/{id:guid}", async (Guid id, JsonRepository<BuildReport> repository) =>
    await repository.GetAsync(id) is { } report ? Results.Ok(report) : Results.NotFound());
app.MapGet("/assignments/{assignmentId}/reports", async (string assignmentId,
    JsonRepository<BuildReport> repository) => Results.Ok((await repository.ListAsync())
        .Where(r => r.AssignmentId == assignmentId).OrderBy(r => r.CreatedAt)));
app.Run();
