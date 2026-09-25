using Avalonia;
using Avalonia.Media;

namespace NovinERP.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new FontManagerOptions { DefaultFamilyName = "avares://NovinERP.Desktop/Assets/Fonts#Vazirmatn" })
            .LogToTrace();
}
