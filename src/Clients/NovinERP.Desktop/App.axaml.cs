using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using NovinERP.Desktop.Services;
using NovinERP.Desktop.Views;
using SkiaSharp;

namespace NovinERP.Desktop;

public partial class App : Avalonia.Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // فونت فارسی برای متن نمودارها
        using var font = AssetLoader.Open(new Uri("avares://NovinERP.Desktop/Assets/Fonts/Vazirmatn-Regular.ttf"));
        var typeface = SKTypeface.FromStream(font);
        LiveCharts.Configure(c => c.AddSkiaSharp().HasGlobalSKTypeface(typeface));

        AppSettings.Current = AppSettings.Load();
        RequestedThemeVariant = AppSettings.Current.DarkMode ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
            desktop.MainWindow = new LoginWindow();
            desktop.MainWindow.Show();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
