using Titanium.Web.Proxy;

namespace NetSniffer.Core.Proxy;

/// <summary>
/// Wraps Titanium.Web.Proxy's built-in certificate manager to install/remove
/// the self-signed root CA that is required to decrypt HTTPS traffic.
/// Requires the process to run elevated (admin) to write to the Trusted Root store.
/// </summary>
public static class CertificateManager
{
    /// <summary>
    /// Ensures a root certificate exists and is trusted by Windows.
    /// Call this once before starting the proxy if HTTPS decryption is enabled.
    /// </summary>
    public static void EnsureRootCertificateInstalled(ProxyServer proxyServer)
    {
        proxyServer.CertificateManager.EnsureRootCertificate(
            userTrusted: true,
            machineTrusted: false);
    }

    public static void RemoveRootCertificate(ProxyServer proxyServer)
    {
        proxyServer.CertificateManager.RemoveTrustedRootCertificate();
    }
}
