using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace NovinERP.Desktop.Views;

public static class Converters
{
    public static readonly IValueConverter ConnectedBrush =
        new FuncValueConverter<bool, IBrush>(c => c ? Brushes.LimeGreen : Brushes.OrangeRed);

    public static readonly IValueConverter IconGeometry =
        new FuncValueConverter<string?, Geometry?>(key =>
            key is not null && Application.Current!.TryGetResource(key, null, out var r) ? r as Geometry : null);

    public static readonly IValueConverter NotNull = new FuncValueConverter<object?, bool>(o => o is not null);

    public static readonly IValueConverter StateBrush =
        new FuncValueConverter<string?, IBrush>(s => ViewModels.Ui.StateBrush(s ?? ""));

    public static readonly IValueConverter SeverityBrush =
        new FuncValueConverter<string?, IBrush>(s => new SolidColorBrush(Color.Parse(s switch { "Critical" => "#DC2626", "Major" => "#EA580C", "Minor" => "#0284C7", _ => "#64748B" })));
}
