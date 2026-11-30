using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using VyshBuild.Shared;

namespace VyshBuild.Analysis;

// Выполняется только проверка структуры. Загруженный код, цели проекта и скрипты не запускаются
public sealed class BuildAnalyzer
{
    private const int MaxEntries = 1000;
    private const long MaxExpandedBytes = 20 * 1024 * 1024;
    private const int MaxTextBytes = 1024 * 1024;

    public IReadOnlyList<CheckResult> Analyze(string fileName, byte[] content)
    {
        var checks = new List<CheckResult>();
        checks.Add(new("non-empty", content.Length > 0, content.Length > 0 ? "Файл не пустой." : "Файл пустой."));
        if (content.Length == 0) return checks;
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension == ".cs")
        {
            checks.Add(new("format", true, "Отдельный исходник C#."));
            CheckSource(Decode(content), checks);
            return checks;
        }
        if (extension != ".zip")
        {
            checks.Add(new("format", false, "Поддерживаются только .cs и .zip."));
            return checks;
        }
        try
        {
            using var archive = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
            if (archive.Entries.Count > MaxEntries || archive.Entries.Sum(e => e.Length) > MaxExpandedBytes)
                return Failed(checks, "archive-limits", "Архив превышает 1000 записей или 20 МиБ после распаковки.");
            var entries = archive.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (name.StartsWith('/') || name.Contains(':') || name.Split('/').Any(s => s is ".." or ".")
                    || !names.Add(name))
                    return Failed(checks, "archive-paths", "Небезопасные или повторяющиеся пути в ZIP.");
            }
            // Считываем каждую запись с проверкой фактического размера, даже если метаданные ZIP ошибочны
            long total = 0;
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                using var input = entry.Open();
                using var output = new MemoryStream();
                var textFile = name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);
                var buffer = new byte[8192];
                int count;
                while ((count = input.Read(buffer)) > 0)
                {
                    total += count;
                    if (total > MaxExpandedBytes) return Failed(checks, "archive-limits", "Архив слишком большой.");
                    if (textFile)
                    {
                        if (output.Length + count > MaxTextBytes)
                            return Failed(checks, "text-size", "Исходник или csproj больше 1 МиБ.");
                        output.Write(buffer, 0, count);
                    }
                }
                if (textFile && !name.Split('/').Any(s => s is "bin" or "obj"))
                    texts[name] = Decode(output.ToArray());
            }
            checks.Add(new("zip", true, "ZIP прочитан; пути и размеры допустимы."));
            var projects = texts.Where(pair => pair.Key.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToList();
            checks.Add(new("project", projects.Count > 0, projects.Count > 0
                ? $"Найдено .csproj: {projects.Count}." : "В архиве нет .csproj."));
            foreach (var project in projects)
            {
                bool valid;
                try
                {
                    using var reader = XmlReader.Create(new StringReader(project.Value),
                        new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                    var document = XDocument.Load(reader);
                    valid = document.Root?.Name.LocalName == "Project" && document.Descendants()
                        .Any(e => e.Name.LocalName is "TargetFramework" or "TargetFrameworks"
                            && !string.IsNullOrWhiteSpace(e.Value));
                }
                catch (XmlException) { valid = false; }
                checks.Add(new("project-xml", valid, $"{project.Key}: " + (valid
                    ? "корректный XML, указан TargetFramework." : "некорректный XML или нет TargetFramework.")));
            }
            var sources = texts.Where(pair => pair.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToList();
            checks.Add(new("sources", sources.Count > 0, sources.Count > 0
                ? $"Найдено .cs: {sources.Count}." : "Нет исходников C# вне bin/obj."));
            if (sources.Count > 0) CheckSource(string.Join("\n", sources.Select(s => s.Value)), checks);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or NotSupportedException)
        {
            checks.Add(new("zip", false, "ZIP повреждён или использует неподдерживаемое сжатие."));
        }
        return checks;
    }

    private static void CheckSource(string source, List<CheckResult> checks)
    {
        var meaningful = !string.IsNullOrWhiteSpace(source);
        checks.Add(new("source-content", meaningful, meaningful ? "Исходник содержит текст." : "Исходник пустой."));
        var marker = Regex.IsMatch(source, @"\b(class|struct|interface|record|enum)\s+\w+|\bMain\s*\(|\bConsole\s*\.");
        checks.Add(new("csharp-markers", marker, marker
            ? "Найдена декларация типа или признак точки входа C#."
            : "Не найдены декларации типов, Main или Console."));
    }
    private static string Decode(byte[] content) => Encoding.UTF8.GetString(content).TrimStart('\uFEFF');
    private static IReadOnlyList<CheckResult> Failed(List<CheckResult> checks, string name, string message)
    {
        checks.Add(new(name, false, message));
        return checks;
    }
}
