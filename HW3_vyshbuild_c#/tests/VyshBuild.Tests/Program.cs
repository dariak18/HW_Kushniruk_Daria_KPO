using System.IO.Compression;
using System.Text;
using VyshBuild.Analysis;
using VyshBuild.Shared;

var analyzer = new BuildAnalyzer();
int passed = 0;
void Test(string name, Action action)
{
    action(); passed++; Console.WriteLine($"PASS {name}");
}
void Assert(bool value) { if (!value) throw new Exception("Assertion failed"); }
byte[] Zip(params (string Name, string Text)[] files)
{
    using var bytes = new MemoryStream();
    using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        foreach (var (name, text) in files)
        { using var writer = new StreamWriter(archive.CreateEntry(name).Open()); writer.Write(text); }
    return bytes.ToArray();
}
bool Success(string name, byte[] bytes) => analyzer.Analyze(name, bytes).All(c => c.Passed);
var project = ("Demo/Demo.csproj", "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
var source = ("Demo/Program.cs", "Console.WriteLine(42);");
Test("empty", () => Assert(!Success("a.cs", [])));
Test("top-level statements", () => Assert(Success("a.cs", Encoding.UTF8.GetBytes(source.Item2))));
Test("class library", () => Assert(Success("a.cs", Encoding.UTF8.GetBytes("public class Sample {}"))));
Test("whitespace", () => Assert(!Success("a.cs", Encoding.UTF8.GetBytes("  \n"))));
Test("plain text", () => Assert(!Success("a.cs", Encoding.UTF8.GetBytes("Hello world"))));
Test("unsupported extension", () => Assert(!Success("a.exe", [1, 2, 3])));
Test("uppercase extension", () => Assert(Success("A.CS", Encoding.UTF8.GetBytes(source.Item2))));
Test("valid project", () => Assert(Success("a.zip", Zip(project, source))));
Test("README only", () => Assert(!Success("a.zip", Zip(("README.md", "Hello")))));
Test("no csproj", () => Assert(!Success("a.zip", Zip(source))));
Test("no source", () => Assert(!Success("a.zip", Zip(project))));
Test("invalid XML", () => Assert(!Success("a.zip", Zip(("a.csproj", "<Project>"), source))));
Test("no framework", () => Assert(!Success("a.zip", Zip(("a.csproj", "<Project/>"), source))));
Test("DTD rejected", () => Assert(!Success("a.zip", Zip(("a.csproj", "<!DOCTYPE Project [<!ENTITY x 'net8.0'>]><Project><TargetFramework>&x;</TargetFramework></Project>"), source))));
Test("corrupt ZIP", () => Assert(!Success("a.zip", [1, 2, 3])));
Test("traversal path", () => Assert(!Success("a.zip", Zip(project, source, ("../evil", "x")))));
Test("absolute path", () => Assert(!Success("a.zip", Zip(project, source, ("/evil", "x")))));
Test("windows traversal", () => Assert(!Success("a.zip", Zip(project, source, (@"..\evil", "x")))));
Test("duplicate path", () => Assert(!Success("a.zip", Zip(project, source, source))));
Test("ignore generated sources", () => Assert(!Success("a.zip", Zip(project, ("Demo/obj/Program.cs", source.Item2)))));
Test("text size limit", () => Assert(!Success("a.zip", Zip(project, ("a.cs", new string('x', 1024 * 1024 + 1))))));
Test("entry count limit", () => Assert(!Success("a.zip", Zip(Enumerable.Range(0, 1001).Select(i => ($"f{i}", "x")).ToArray()))));
Test("expanded size limit", () => Assert(!Success("a.zip", Zip(project, source, ("large.txt", new string('x', 21 * 1024 * 1024))))));
var temp = Path.Combine(Path.GetTempPath(), $"vyshbuild-tests-{Guid.NewGuid()}");
try
{
    var repository = new JsonRepository<Submission>(temp);
    var id = Guid.NewGuid();
    var submission = new Submission(id, "Student", "HW3", id, DateTimeOffset.UtcNow, "Stored");
    await repository.SaveAsync(id, submission);
    Test("persistence across instances", () => Assert(new JsonRepository<Submission>(temp).GetAsync(id).GetAwaiter().GetResult() == submission));
    await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => repository.SaveAsync(id, submission with { Status = "Completed" })));
    Test("atomic concurrent writes", () => Assert(repository.ListAsync().GetAwaiter().GetResult().Count == 1 && repository.GetAsync(id).GetAwaiter().GetResult()?.Status == "Completed"));
    Test("missing record", () => Assert(repository.GetAsync(Guid.NewGuid()).GetAwaiter().GetResult() is null));
}
finally { Directory.Delete(temp, true); }
Console.WriteLine($"{passed} tests passed.");
