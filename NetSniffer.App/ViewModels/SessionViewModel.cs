using CommunityToolkit.Mvvm.ComponentModel;
using NetSniffer.Core.Models;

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
    }
}
