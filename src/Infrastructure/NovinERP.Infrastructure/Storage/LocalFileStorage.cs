using Microsoft.Extensions.Options;
using NovinERP.Application.Abstractions;

namespace NovinERP.Infrastructure.Storage;

public sealed class StorageOptions
{
    public string RootPath { get; set; } = "data/uploads";
    public long MaxFileSizeBytes { get; set; } = 50 * 1024 * 1024;
}

/// <summary>ذخیره‌سازی فایل روی دیسک (قابل جایگزینی با MinIO/S3).</summary>
public sealed class LocalFileStorage(IOptions<StorageOptions> options) : IFileStorage
{
    private readonly string _root = Path.GetFullPath(options.Value.RootPath);

    public async Task<string> SaveAsync(Stream content, string fileName, CancellationToken ct = default)
    {
        var safeName = string.Concat(Path.GetFileName(fileName).Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        var relative = Path.Combine(DateTime.UtcNow.ToString("yyyy/MM"), $"{Guid.NewGuid():N}_{safeName}");
        var full = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await using var fs = File.Create(full);
        await content.CopyToAsync(fs, ct);
        if (fs.Length > options.Value.MaxFileSizeBytes)
        {
            fs.Close();
            File.Delete(full);
            throw new BusinessException("حجم فایل بیش از حد مجاز است.");
        }
        return relative.Replace('\\', '/');
    }

    public Task<Stream> OpenAsync(string path, CancellationToken ct = default)
    {
        var full = Resolve(path);
        return Task.FromResult<Stream>(File.OpenRead(full));
    }

    public Task DeleteAsync(string path, CancellationToken ct = default)
    {
        var full = Resolve(path);
        if (File.Exists(full)) File.Delete(full);
        return Task.CompletedTask;
    }

    private string Resolve(string path)
    {
        var full = Path.GetFullPath(Path.Combine(_root, path));
        if (!full.StartsWith(_root, StringComparison.Ordinal)) throw new ForbiddenException("مسیر فایل نامعتبر است.");
        return full;
    }
}
