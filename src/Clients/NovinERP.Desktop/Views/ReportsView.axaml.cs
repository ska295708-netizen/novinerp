using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Platform.Storage;
using NovinERP.Desktop.Services;
using NovinERP.Desktop.ViewModels;

namespace NovinERP.Desktop.Views;

public partial class ReportsView : UserControl
{
    public ReportsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ReportsViewModel vm) vm.ResultChanged += () => BuildColumns(vm);
        };
        ExcelButton.Click += async (_, _) => await ExportAsync("xlsx");
        PdfButton.Click += async (_, _) => await ExportAsync("pdf");
    }

    private void BuildColumns(ReportsViewModel vm)
    {
        Grid.Columns.Clear();
        if (vm.Result is null) return;
        foreach (var c in vm.Result.Columns)
            Grid.Columns.Add(new DataGridTextColumn { Header = c.Title, Binding = new Binding($"[{c.Key}]") });
    }

    private async Task ExportAsync(string format)
    {
        if (DataContext is not ReportsViewModel { Selected: not null } vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = $"{vm.Selected.Key}.{format}",
            DefaultExtension = format,
            Title = "ذخیره گزارش"
        });
        if (file is null) return;
        var bytes = await Session.Api.ExportReportAsync(vm.Request(), format);
        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(bytes);
    }
}
