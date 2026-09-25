using Avalonia.Controls;
using Avalonia.Interactivity;
using NovinERP.Contracts;
using NovinERP.Desktop.Services;

namespace NovinERP.Desktop.Views;

public partial class LoginWindow : Window
{
    public LoginWindow()
    {
        InitializeComponent();
        ServerBox.Text = AppSettings.Current.ServerUrl;
        UserBox.Text = AppSettings.Current.LastUser ?? "admin";
        LoginButton.Click += OnLogin;
    }

    private async void OnLogin(object? sender, RoutedEventArgs e)
    {
        ErrorText.IsVisible = false;
        Busy.IsVisible = true;
        LoginButton.IsEnabled = false;
        try
        {
            var url = (ServerBox.Text ?? "").Trim().TrimEnd('/');
            var api = new NovinApiClient(url);
            await api.LoginAsync(UserBox.Text ?? "", PasswordBox.Text ?? "", CodeBox.IsVisible ? CodeBox.Text : null);
            Session.Api = api;
            AppSettings.Current.ServerUrl = url;
            AppSettings.Current.LastUser = UserBox.Text;
            AppSettings.Current.Save();

            var main = new MainWindow();
            var relogin = false;
            main.Show();
            main.Closed += (_, _) =>
            {
                if (!relogin) (Avalonia.Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Shutdown();
            };
            api.SessionExpired += () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (relogin) return;
                relogin = true;
                api.Logout();
                new LoginWindow().Show();
                main.Close();
            });
            Close();
        }
        catch (TwoFactorRequiredException ex)
        {
            CodeLabel.IsVisible = CodeBox.IsVisible = true;
            CodeBox.Text = "";
            CodeBox.Focus();
            Show(ex.Message);
        }
        catch (ApiException ex) { Show(ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or UriFormatException or TaskCanceledException or InvalidOperationException)
        {
            Show("ارتباط با سرور برقرار نشد: " + ex.Message);
        }
        finally
        {
            Busy.IsVisible = false;
            LoginButton.IsEnabled = true;
        }
    }

    private void Show(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (Session.Api.CurrentUser is null)
            (Avalonia.Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }
}
