using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using CryptoExchange.Net.Interfaces;
using CryptoExchange.Net.Logging;
using SuperSocket.ClientEngine.Proxy;
using WebSocket4Net;

namespace CryptoExchange.Net.Implementation
{
    public class BaseSocket: IWebsocket
    {
        protected WebSocket socket;
        protected Log log;
        protected object socketLock = new object();
        protected volatile bool disposed;

        protected readonly List<Action<Exception>> errorhandlers = new List<Action<Exception>>();
        protected readonly List<Action> openhandlers = new List<Action>();
        protected readonly List<Action> closehandlers = new List<Action>();
        protected readonly List<Action<string>> messagehandlers = new List<Action<string>>();

        public bool IsClosed
        {
            get
            {
                var s = socket;
                return s == null || s.State == WebSocketState.Closed;
            }
        }
        public bool IsOpen
        {
            get
            {
                var s = socket;
                return s != null && s.State == WebSocketState.Open;
            }
        }

        public bool PingConnection
        {
            get => socket.EnableAutoSendPing;
            set => socket.EnableAutoSendPing = value;
        }

        public TimeSpan PingInterval
        {
            get => TimeSpan.FromSeconds(socket.AutoSendPingInterval);
            set => socket.AutoSendPingInterval = (int) Math.Round(value.TotalSeconds);
        }

        public BaseSocket(Log log, string url):this(log, url, new Dictionary<string, string>(), new Dictionary<string, string>())
        {
        }

        public BaseSocket(Log log, string url, IDictionary<string, string> cookies, IDictionary<string, string> headers)
        {
            this.log = log;
            socket = new WebSocket(url, cookies: cookies.ToList(), customHeaderItems: headers.ToList());
            socket.EnableAutoSendPing = true;
            socket.AutoSendPingInterval = 10;
            socket.Opened += (o, s) => Handle(openhandlers);
            socket.Closed += (o, s) => Handle(closehandlers);
            socket.Error += (o, s) => Handle(errorhandlers, s.Exception);
            socket.MessageReceived += (o, s) => Handle(messagehandlers, s.Message);
            socket.EnableAutoSendPing = true;
            socket.AutoSendPingInterval = 10;
        }

        public event Action OnClose
        {
            add => closehandlers.Add(value);
            remove => closehandlers.Remove(value);
        }
        public event Action<string> OnMessage
        {
            add => messagehandlers.Add(value);
            remove => messagehandlers.Remove(value);
        }
        public event Action<Exception> OnError
        {
            add => errorhandlers.Add(value);
            remove => errorhandlers.Remove(value);
        }
        public event Action OnOpen
        {
            add => openhandlers.Add(value);
            remove => openhandlers.Remove(value);
        }

        protected static void Handle(List<Action> handlers)
        {
            foreach (var handle in new List<Action>(handlers))
            {
                try { handle?.Invoke(); } catch { }
            }
        }

        protected void Handle<T>(List<Action<T>> handlers, T data)
        {
            foreach (var handle in new List<Action<T>>(handlers))
            {
                try { handle?.Invoke(data); } catch { }
            }
        }

        public async Task Close()
        {
            await Task.Run(() =>
            {
                WebSocket sock;
                lock (socketLock)
                {
                    if (disposed || socket == null || socket.State == WebSocketState.Closed)
                        return;
                    sock = socket;
                }
                log.Write(LogVerbosity.Debug, "Closing websocket");
                ManualResetEvent evnt = new ManualResetEvent(false);
                EventHandler handler = (o, a) =>
                {
                    try { evnt.Set(); } catch { }
                };
                try
                {
                    sock.Closed += handler;
                    sock.Close();
                    bool triggered = evnt.WaitOne(1500);
                    if (!triggered)
                        log.Write(LogVerbosity.Debug, "Websocket closed event did not trigger");
                    else
                        log.Write(LogVerbosity.Debug, "Websocket closed");
                }
                catch (Exception ex)
                {
                    log.Write(LogVerbosity.Debug, "Websocket close failed: " + ex.Message);
                }
                finally
                {
                    try { sock.Closed -= handler; } catch { }
                    try { evnt.Dispose(); } catch { }
                }
            }).ConfigureAwait(false);
        }

        public void Send(string data)
        {
            var s = socket;
            if (s != null) s.Send(data);
        }

        public async Task<bool> Connect()
        {
            return await Task.Run(() =>
            {
                WebSocket sock;
                lock (socketLock)
                {
                    if (disposed || socket == null)
                        return false;
                    sock = socket;
                }
                log.Write(LogVerbosity.Debug, "Connecting websocket");
                ManualResetEvent evnt = new ManualResetEvent(false);
                EventHandler handler = (o, a) =>
                {
                    try { evnt.Set(); } catch { }
                };
                try
                {
                    sock.Opened += handler;
                    sock.Closed += handler;
                    lock (socketLock)
                    {
                        if (disposed || !ReferenceEquals(socket, sock))
                            return false;
                    }
                    sock.Open();
                    int waited = 0;
                    bool signaled = false;
                    while (waited < 4000)
                    {
                        if (disposed || !ReferenceEquals(socket, sock))
                            break;
                        if (evnt.WaitOne(50))
                        {
                            signaled = true;
                            break;
                        }
                        waited += 50;
                    }
                    if (disposed || !ReferenceEquals(socket, sock))
                    {
                        log.Write(LogVerbosity.Debug, "Websocket connect aborted by dispose");
                        return false;
                    }
                    if (!signaled)
                    {
                        log.Write(LogVerbosity.Warning, "Websocket connection timed out after 4s");
                        try { sock.Close(); } catch { }
                        return false;
                    }
                    var connected = sock.State == WebSocketState.Open;
                    if (connected)
                        log.Write(LogVerbosity.Debug, "Websocket connected");
                    else
                        log.Write(LogVerbosity.Debug, "Websocket connection failed, state: " + sock.State);
                    return connected;
                }
                catch (Exception ex)
                {
                    if (!disposed)
                        log.Write(LogVerbosity.Warning, "Websocket connect failed: " + ex.Message);
                    return false;
                }
                finally
                {
                    try { sock.Opened -= handler; } catch { }
                    try { sock.Closed -= handler; } catch { }
                    try { evnt.Dispose(); } catch { }
                }
            }).ConfigureAwait(false);
        }

        public void SetEnabledSslProtocols(SslProtocols protocols)
        {
            socket.Security.EnabledSslProtocols = protocols;
        }

        public void SetProxy(string host, int port)
        {
            IPAddress address;
            socket.Proxy = IPAddress.TryParse(host, out address)
                ? new HttpConnectProxy(new IPEndPoint(address, port))
                : new HttpConnectProxy(new DnsEndPoint(host, port));
        }

        public void Dispose()
        {
            WebSocket sock = null;
            lock (socketLock)
            {
                if (disposed)
                    return;
                disposed = true;
                sock = socket;
                socket = null;

                errorhandlers.Clear();
                openhandlers.Clear();
                closehandlers.Clear();
                messagehandlers.Clear();
            }
            if (sock != null)
            {
                try
                {
                    log.Write(LogVerbosity.Debug, "Disposing websocket");
                    var disposeTask = Task.Run(() =>
                    {
                        try { sock.Dispose(); } catch { }
                    });
                    // Bounded wait: WebSocket4Net Dispose may block while connecting.
                    try { disposeTask.Wait(20); } catch { }
                }
                catch { }
            }
        }
    }
}
