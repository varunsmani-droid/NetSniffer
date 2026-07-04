using System.Text;
using Titanium.Web.Proxy;
using Titanium.Web.Proxy.EventArguments;
using Titanium.Web.Proxy.Models;
using NetSniffer.Core.Models;
using System.Linq.Expressions;
using System.IO;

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

        // Try to subscribe to any websocket-related events exposed by Titanium.Web.Proxy using reflection.
        // Different versions of the proxy expose differently-named events; attempt to attach to those
        // that use the EventHandler<T> pattern and which include a SessionEventArgs reference so
        // we can correlate frames to the active session model.
        try
        {
            var serverType = _server.GetType();
            var events = serverType.GetEvents();
            var handlerMethod = typeof(ProxyEngine).GetMethod(nameof(OnProxyWebSocketEvent), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            foreach (var ev in events)
            {
                var name = ev.Name ?? string.Empty;
                if (!name.Contains("WebSocket", StringComparison.OrdinalIgnoreCase) && !name.Contains("Websocket", StringComparison.OrdinalIgnoreCase)) continue;

                var handlerType = ev.EventHandlerType;
                if (handlerType is null) continue;

                if (handlerMethod is null) continue;
                try
                {
                    Delegate? del = null;

                    // First try a simple CreateDelegate (works when signatures match)
                    try { del = Delegate.CreateDelegate(handlerType, this, handlerMethod); }
                    catch { del = null; }

                    // If that failed, build a compatible delegate dynamically using Expression trees
                    if (del == null)
                    {
                        var invoke = handlerType.GetMethod("Invoke");
                        if (invoke != null)
                        {
                            var parms = invoke.GetParameters();
                            var exprParams = parms.Select(p => Expression.Parameter(p.ParameterType, p.Name)).ToArray();

                            // sender parameter -> pass as object
                            Expression senderExpr = exprParams.Length > 0 ? Expression.Convert(exprParams[0], typeof(object)) : Expression.Constant(null, typeof(object));
                            // args parameter -> pass as EventArgs (or null)
                            Expression argsExpr = exprParams.Length > 1 ? Expression.Convert(exprParams[1], typeof(EventArgs)) : Expression.Constant(null, typeof(EventArgs));

                            var target = Expression.Constant(this);
                            var body = Expression.Call(target, handlerMethod, senderExpr, argsExpr);
                            var lambda = Expression.Lambda(handlerType, body, exprParams);
                            del = lambda.Compile();
                        }
                    }

                    if (del != null)
                    {
                        ev.AddEventHandler(_server, del);
                        Log($"Attached to proxy event '{ev.Name}' using handler type {handlerType.FullName}");
                    }
                    else
                    {
                        Log($"Failed to create delegate for proxy event '{ev.Name}' (handlerType={handlerType.FullName})");
                    }
                }
                catch (Exception ex)
                {
                    Log($"Failed to attach to proxy event '{ev.Name}': {ex.Message}");
                }
            }
        }
        catch
        {
            // best-effort subscription - swallow errors so proxy still starts
            Log("Exception while attempting to attach websocket events (reflection)");
        }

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

    // Reflection-attached handler for any websocket-style events from the proxy server.
    // Signature matches EventHandler<TEventArgs> where TEventArgs : EventArgs
    private void OnProxyWebSocketEvent(object? sender, EventArgs e)
    {
        try
        {
            if (e == null) return;

            var evtType = e.GetType();
            Log($"WebSocket event received: {evtType.FullName}");

            // Try to find a SessionEventArgs property on the event args so we can correlate to our model
            var sessionProp = evtType.GetProperties().FirstOrDefault(p => typeof(SessionEventArgs).IsAssignableFrom(p.PropertyType));
            if (sessionProp == null)
            {
                Log($"No SessionEventArgs property found on event args type {evtType.FullName}");
                return;
            }

            var sessionObj = sessionProp.GetValue(e) as SessionEventArgs;
            if (sessionObj == null)
            {
                Log($"SessionEventArgs property value null for event args type {evtType.FullName}");
                return;
            }

            if (!_activeSessions.TryGetValue(sessionObj, out var model))
            {
                Log($"No active HttpSessionModel found for session event (session id unknown)");
                return;
            }

            // Try to extract a payload (byte[] / ArraySegment<byte> / ReadOnlyMemory<byte> / ReadOnlySequence<byte>)
            byte[]? payload = null;
            var candidateNames = new[] { "Payload", "Data", "Frame", "Buffer", "RawData" };
            foreach (var name in candidateNames)
            {
                var p = evtType.GetProperty(name);
                if (p == null) continue;
                var val = p.GetValue(e);
                if (val == null) continue;
                payload = ConvertToByteArray(val);
                if (payload != null)
                {
                    Log($"Extracted payload from property '{name}' length={payload.Length}");
                    break;
                }
            }

            // If no payload, nothing to do
            if (payload == null || payload.Length == 0)
            {
                Log($"No payload found for event args type {evtType.FullName}");
                return;
            }

            // Attempt to detect direction
            string direction = "in";
            var dirProp = evtType.GetProperties().FirstOrDefault(p => p.Name.IndexOf("Client", StringComparison.OrdinalIgnoreCase) >= 0 || p.Name.IndexOf("FromClient", StringComparison.OrdinalIgnoreCase) >= 0 || p.Name.IndexOf("IsClientToServer", StringComparison.OrdinalIgnoreCase) >= 0);
            if (dirProp != null)
            {
                var dirVal = dirProp.GetValue(e);
                if (dirVal is bool b) direction = b ? "in" : "out";
                else if (dirVal is string s) direction = s;
            }

            var msg = new WebSocketMessageModel
            {
                Id = Interlocked.Increment(ref _nextWebSocketMessageId),
                Time = DateTime.Now,
                Direction = direction,
                IsBinary = true,
                Payload = payload
            };

            Log($"Raising WebSocketMessageReceived for session id {model.Id}, msg id {msg.Id}, len={payload.Length}");
            WebSocketMessageReceived?.Invoke(model, msg);
        }
        catch (Exception ex)
        {
            Log($"Exception in OnProxyWebSocketEvent: {ex.Message}");
        }
    }

    private static byte[]? ConvertToByteArray(object val)
    {
        if (val is byte[] a) return a;
        // ArraySegment<byte>
        var type = val.GetType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ArraySegment<>))
        {
            try
            {
                var arrProp = type.GetProperty("Array");
                var offProp = type.GetProperty("Offset");
                var countProp = type.GetProperty("Count");
                if (arrProp != null && offProp != null && countProp != null)
                {
                    var arr = arrProp.GetValue(val) as byte[];
                    var off = (int)(offProp.GetValue(val) ?? 0);
                    var count = (int)(countProp.GetValue(val) ?? 0);
                    if (arr != null) { var r = new byte[count]; Array.Copy(arr, off, r, 0, count); return r; }
                }
            }
            catch { }
        }

        // ReadOnlyMemory<byte>
        var romType = typeof(ReadOnlyMemory<byte>);
        if (romType.IsAssignableFrom(type))
        {
            try
            {
                var mi = type.GetMethod("ToArray");
                if (mi != null) return mi.Invoke(val, Array.Empty<object>()) as byte[];
            }
            catch { }
        }

        // System.Buffers.ReadOnlySequence<byte>
        if (type.FullName?.StartsWith("System.Buffers.ReadOnlySequence") == true)
        {
            try
            {
                var mi = type.GetMethod("ToArray");
                if (mi != null) return mi.Invoke(val, Array.Empty<object>()) as byte[];
            }
            catch { }
        }

        return null;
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
