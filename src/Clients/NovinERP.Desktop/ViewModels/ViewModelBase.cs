using CommunityToolkit.Mvvm.ComponentModel;
using NovinERP.Contracts;

namespace NovinERP.Desktop.ViewModels;

public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _message;
    [ObservableProperty] private bool _isError;

    /// <summary>اجرای ایمن فراخوانی سرور با نمایش خطا به فارسی.</summary>
    protected async Task RunAsync(Func<Task> action, string? success = null)
    {
        IsBusy = true;
        IsError = false;
        Message = null;
        try
        {
            await action();
            if (success is not null) Message = success;
        }
        catch (ApiException ex) { IsError = true; Message = ex.Message; }
        catch (HttpRequestException) { IsError = true; Message = "ارتباط با سرور برقرار نیست. اتصال شبکه یا آدرس سرور را بررسی کنید."; }
        catch (TaskCanceledException) { IsError = true; Message = "پاسخ سرور بیش از حد طول کشید."; }
        catch (Exception ex) { IsError = true; Message = ex.Message; }
        finally { IsBusy = false; }
    }
}

/// <summary>صفحه‌ای که هنگام نمایش بارگذاری و هنگام خروج آزاد می‌شود.</summary>
public abstract class PageViewModel : ViewModelBase
{
    public abstract string Title { get; }
    public virtual Task OnShownAsync() => Task.CompletedTask;
    public virtual void OnHidden() { }
}

public sealed record NavItem(string Title, string Icon, Func<PageViewModel> Factory, string? Permission = null);
