using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

await new IntegrationRunner().RunAsync();

internal sealed class IntegrationRunner
{
    private readonly string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
    private readonly string temp = Path.Combine(Path.GetTempPath(), "vyshbuild-integration-" + Guid.NewGuid().ToString("N"));
    private readonly string dotnet = Environment.GetEnvironmentVariable("DOTNET") ?? "dotnet";
    private readonly int port = int.TryParse(Environment.GetEnvironmentVariable("TEST_PORT"), out var p) ? p : 18080;
    private readonly Dictionary<string, Process> processes = new();
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(40) };
    private int checks;

    private string Base(int offset = 0) => $"http://127.0.0.1:{port + offset}";
    private static JsonNode? Json(byte[] bytes) => JsonNode.Parse(Encoding.UTF8.GetString(bytes));

    private static string? Value(JsonNode? node, params string[] path)
    {
        foreach (var key in path) node = node?[key];
        return node?.ToString();
    }

    private static bool Flag(JsonNode? node, params string[] path) => Value(node, path) == "true";
    private static int Number(JsonNode? node, params string[] path) => int.Parse(Value(node, path) ?? "-1");

    private void Check(bool condition, string label)
    {
        if (!condition) throw new Exception("FAIL " + label);
        Console.WriteLine("PASS " + label);
        checks++;
    }

    private async Task<(HttpStatusCode status, JsonNode? json, byte[] bytes)> RequestAsync(
        string path, HttpMethod? method = null, HttpContent? content = null, int offset = 0)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, Base(offset) + path) { Content = content };
        using var response = await http.SendAsync(request);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var json = response.Content.Headers.ContentType?.MediaType?.Contains("json") == true ? Json(bytes) : null;
        return (response.StatusCode, json, bytes);
    }

    private async Task<(HttpStatusCode status, JsonNode? json, byte[] bytes)> UploadAsync(
        string filename = "Hello.cs", byte[]? content = null, string student = "Student", string assignment = "HW3")
    {
        content ??= await File.ReadAllBytesAsync(Path.Combine(root, "samples", filename));
        using var form = new MultipartFormDataContent("VyshBuildBoundary");
        form.Add(new StringContent(student), "student");
        form.Add(new StringContent(assignment), "assignmentId");
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", filename);
        return await RequestAsync("/submissions", HttpMethod.Post, form);
    }

    private async Task StartAsync(string name, int offset)
    {
        var dll = Path.Combine(root, "src", name, "bin", "Release", "net10.0", name + ".dll");
        var psi = new ProcessStartInfo(dotnet)
        {
            WorkingDirectory = Path.Combine(root, "src", name),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        psi.ArgumentList.Add(dll);
        psi.Environment["ASPNETCORE_URLS"] = Base(offset);
        psi.Environment["DataPath"] = Path.Combine(temp, name);
        psi.Environment["StoreUrl"] = Base(1);
        psi.Environment["AnalysisUrl"] = Base(2);
        psi.Environment["DOTNET_PROCESSOR_COUNT"] = "2";

        var proc = Process.Start(psi) ?? throw new Exception("Cannot start " + name);
        processes[name] = proc;

        var log = Path.Combine(temp, name + ".log");
        _ = Task.Run(async () =>
        {
            try { await File.AppendAllTextAsync(log, await proc.StandardOutput.ReadToEndAsync()); }
            catch (Exception) { }
        });
        _ = Task.Run(async () =>
        {
            try { await File.AppendAllTextAsync(log, await proc.StandardError.ReadToEndAsync()); }
            catch (Exception) { }
        });

        for (var i = 0; i < 100; i++)
        {
            if (proc.HasExited) throw new Exception(name + " exited; logs: " + temp);
            try
            {
                if ((await RequestAsync("/health", offset: offset)).status == HttpStatusCode.OK)
                    return;
            }
            catch (HttpRequestException) { }

            await Task.Delay(100);
        }

        throw new Exception(name + " did not start; logs: " + temp);
    }

    private void Stop(string name)
    {
        if (!processes.Remove(name, out var proc)) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(8000);
            }
        }
        finally { proc.Dispose(); }
    }

    private async Task BuildAsync()
    {
        var psi = new ProcessStartInfo(dotnet) { WorkingDirectory = root, UseShellExecute = false };
        foreach (var arg in new[] { "build", "VyshBuild.sln", "-c", "Release", "-m:1", "-p:UseSharedCompilation=false", "--nologo", "-v:quiet" })
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi) ?? throw new Exception("dotnet build did not start");
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0) throw new Exception("dotnet build failed");
    }

    public async Task RunAsync()
    {
        Directory.CreateDirectory(temp);

        try
        {
            await BuildAsync();
            await StartAsync("FileStoringService", 1);
            await StartAsync("FileAnalysisService", 2);
            await StartAsync("ApiGateway", 0);

            var home = await RequestAsync("/");
            Check(home.status == HttpStatusCode.OK && Encoding.UTF8.GetString(home.bytes).Contains("ВышBuild"), "web UI served");

            var success = await UploadAsync(student: "Дарья");
            Check(success.status == HttpStatusCode.Created && Flag(success.json, "report", "success"), "successful submission");

            var id = Value(success.json, "submission", "id") ?? throw new Exception("No submission id");
            Check(Value((await RequestAsync($"/submissions/{id}")).json, "student") == "Дарья", "submission metadata");
            Check(Flag((await RequestAsync($"/reports/{id}")).json, "success"), "report retrieval");

            var downloadedArtifact = await RequestAsync($"/artifacts/{id}/content");
            var expectedArtifact = await File.ReadAllBytesAsync(
                Path.Combine(root, "samples", "Hello.cs"));

            Check(
                downloadedArtifact.bytes.SequenceEqual(expectedArtifact),
                "exact artifact download"
            );

            foreach (var filename in new[] { "Invalid.cs", "Empty.cs", "OnlyReadme.zip" })
            {
                var result = await UploadAsync(filename);
                Check(result.status == HttpStatusCode.Created && !Flag(result.json, "report", "success"), "failed report: " + filename);
            }

            Check(Flag((await UploadAsync("GoodProject.zip")).json, "report", "success"), "valid ZIP project");
            Check((await UploadAsync(student: " ")).status == HttpStatusCode.BadRequest, "invalid metadata");
            Check((int)(await UploadAsync(content: new byte[10 * 1024 * 1024 + 1])).status == 413, "upload size limit");
            Check((await RequestAsync("/reports/" + Guid.NewGuid())).status == HttpStatusCode.NotFound, "unknown report");

            var summary = (await RequestAsync("/assignments/HW3/reports")).json;
            Check(Number(summary, "total") == 5 && Number(summary, "passed") == 2 && Number(summary, "failed") == 3, "assignment summary");
            Check(Number((await RequestAsync("/assignments/missing/reports")).json, "total") == 0, "empty assignment");

            var retries = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                RequestAsync($"/submissions/{id}/retry", HttpMethod.Post, new ByteArrayContent(Array.Empty<byte>()))));

            Check(retries.All(r => r.status == HttpStatusCode.OK && Value(r.json, "report", "id") == id), "concurrent retries are idempotent");
            Check(Number((await RequestAsync("/assignments/HW3/reports")).json, "total") == 5, "retry creates no duplicate");

            Stop("FileAnalysisService");

            var failedAnalysis = await UploadAsync();
            var interruptedId = Value(failedAnalysis.json, "submissionId") ?? throw new Exception("No interrupted id");

            Check((int)failedAnalysis.status == 503 && Value(failedAnalysis.json, "submissionStatus") == "AnalysisUnavailable", "analysis failure returns useful 503");
            Check(Value((await RequestAsync($"/submissions/{interruptedId}")).json, "status") == "AnalysisUnavailable", "failure state persisted");
            Check((await RequestAsync($"/artifacts/{interruptedId}/content")).status == HttpStatusCode.OK, "artifact survives analysis failure");
            Check((int)(await RequestAsync($"/reports/{id}")).status == 503, "report API when analysis is down");
            Check((int)(await RequestAsync("/assignments/HW3/reports")).status == 503, "summary when analysis is down");

            await StartAsync("FileAnalysisService", 2);

            Check((await RequestAsync($"/reports/{interruptedId}")).status == HttpStatusCode.NotFound, "not-yet-created report returns 404");
            Check(Flag((await RequestAsync($"/submissions/{interruptedId}/retry", HttpMethod.Post, new ByteArrayContent(Array.Empty<byte>()))).json, "report", "success"), "retry after recovery");

            Stop("FileStoringService");

            var failedStorage = await UploadAsync();
            var storageId = Value(failedStorage.json, "submissionId") ?? throw new Exception("No storage id");

            Check((int)failedStorage.status == 503 && Value(failedStorage.json, "submissionStatus") == "StorageUnavailable", "store failure returns useful 503");
            Check((int)(await RequestAsync($"/submissions/{storageId}/retry", HttpMethod.Post, new ByteArrayContent(Array.Empty<byte>()))).status == 409, "retry blocked for unsaved file");
            Check((int)(await RequestAsync($"/artifacts/{id}/content")).status == 503, "download when store is down");
            Check((await RequestAsync("/assignments/HW3/reports")).status == HttpStatusCode.OK, "reports independent of store availability");

            await StartAsync("FileStoringService", 1);

            foreach (var name in processes.Keys.ToArray()) Stop(name);

            await StartAsync("FileStoringService", 1);
            await StartAsync("FileAnalysisService", 2);
            await StartAsync("ApiGateway", 0);

            Check(Flag((await RequestAsync($"/reports/{id}")).json, "success"), "reports survive full restart");
            Check(Value((await RequestAsync($"/submissions/{id}")).json, "status") == "Completed", "submissions survive restart");
            Check((await RequestAsync($"/artifacts/{id}/content")).status == HttpStatusCode.OK, "artifacts survive restart");

            summary = (await RequestAsync("/assignments/HW3/reports")).json;
            Check(Number(summary, "total") == 7 && Number(summary, "passed") == 3 && Number(summary, "failed") == 3 && Number(summary, "pendingOrUnavailable") == 1, "summary includes unavailable submission");

            Console.WriteLine($"{checks} integration checks passed.");
        }
        catch
        {
            Console.Error.WriteLine("Logs: " + temp);

            foreach (var file in Directory.GetFiles(temp, "*.log"))
            {
                Console.Error.WriteLine("--- " + Path.GetFileName(file) + " ---");
                var content = await File.ReadAllTextAsync(file);
                Console.Error.WriteLine(content.Length > 5000 ? content[^5000..] : content);
            }

            throw;
        }
        finally
        {
            foreach (var name in processes.Keys.ToArray()) Stop(name);
            http.Dispose();
        }
    }
}
