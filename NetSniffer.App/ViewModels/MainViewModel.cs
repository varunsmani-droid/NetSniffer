using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetSniffer.Core.Models;
using NetSniffer.Core.Proxy;
using System.Diagnostics;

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
    private bool _includeWebSockets = true;

    [ObservableProperty]
    private bool _onlyWebSockets = false;

    [ObservableProperty]
    private string _urlFilter = string.Empty;


    [ObservableProperty]
    private int _port = 8877;

    [RelayCommand(CanExecute = nameof(CanStartCapture))]
    private void StartCapture()
    {
        if (IsCapturing) return;

        try
        {
            _engine = new ProxyEngine(Port) { DecryptHttps = DecryptHttps };
            _engine.SessionStarted += OnSessionStarted;
            _engine.SessionCompleted += OnSessionCompleted;
            _engine.WebSocketMessageReceived += OnWebSocketMessageReceived;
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

    private bool CanStartCapture() => !IsCapturing;

    [RelayCommand(CanExecute = nameof(CanStopCapture))]
    private void StopCapture()
    {
        if (!IsCapturing || _engine is null) return;

        _engine.SessionStarted -= OnSessionStarted;
        _engine.SessionCompleted -= OnSessionCompleted;
        _engine.WebSocketMessageReceived -= OnWebSocketMessageReceived;
        _engine.Dispose();
        _engine = null;

        IsCapturing = false;
        StatusMessage = "Stopped";
    }

    private bool CanStopCapture() => IsCapturing;

    partial void OnIsCapturingChanged(bool value)
    {
        // Notify generated RelayCommands that CanExecute may have changed.
        StartCaptureCommand.NotifyCanExecuteChanged();
        StopCaptureCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void ClearSessions()
    {
        Sessions.Clear();
        _sessionLookup.Clear();
    }

    [RelayCommand]
    private void OpenWebSocketLog()
    {
        try
        {
            var path = ProxyEngine.WebSocketLogPath;
            var psi = new ProcessStartInfo(path) { UseShellExecute = true };
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open websocket log: {ex.Message}", "NetSniffer", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnSessionStarted(HttpSessionModel model)
    {
        _dispatcher.BeginInvoke(() =>
        {
            // Detect WebSocket based on the opening handshake:
            // - Typical WebSocket upgrade is an HTTP GET with "Upgrade: websocket" and "Connection: Upgrade"
            // - Some implementations include a "Sec-WebSocket-Key" header
            var upgradeHeader = model.RequestHeaders.FirstOrDefault(h => string.Equals(h.Name, "Upgrade", StringComparison.OrdinalIgnoreCase))?.Value;
            var connectionHeader = model.RequestHeaders.FirstOrDefault(h => string.Equals(h.Name, "Connection", StringComparison.OrdinalIgnoreCase))?.Value;
            var hasSecKey = model.RequestHeaders.Any(h => string.Equals(h.Name, "Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase));

            var isWebSocket = (string.Equals(model.Method, "GET", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrEmpty(upgradeHeader)
                    && upgradeHeader.IndexOf("websocket", StringComparison.OrdinalIgnoreCase) >= 0
                    && !string.IsNullOrEmpty(connectionHeader)
                    && connectionHeader.IndexOf("upgrade", StringComparison.OrdinalIgnoreCase) >= 0)
                || hasSecKey;

            // If OnlyWebSockets is enabled, skip non-websocket sessions.
            if (OnlyWebSockets && !isWebSocket)
            {
                return;
            }

            // If OnlyWebSockets is not enabled but IncludeWebSockets is false, skip websockets.
            if (!OnlyWebSockets && !IncludeWebSockets && isWebSocket)
            {
                return; // skip adding websocket sessions when they are excluded
            }

            // Apply URL regex filter (if set). If the regex is invalid, skip filtering and set status.
            if (!string.IsNullOrWhiteSpace(UrlFilter))
            {
                try
                {
                    var regex = new System.Text.RegularExpressions.Regex(UrlFilter, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
                    if (string.IsNullOrEmpty(model.Url) || !regex.IsMatch(model.Url))
                    {
                        return; // skip sessions that don't match the regex
                    }
                }
                catch (System.ArgumentException)
                {
                    // Invalid regex; do not filter anything but surface a brief status message.
                    StatusMessage = "Invalid URL filter regex.";
                }
            }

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

    private void OnWebSocketMessageReceived(HttpSessionModel model, NetSniffer.Core.Models.WebSocketMessageModel msg)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_sessionLookup.TryGetValue(model.Id, out var vm))
            {
                vm.Model.Messages.Add(msg);
            }
        });
    }
}
