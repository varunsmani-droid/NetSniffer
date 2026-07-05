using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using NetSniffer.App.ViewModels;

namespace NetSniffer.App.Views;

public partial class MainWindow : Window
{
    // True once the user has scrolled away from the bottom of the WS messages grid.
    // While true we stop auto-scrolling on new frames so we don't yank them away from
    // whatever they're reading; it resets once they scroll back down themselves.
    private bool _userScrolledAwayFromBottom;

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;

        Loaded += (_, _) =>
        {
            // ScrollChanged bubbles up from the DataGrid's internal ScrollViewer, so we can
            // listen for it directly on the grid without digging through the visual tree.
            WsMessagesGrid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnMessagesScrollChanged), true);

            // Items is tied to the control instance and stays valid across ItemsSource swaps
            // (switching selected session, or the collection view refreshing due to filtering),
            // so this one subscription covers every session's message list.
            ((INotifyCollectionChanged)WsMessagesGrid.Items).CollectionChanged += OnMessagesCollectionChanged;
        };
    }

    private void OnMessagesScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Small tolerance to absorb rounding/scrollbar-arrow nudges near the bottom.
        const double bottomTolerance = 2.0;
        _userScrolledAwayFromBottom = e.VerticalOffset < e.ExtentHeight - e.ViewportHeight - bottomTolerance;
    }

    private void OnMessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add) return;
        if (_userScrolledAwayFromBottom) return;
        if (WsMessagesGrid.Items.Count == 0) return;

        // Defer until after layout so the new row actually exists to scroll to.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (WsMessagesGrid.Items.Count == 0) return;
            WsMessagesGrid.ScrollIntoView(WsMessagesGrid.Items[^1]);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.IsCapturing)
        {
            vm.StopCaptureCommand.Execute(null);
        }
    }
}
