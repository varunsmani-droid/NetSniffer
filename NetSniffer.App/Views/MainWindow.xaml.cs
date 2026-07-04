using System.Windows;
using NetSniffer.App.ViewModels;

namespace NetSniffer.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.IsCapturing)
        {
            vm.StopCaptureCommand.Execute(null);
        }
    }
}
