using System.Collections.ObjectModel;

namespace NetSniffer.Core.Models;

/// <summary>
/// Represents a single captured HTTP/HTTPS request-response exchange.
/// This is the central data model shown in the session grid and detail panes.
/// </summary>
public class HttpSessionModel
{
    public long Id { get; init; }

    public DateTime StartTime { get; init; } = DateTime.Now;

    public string Method { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    public string Host { get; set; } = string.Empty;

    public bool IsHttps { get; set; }

    public int StatusCode { get; set; }

    public string StatusDescription { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;

    public long RequestSize { get; set; }

    public long ResponseSize { get; set; }

    public TimeSpan Duration { get; set; }

    public ObservableCollection<HeaderModel> RequestHeaders { get; } = new();

    public ObservableCollection<HeaderModel> ResponseHeaders { get; } = new();

    public string? RequestBody { get; set; }

    public string? ResponseBody { get; set; }

    // WebSocket messages associated with this session (if any)
    public ObservableCollection<WebSocketMessageModel> Messages { get; } = new();

    /// <summary>True while the response has not yet completed.</summary>
    public bool IsInProgress { get; set; } = true;

    public string? Error { get; set; }

    public string ProcessName { get; set; } = string.Empty;
}
