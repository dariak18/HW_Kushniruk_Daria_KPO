using VyshBuild.Shared;

var builder = WebApplication.CreateBuilder(args);
builder.ConfigureApi();
var root = Path.GetFullPath(builder.Configuration["DataPath"] ?? "data/store");
builder.Services.AddSingleton(new JsonRepository<Artifact>(Path.Combine(root, "metadata")));
builder.Services.AddSingleton(new ArtifactStorage(Path.Combine(root, "files")));
var app = builder.Build();
app.UseApiErrors();
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "store" }));

app.MapPut("/artifacts/{id:guid}", async (Guid id, string fileName, HttpRequest request,
    ArtifactStorage storage, JsonRepository<Artifact> metadata, CancellationToken ct) =>
{
    var safeName = Path.GetFileName(fileName.Replace('\\', '/'));
    if (string.IsNullOrWhiteSpace(safeName) || safeName.Length > 180 || safeName.Any(char.IsControl))
        return Results.Problem(statusCode: 400, title: "Некорректное имя файла");
    if (request.ContentLength > Limits.FileBytes)
        return Results.Problem(statusCode: 413, title: "Файл больше 10 МиБ");
    await storage.Gate.WaitAsync(ct);
    try
    {
        var existing = await metadata.GetAsync(id);
        if (existing is not null) return Results.Ok(existing);
        var size = await storage.SaveAsync(id, request.Body, ct);
        var artifact = new Artifact(id, safeName, size, DateTimeOffset.UtcNow);
        await metadata.SaveAsync(id, artifact);
        return Results.Created($"/artifacts/{id}", artifact);
    }
    finally { storage.Gate.Release(); }
});
app.MapGet("/artifacts/{id:guid}", async (Guid id, JsonRepository<Artifact> metadata) =>
    await metadata.GetAsync(id) is { } artifact ? Results.Ok(artifact) : Results.NotFound());
app.MapGet("/artifacts/{id:guid}/content", async (Guid id, JsonRepository<Artifact> metadata,
    ArtifactStorage storage) => await metadata.GetAsync(id) is { } artifact
        ? Results.File(storage.PathFor(id), "application/octet-stream", artifact.FileName)
        : Results.NotFound());
app.Run();
