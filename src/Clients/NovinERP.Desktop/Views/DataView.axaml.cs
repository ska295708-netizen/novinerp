using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Platform.Storage;
using NovinERP.Contracts;
using NovinERP.Desktop.Services;
using NovinERP.Desktop.ViewModels;

namespace NovinERP.Desktop.Views;

public partial class DataView : UserControl
{
    public DataView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is DataViewModel vm) vm.ColumnsChanged += () => BuildColumns(vm);
        };
        ExportButton.Click += async (_, _) => await ExportAsync();
        ImportButton.Click += async (_, _) => await ImportAsync();
    }

    private void BuildColumns(DataViewModel vm)
    {
        Grid.Columns.Clear();
        if (vm.Selected is null) return;
        foreach (var f in vm.Selected.Fields.Where(f => f.ShowInGrid).Take(12))
            Grid.Columns.Add(new DataGridTextColumn { Header = f.Title, Binding = new Binding($"[{f.Name.ToLowerInvariant()}]") });
    }

    private async Task ExportAsync()
    {
        if (DataContext is not DataViewModel { Selected: not null } vm) return;
        var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = $"{vm.Selected.Route}.xlsx", DefaultExtension = "xlsx", Title = "خروجی Excel"
        });
        if (file is null) return;
        var bytes = await Session.Api.ExportEntityAsync(vm.Selected.Route, "xlsx");
        await using var s = await file.OpenWriteAsync();
        await s.WriteAsync(bytes);
    }

    private async Task ImportAsync()
    {
        if (DataContext is not DataViewModel { Selected: not null } vm) return;
        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "انتخاب فایل Excel / CSV / JSON / XML", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("داده") { Patterns = ["*.xlsx", "*.csv", "*.json", "*.xml"] }]
        });
        if (files.Count == 0) return;
        try
        {
            await using var s = await files[0].OpenReadAsync();
            var r = await Session.Api.ImportEntityAsync(vm.Selected.Route, s, files[0].Name);
            ImportResult.Text = $"جدید: {r.Inserted}، به‌روزرسانی: {r.Updated}، خطا: {r.Failed}";
            await vm.LoadCommand.ExecuteAsync(null);
        }
        catch (ApiException ex) { ImportResult.Text = ex.Message; }
    }
}
