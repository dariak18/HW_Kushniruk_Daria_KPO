using System.Text.Json;

namespace VyshBuild.Shared;

// Этот процесс единолично использует каталог. Атомарная замена не даёт прочитать JSON, записанный не полностью
public sealed class JsonRepository<T> where T : class
{
    private readonly string directory;
    private readonly SemaphoreSlim gate = new(1, 1);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public JsonRepository(string directory)
    {
        this.directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(this.directory);
    }

    public async Task SaveAsync(Guid id, T value)
    {
        await gate.WaitAsync();
        var temporary = Path.Combine(directory, $"{id}.{Guid.NewGuid()}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(value, Options));
            File.Move(temporary, PathFor(id), overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            gate.Release();
        }
    }

    public async Task<T?> GetAsync(Guid id)
    {
        await gate.WaitAsync();
        try { return File.Exists(PathFor(id)) ? await ReadAsync(PathFor(id)) : null; }
        finally { gate.Release(); }
    }

    public async Task<IReadOnlyList<T>> ListAsync()
    {
        await gate.WaitAsync();
        try
        {
            var items = new List<T>();
            foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
                items.Add(await ReadAsync(path));
            return items;
        }
        finally { gate.Release(); }
    }

    private string PathFor(Guid id) => Path.Combine(directory, $"{id}.json");
    private static async Task<T> ReadAsync(string path) =>
        JsonSerializer.Deserialize<T>(await File.ReadAllTextAsync(path), Options)
        ?? throw new InvalidDataException("Invalid stored JSON.");
}
