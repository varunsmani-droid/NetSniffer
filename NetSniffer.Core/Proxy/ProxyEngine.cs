using System.Text;
using Titanium.Web.Proxy;
using Titanium.Web.Proxy.EventArguments;
using Titanium.Web.Proxy.Models;
using NetSniffer.Core.Models;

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

    /// <summary>Raised when a new request starts (session appears in the grid).</summary>
    public event Action<HttpSessionModel>? SessionStarted;

    /// <summary>Raised when the response completes (grid row updates).</summary>
    public event Action<HttpSessionModel>? SessionCompleted;

    // Titanium session id -> our model, so request and response callbacks
    // can be correlated and update the same row.
    private readonly Dictionary<Guid, HttpSessionModel> _activeSessions = new();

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

        _activeSessions[e.HttpClient.Request.RequestId] = model;
        SessionStarted?.Invoke(model);
    }

    private async Task OnBeforeResponse(object sender, SessionEventArgs e)
    {
        if (!_activeSessions.TryGetValue(e.HttpClient.Request.RequestId, out var model))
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

        _activeSessions.Remove(e.HttpClient.Request.RequestId);
        SessionCompleted?.Invoke(model);
    }

    public void Dispose()
    {
        try { Stop(); } catch { /* already stopped */ }
        _server.Dispose();
    }
}
