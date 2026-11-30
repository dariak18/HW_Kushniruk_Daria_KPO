using System.Net;
using VyshBuild.Shared;

var builder = WebApplication.CreateBuilder(args);
builder.ConfigureApi();
builder.Services.AddSingleton(new JsonRepository<Submission>(builder.Configuration["DataPath"] ?? "data/submissions"));
builder.Services.AddSingleton<SubmissionWorkflow>();
builder.Services.AddHttpClient("store", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["StoreUrl"] ?? "http://localhost:8081");
    client.Timeout = TimeSpan.FromSeconds(10);
    client.MaxResponseContentBufferSize = Limits.RequestBytes;
});
builder.Services.AddHttpClient("analysis", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["AnalysisUrl"] ?? "http://localhost:8082");
    client.Timeout = TimeSpan.FromSeconds(30);
});
var app = builder.Build();
app.UseApiErrors();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "gateway" }));

app.MapPost("/submissions", async (HttpRequest request, JsonRepository<Submission> repository,
    IHttpClientFactory clients, SubmissionWorkflow workflow, CancellationToken ct) =>
{
    if (!request.HasFormContentType)
        return Results.Problem(statusCode: 400, title: "Ожидается multipart/form-data");
    var form = await request.ReadFormAsync(ct);
    var student = form["student"].ToString().Trim();
    var assignmentId = form["assignmentId"].ToString().Trim();
    var file = form.Files.GetFile("file");
    if (student.Length is 0 or > 100 || assignmentId.Length is 0 or > 100 || file is null || form.Files.Count != 1)
        return Results.Problem(statusCode: 400, title: "Укажите student, assignmentId (до 100 символов) и один file");
    if (file.Length > Limits.FileBytes)
        return Results.Problem(statusCode: 413, title: "Файл больше 10 МиБ");
    var fileName = Path.GetFileName(file.FileName.Replace('\\', '/'));
    if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 180 || fileName.Any(char.IsControl))
        return Results.Problem(statusCode: 400, title: "Некорректное имя файла");
    var id = Guid.NewGuid();
    var submission = new Submission(id, student, assignmentId, id, DateTimeOffset.UtcNow, "PendingStorage");
    await workflow.Gate.WaitAsync(ct);
    try
    {
        await repository.SaveAsync(id, submission);
        try
        {
            await using var stream = file.OpenReadStream();
            using var storeRequest = new HttpRequestMessage(HttpMethod.Put,
                $"/artifacts/{id}?fileName={Uri.EscapeDataString(fileName)}")
            { Content = new StreamContent(stream) };
            using var response = await clients.CreateClient("store").SendCheckedAsync(storeRequest, "Store", ct);
            await response.ReadRequiredAsync<Artifact>("Store", ct);
        }
        catch (DependencyException exception) { return await workflow.FailureAsync(submission, exception, "StorageUnavailable"); }
        submission = submission with { Status = "Stored" };
        await repository.SaveAsync(id, submission);
        try { return Results.Created($"/submissions/{id}", await workflow.AnalyzeAsync(submission, ct)); }
        catch (DependencyException exception) { return await workflow.FailureAsync(submission, exception, "AnalysisUnavailable"); }
    }
    finally { workflow.Gate.Release(); }
});

app.MapGet("/submissions/{id:guid}", async (Guid id, JsonRepository<Submission> repository) =>
    await repository.GetAsync(id) is { } submission ? Results.Ok(submission) : Results.NotFound());

app.MapPost("/submissions/{id:guid}/retry", async (Guid id, JsonRepository<Submission> repository,
    SubmissionWorkflow workflow, CancellationToken ct) =>
{
    await workflow.Gate.WaitAsync(ct);
    try
    {
        var submission = await repository.GetAsync(id);
        if (submission is null) return Results.NotFound();
        if (submission.Status is "StorageUnavailable" or "PendingStorage")
            return Results.Problem(statusCode: 409, title: "Сохранение файла не подтверждено. Отправьте файл новой сдачей.");
        try { return Results.Ok(await workflow.AnalyzeAsync(submission, ct)); }
        catch (DependencyException exception)
        {
            if (submission.Status == "Completed") throw;
            return await workflow.FailureAsync(submission, exception, "AnalysisUnavailable");
        }
    }
    finally { workflow.Gate.Release(); }
});

app.MapGet("/reports/{id:guid}", async (Guid id, JsonRepository<Submission> repository,
    IHttpClientFactory clients, CancellationToken ct) =>
{
    if (await repository.GetAsync(id) is null) return Results.NotFound();
    using var request = new HttpRequestMessage(HttpMethod.Get, $"/reports/{id}");
    using var response = await clients.CreateClient("analysis").SendCheckedAsync(request, "Analyze", ct, allowNotFound: true);
    if (response.StatusCode == HttpStatusCode.NotFound) return Results.NotFound();
    return Results.Ok(await response.ReadRequiredAsync<BuildReport>("Analyze", ct));
});

app.MapGet("/assignments/{assignmentId}/reports", async (string assignmentId,
    JsonRepository<Submission> repository, IHttpClientFactory clients, CancellationToken ct) =>
{
    using var request = new HttpRequestMessage(HttpMethod.Get,
        $"/assignments/{Uri.EscapeDataString(assignmentId)}/reports");
    using var response = await clients.CreateClient("analysis").SendCheckedAsync(request, "Analyze", ct);
    var reports = await response.ReadRequiredAsync<List<BuildReport>>("Analyze", ct);
    var bySubmission = reports.ToDictionary(r => r.SubmissionId);
    var rows = (await repository.ListAsync()).Where(s => s.AssignmentId == assignmentId)
        .OrderByDescending(s => s.SubmittedAt).Select(s => new SubmissionResult(s, bySubmission.GetValueOrDefault(s.Id))).ToList();
    return Results.Ok(new AssignmentSummary(assignmentId, rows.Count,
        rows.Count(r => r.Report?.Success == true), rows.Count(r => r.Report?.Success == false),
        rows.Count(r => r.Report is null), rows));
});

app.MapGet("/artifacts/{id:guid}/content", async (Guid id, JsonRepository<Submission> repository,
    IHttpClientFactory clients, CancellationToken ct) =>
{
    if (await repository.GetAsync(id) is null) return Results.NotFound();
    using var request = new HttpRequestMessage(HttpMethod.Get, $"/artifacts/{id}/content");
    using var response = await clients.CreateClient("store").SendCheckedAsync(request, "Store", ct, allowNotFound: true);
    if (response.StatusCode == HttpStatusCode.NotFound) return Results.NotFound();
    var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
        ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? $"{id}.bin";
    return Results.File(await response.Content.ReadAsByteArrayAsync(ct), "application/octet-stream", fileName);
});
app.Run();
