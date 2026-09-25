using Avalonia.Controls;
using NovinERP.Desktop.ViewModels;

namespace NovinERP.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainWindowViewModel();
    }
}
