using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CryptoRtd.Tests
{
    /// <summary>
    /// Minimal loopback HTTP server for deterministic async SymbolValidation tests.
    /// Handles each connection concurrently and supports delay/status/body knobs.
    /// </summary>
    public sealed class HttpTestServer : IDisposable
    {
        readonly TcpListener _listener;
        readonly CancellationTokenSource _cts = new CancellationTokenSource();
        readonly List<TcpClient> _clients = new List<TcpClient>();
        readonly object _clientsLock = new object();
        int _requests;
        int _active;
        int _maxActive;
        int _delayMs;
        int _statusCode = 200;
        volatile string _body = "{}";
        volatile string _retryAfter = string.Empty;

        public readonly string BaseUrl;

        public int Requests { get { return Volatile.Read(ref _requests); } }
        public int MaxActive { get { return Volatile.Read(ref _maxActive); } }
        public int DelayMs { get { return Volatile.Read(ref _delayMs); } set { Volatile.Write(ref _delayMs, value); } }
        public int StatusCode { get { return Volatile.Read(ref _statusCode); } set { Volatile.Write(ref _statusCode, value); } }
        public string Body { get { return _body; } set { _body = value ?? string.Empty; } }
        public string RetryAfter { get { return _retryAfter; } set { _retryAfter = value ?? string.Empty; } }

        public HttpTestServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = "http://127.0.0.1:" + port + "/ticker/price";
            var ignored = Task.Run(() => AcceptLoop());
        }

        async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { break; }
                lock (_clientsLock) _clients.Add(client);
                var ignored2 = Task.Run(() => HandleClient(client));
            }
        }

        async Task HandleClient(TcpClient client)
        {
            NetworkStream stream = null;
            try
            {
                stream = client.GetStream();
                using (var ms = new MemoryStream())
                {
                    var buf = new byte[1024];
                    while (ms.Length < 65536)
                    {
                        int n = await stream.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                        if (n <= 0) break;
                        ms.Write(buf, 0, n);
                        string text = Encoding.ASCII.GetString(ms.ToArray());
                        if (text.Contains("\r\n\r\n")) break;
                    }
                }
                Interlocked.Increment(ref _requests);
                int active = Interlocked.Increment(ref _active);
                while (true)
                {
                    int prev = Volatile.Read(ref _maxActive);
                    if (active <= prev || Interlocked.CompareExchange(ref _maxActive, active, prev) == prev) break;
                }
                int delay = DelayMs;
                if (delay > 0) await Task.Delay(delay).ConfigureAwait(false);
                int code = StatusCode;
                string reason = code >= 200 && code < 300 ? "OK" : (code == 400 ? "Bad Request" : "Error");
                string body = Body;
                byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
                string headers = "HTTP/1.1 " + code + " " + reason + "\r\n" +
                    "Content-Type: application/json\r\n" +
                    "Content-Length: " + bodyBytes.Length + "\r\n" +
                    (string.IsNullOrEmpty(RetryAfter) ? string.Empty : "Retry-After: " + RetryAfter + "\r\n") +
                    "Connection: close\r\n\r\n";
                byte[] hb = Encoding.ASCII.GetBytes(headers);
                try
                {
                    await stream.WriteAsync(hb, 0, hb.Length).ConfigureAwait(false);
                    await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
                catch { }
            }
            catch { }
            finally
            {
                Interlocked.Decrement(ref _active);
                try { if (stream != null) stream.Dispose(); } catch { }
                try { client.Close(); } catch { }
            }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            List<TcpClient> copy;
            lock (_clientsLock)
            {
                copy = new List<TcpClient>(_clients);
                _clients.Clear();
            }
            foreach (var c in copy)
            {
                try { c.Close(); } catch { }
            }
        }
    }
}
