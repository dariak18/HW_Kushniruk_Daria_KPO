using VyshBuild.Shared;

public sealed class ArtifactStorage
{
    private readonly string directory;
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public ArtifactStorage(string directory)
    {
        this.directory = directory;
        Directory.CreateDirectory(directory);
    }
    public string PathFor(Guid id) => Path.Combine(directory, $"{id}.bin");

    public async Task<long> SaveAsync(Guid id, Stream source, CancellationToken ct)
    {
        var temporary = Path.Combine(directory, $"{Guid.NewGuid()}.tmp");
        try
        {
            long size = 0;
            await using (var output = File.Create(temporary))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    size += read;
                    if (size > Limits.FileBytes) throw new BadHttpRequestException("Файл больше 10 МиБ", 413);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }
            File.Move(temporary, PathFor(id), overwrite: true);
            return size;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
