using CommunityToolkit.Mvvm.ComponentModel;
using NetSniffer.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace NetSniffer.App.ViewModels;

/// <summary>
/// Observable wrapper around HttpSessionModel so the DataGrid updates live
/// as a request moves from "in flight" to "completed".
/// </summary>
public partial class SessionViewModel : ObservableObject
{
    public HttpSessionModel Model { get; }

    public long Id => Model.Id;
    public string Method => Model.Method;
    public string Url => Model.Url;
    public string Host => Model.Host;
    public bool IsHttps => Model.IsHttps;

    // Expose WebSocket messages for the UI
    public System.Collections.ObjectModel.ObservableCollection<NetSniffer.Core.Models.WebSocketMessageModel> Messages => Model.Messages;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedMessageText))]
    private NetSniffer.Core.Models.WebSocketMessageModel? _selectedMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedMessageText))]
    private bool _showHex;

    public string SelectedMessageText
    {
        get
        {
            if (SelectedMessage is null) return string.Empty;
            return ShowHex ? SelectedMessage.Hex : SelectedMessage.PrettyJson ?? SelectedMessage.Text ?? SelectedMessage.Hex;
        }
    }

    [ObservableProperty]
    private int _statusCode;

    [ObservableProperty]
    private string _statusText = "(pending)";

    [ObservableProperty]
    private string _contentType = string.Empty;

    [ObservableProperty]
    private long _responseSize;

    [ObservableProperty]
    private string _durationText = string.Empty;

    public SessionViewModel(HttpSessionModel model)
    {
        Model = model;
        Refresh();
    }

    /// <summary>Call after the underlying model is updated (e.g. on response completion).</summary>
    public void Refresh()
    {
        StatusCode = Model.StatusCode;
        StatusText = Model.IsInProgress ? "(pending)" : $"{Model.StatusCode} {Model.StatusDescription}";
        ContentType = Model.ContentType;
        ResponseSize = Model.ResponseSize;
        DurationText = Model.IsInProgress ? string.Empty : $"{Model.Duration.TotalMilliseconds:0} ms";
        // Notify SelectedMessageText may have changed if session updated
        OnPropertyChanged(nameof(SelectedMessageText));
    }
}
