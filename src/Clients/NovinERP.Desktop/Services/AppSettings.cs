using System.Text.Json;
using NovinERP.Contracts;

namespace NovinERP.Desktop.Services;

/// <summary>تنظیمات محلی کاربر (آدرس سرور، آخرین کاربر، تم).</summary>
public sealed class AppSettings
{
    public string ServerUrl { get; set; } = "http://localhost:5080";
    public string? LastUser { get; set; }
    public bool DarkMode { get; set; }
    public Guid? TerminalMachineId { get; set; }

    public static AppSettings Current { get; set; } = new();

    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NovinERP", "desktop.json");

    public static AppSettings Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch (Exception) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>نشست جاری کاربر با سرور (کلاینت API مشترک).</summary>
public static class Session
{
    public static NovinApiClient Api { get; set; } = new("http://localhost:5080");
    public static UserInfoDto User => Api.CurrentUser!;
    public static bool Can(string permission) => Api.Can(permission);
}
