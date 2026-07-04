using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetSniffer.Core.Models;
using NetSniffer.Core.Proxy;

namespace NetSniffer.App.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly Dispatcher _dispatcher = Application.Current.Dispatcher;
    private ProxyEngine? _engine;

    // Keyed by our model Id so response-completion can find and refresh the right row.
    private readonly Dictionary<long, SessionViewModel> _sessionLookup = new();

    public ObservableCollection<SessionViewModel> Sessions { get; } = new();

    [ObservableProperty]
    private bool _isCapturing;

    [ObservableProperty]
    private string _statusMessage = "Stopped";

    [ObservableProperty]
    private SessionViewModel? _selectedSession;

    [ObservableProperty]
    private bool _decryptHttps = true;

    [ObservableProperty]
    private int _port = 8877;

    [RelayCommand]
    private void StartCapture()
    {
        if (IsCapturing) return;

        try
        {
            _engine = new ProxyEngine(Port) { DecryptHttps = DecryptHttps };
            _engine.SessionStarted += OnSessionStarted;
            _engine.SessionCompleted += OnSessionCompleted;
            _engine.Start();

            IsCapturing = true;
            StatusMessage = $"Capturing on 127.0.0.1:{Port}"
                + (DecryptHttps ? " (HTTPS decryption on)" : " (HTTP only)");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to start: {ex.Message}";
            MessageBox.Show(
                $"Could not start the proxy. Make sure the app is running as Administrator.\n\n{ex.Message}",
                "NetSniffer", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void StopCapture()
    {
        if (!IsCapturing || _engine is null) return;

        _engine.SessionStarted -= OnSessionStarted;
        _engine.SessionCompleted -= OnSessionCompleted;
        _engine.Dispose();
        _engine = null;

        IsCapturing = false;
        StatusMessage = "Stopped";
    }

    [RelayCommand]
    private void ClearSessions()
    {
        Sessions.Clear();
        _sessionLookup.Clear();
    }

    private void OnSessionStarted(HttpSessionModel model)
    {
        _dispatcher.BeginInvoke(() =>
        {
            var vm = new SessionViewModel(model);
            _sessionLookup[model.Id] = vm;
            Sessions.Add(vm);
        });
    }

    private void OnSessionCompleted(HttpSessionModel model)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_sessionLookup.TryGetValue(model.Id, out var vm))
            {
                vm.Refresh();
            }
        });
    }
}
