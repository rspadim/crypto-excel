using System;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace CryptoRtdXll
{
    /// <summary>
    /// Optional TLS certificate validation bypass controlled exclusively by config.json
    /// ("allowInvalidTls": true). Disabled by default. Intended for trusted corporate
    /// networks/proxies with private CAs; never enables itself from environment variables.
    /// </summary>
    internal static class TlsPolicy
    {
        static readonly object Sync = new object();
        static bool _installed;
        static RemoteCertificateValidationCallback _previous;
        static readonly RemoteCertificateValidationCallback AcceptAnyCallback = AcceptAny;

        static bool AcceptAny(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors)
        {
            return true;
        }

        internal static bool AcceptsInvalidCertificates
        {
            get { lock (Sync) { return _installed; } }
        }

        internal static void Apply(bool allowInvalidTls)
        {
            lock (Sync)
            {
                try
                {
                    if (allowInvalidTls)
                    {
                        if (!_installed)
                        {
                            _previous = ServicePointManager.ServerCertificateValidationCallback;
                            ServicePointManager.ServerCertificateValidationCallback = AcceptAnyCallback;
                            _installed = true;
                        }
                    }
                    else if (_installed)
                    {
                        if (ReferenceEquals(ServicePointManager.ServerCertificateValidationCallback, AcceptAnyCallback))
                            ServicePointManager.ServerCertificateValidationCallback = _previous;
                        _installed = false;
                        _previous = null;
                    }
                }
                catch { }
            }
        }

        internal static void ApplyFromConfig()
        {
            try { Apply(CryptoConfig.Current.AllowInvalidTls); } catch { }
        }
    }
}
