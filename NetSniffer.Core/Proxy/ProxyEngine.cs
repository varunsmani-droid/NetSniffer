using System.Text;
using Titanium.Web.Proxy;
using Titanium.Web.Proxy.EventArguments;
using Titanium.Web.Proxy.Models;
using Titanium.Web.Proxy.StreamExtended.Network;
using NetSniffer.Core.Models;
using System.IO;
using System.Threading;

namespace NetSniffer.Core.Proxy;

/// <summary>
/// The heart of the app: a local MITM proxy server that captures every
/// HTTP/HTTPS request and response and raises strongly-typed events so the
/// UI layer never has to touch Titanium.Web.Proxy directly.
/// </summary>
public class ProxyEngine : IDisposable
{
    private readonly ProxyServer _server = new();
    private readonly ExplicitProxyEndPoint _endPoint;
    private long _nextId = 1;
    private long _nextWebSocketMessageId = 1;

    /// <summary>Raised when a new request starts (session appears in the grid).</summary>
    public event Action<HttpSessionModel>? SessionStarted;

    /// <summary>Raised when the response completes (grid row updates).</summary>
    public event Action<HttpSessionModel>? SessionCompleted;

    /// <summary>Raised when a websocket message/frame is observed for a session.</summary>
    public event Action<HttpSessionModel, WebSocketMessageModel>? WebSocketMessageReceived;

    // Map the Titanium session event args instance to our model so request and
    // response callbacks can be correlated and update the same row.
    private readonly Dictionary<SessionEventArgs, HttpSessionModel> _activeSessions = new();

    public bool DecryptHttps { get; set; } = true;

    public ProxyEngine(int port = 8877)
    {
        _endPoint = new ExplicitProxyEndPoint(System.Net.IPAddress.Any, port, decryptSsl: true);
    }

    public void Start()
    {
        _server.CertificateManager.CreateRootCertificate();

        if (DecryptHttps)
        {
            CertificateManager.EnsureRootCertificateInstalled(_server);
        }

        _server.AddEndPoint(_endPoint);

        _server.BeforeRequest += OnBeforeRequest;
        _server.BeforeResponse += OnBeforeResponse;
        _server.ServerCertificateValidationCallback += OnCertValidation;

        _server.Start();

        // Route system proxy settings (WinINET) to us so browsers pick this up automatically.
        _server.SetAsSystemHttpProxy(_endPoint);
        if (DecryptHttps)
        {
            _server.SetAsSystemHttpsProxy(_endPoint);
        }
    }

    public void Stop()
    {
        _server.BeforeRequest -= OnBeforeRequest;
        _server.BeforeResponse -= OnBeforeResponse;
        _server.ServerCertificateValidationCallback -= OnCertValidation;

        _server.DisableAllSystemProxies();
        _server.Stop();
    }

    private Task OnCertValidation(object sender, CertificateValidationEventArgs e)
    {
        // Accept upstream server certs so we can act as MITM.
        // In a production tool you'd surface untrusted-cert warnings instead of blind accept.
        e.IsValid = true;
        return Task.CompletedTask;
    }

    private async Task OnBeforeRequest(object sender, SessionEventArgs e)
    {
        var model = new HttpSessionModel
        {
            Id = _nextId++,
            Method = e.HttpClient.Request.Method,
            Url = e.HttpClient.Request.Url,
            Host = e.HttpClient.Request.RequestUri.Host,
            IsHttps = e.HttpClient.Request.IsHttps,
        };

        foreach (var header in e.HttpClient.Request.Headers)
        {
            model.RequestHeaders.Add(new HeaderModel(header.Name, header.Value));
        }

        if (e.HttpClient.Request.HasBody)
        {
            try
            {
                var body = await e.GetRequestBodyAsString();
                model.RequestBody = body;
                model.RequestSize = Encoding.UTF8.GetByteCount(body);
            }
            catch
            {
                model.RequestBody = "<binary or unreadable body>";
            }
        }

        // Titanium.Web.Proxy updated; use the session's Id from the event args
        // to correlate request/response instead of Request.RequestId.
        // Use the HttpClient's Id to identify the session. This matches Titanium.Web.Proxy
        // where the client/request identifier is available on the HttpClient instance.
        _activeSessions[e] = model;
        SessionStarted?.Invoke(model);

        // WebSocket connections never get a "normal" response body - once the 101 handshake
        // completes, all further traffic on the connection is raw WS frames delivered via
        // SessionEventArgs.DataSent / DataReceived. Hook those now so we capture every frame
        // for the lifetime of the connection.
        if (e.HttpClient.Request.UpgradeToWebSocket)
        {
            AttachWebSocketCapture(e, model);
        }
    }

    // Wires up raw-frame capture for a WebSocket session using Titanium's actual API:
    // DataSent/DataReceived expose the raw bytes on the wire, and the session's own
    // WebSocketDecoderSend/WebSocketDecoderReceive turn those bytes into WebSocketFrame
    // objects (handling masking, fragmentation, and frame boundaries for us).
    private void AttachWebSocketCapture(SessionEventArgs e, HttpSessionModel model)
    {
        Log($"WebSocket upgrade detected for {model.Host}{model.Url} (session {model.Id}) - attaching frame capture");

        e.DataSent += (_, args) => OnWebSocketData(model, e.WebSocketDecoderSend, args, "out");
        e.DataReceived += (_, args) => OnWebSocketData(model, e.WebSocketDecoderReceive, args, "in");
    }

    private void OnWebSocketData(HttpSessionModel model, WebSocketDecoder decoder, DataEventArgs args, string direction)
    {
        try
        {
            foreach (var frame in decoder.Decode(args.Buffer, args.Offset, args.Count))
            {
                // Ping/Pong/Continuation frames carry no user data worth surfacing in the UI;
                // Close frames are useful to show so the user can see the connection end.
                if (frame.OpCode is WebsocketOpCode.Ping or WebsocketOpCode.Pong or WebsocketOpCode.Continuation)
                {
                    continue;
                }

                var isBinary = frame.OpCode == WebsocketOpCode.Binary;
                var payload = frame.Data.ToArray();

                var msg = new WebSocketMessageModel
                {
                    Id = Interlocked.Increment(ref _nextWebSocketMessageId),
                    Time = DateTime.Now,
                    Direction = direction,
                    IsBinary = isBinary,
                    Payload = payload
                };

                if (!isBinary)
                {
                    TryExtractChannelAndEvent(msg);
                }

                Log($"WS frame captured: session={model.Id} dir={direction} opcode={frame.OpCode} len={payload.Length}");
                WebSocketMessageReceived?.Invoke(model, msg);
            }
        }
        catch (Exception ex)
        {
            Log($"Exception decoding WebSocket frame for session {model.Id}: {ex.Message}");
        }
    }

    // Best-effort extraction of a "channel"/"event" style field for common WS protocols
    // (e.g. socket.io / centrifugo-style JSON payloads like {"push":{"channel":"...", ...}}),
    // purely to make the message list easier to scan - falls back to raw text if not JSON.
    private static void TryExtractChannelAndEvent(WebSocketMessageModel msg)
    {
        var text = msg.Text;
        if (string.IsNullOrWhiteSpace(text)) return;

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            var root = doc.RootElement;

            if (root.TryGetProperty("push", out var push) && push.TryGetProperty("channel", out var ch))
            {
                msg.Channel = ch.GetString() ?? string.Empty;
                if (push.TryGetProperty("pub", out var pub) && pub.TryGetProperty("data", out var data) &&
                    data.TryGetProperty("eventType", out var evt))
                {
                    msg.EventType = evt.GetString() ?? string.Empty;
                }
            }
            else if (root.TryGetProperty("channel", out var chDirect))
            {
                msg.Channel = chDirect.GetString() ?? string.Empty;
            }
        }
        catch
        {
            // Not JSON (or not a shape we recognize) - leave Channel/EventType empty,
            // Summary will fall back to showing the raw text.
        }
    }

    private async Task OnBeforeResponse(object sender, SessionEventArgs e)
    {
        if (!_activeSessions.TryGetValue(e, out var model))
        {
            return;
        }

        model.StatusCode = e.HttpClient.Response.StatusCode;
        model.StatusDescription = e.HttpClient.Response.StatusDescription;
        model.ContentType = e.HttpClient.Response.ContentType ?? string.Empty;
        model.Duration = DateTime.Now - model.StartTime;
        model.IsInProgress = false;

        foreach (var header in e.HttpClient.Response.Headers)
        {
            model.ResponseHeaders.Add(new HeaderModel(header.Name, header.Value));
        }

        if (e.HttpClient.Response.HasBody)
        {
            try
            {
                var body = await e.GetResponseBodyAsString();
                model.ResponseBody = body;
                model.ResponseSize = Encoding.UTF8.GetByteCount(body);
            }
            catch
            {
                model.ResponseBody = "<binary or unreadable body>";
            }
        }

        _activeSessions.Remove(e);
        SessionCompleted?.Invoke(model);
    }

    private static readonly string _logPath = Path.Combine(Path.GetTempPath(), "NetSniffer_ws.log");
    public static string WebSocketLogPath => _logPath;

    private static void Log(string message)
    {
        try
        {
            var line = $"[{DateTime.Now:O}] {message}\r\n";
            File.AppendAllText(_logPath, line);
        }
        catch { }
    }

    public void Dispose()
    {
        try { Stop(); } catch { /* already stopped */ }
        _server.Dispose();
    }
}
