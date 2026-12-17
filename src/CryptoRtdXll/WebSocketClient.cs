using Newtonsoft.Json.Linq;
using NLog;
using CryptoRtdXll;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CryptoRtd
{
    public class WebSocketMessageEventArgs : EventArgs
    {
        public WebSocketMessageEventArgs(JToken message)
        {
            this.Message = message;
        }

        public JToken Message { get; private set; }
    }

    public class WebSocketClosedEventArgs : EventArgs
    {
        public WebSocketClosedEventArgs(WebSocketCloseStatus? status, string description)
        {
            this.Status = status;
            this.Description = description ?? string.Empty;
        }

        public WebSocketCloseStatus? Status { get; private set; }
        public string Description { get; private set; }
    }

    public abstract class WebSocketClientBase
    {
        protected static readonly ILogger Log = RtdLog.For("WebSocket");
        const int MaxMessageBytes = 4 * 1024 * 1024;
        const int ReceiveBufferBytes = 64 * 1024;
        internal static int ConnectTimeoutMs = 5000;
        internal static int DisconnectJoinTimeoutMs = 800;

        readonly object _stateLock = new object();
        readonly object _randomLock = new object();
        readonly Random _random = new Random(Guid.NewGuid().GetHashCode());
        readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        protected readonly Uri _endpoint;
        protected ClientWebSocket _socket;
        protected CancellationTokenSource _cancellationTokenSource;
        Thread _receiveThread;
        volatile bool _running;
        volatile bool _closed;
        int _session;

        protected WebSocketClientBase(Uri endpoint)
        {
            _endpoint = endpoint;
        }

        public bool IsRunning { get { return _running; } }

        public bool IsConnected
        {
            get
            {
                lock (_stateLock)
                {
                    return _running && _socket != null && _socket.State == WebSocketState.Open;
                }
            }
        }

        /// <summary>
        /// Starts the receive loop in a background thread and returns immediately.
        /// Idempotent while the thread is alive. Safe to call again after Disconnect().
        /// </summary>
        public void Start()
        {
            lock (_stateLock)
            {
                if (_closed)
                    return;
                if (_running && _receiveThread != null && _receiveThread.IsAlive)
                    return;
                if (_receiveThread == null || !_receiveThread.IsAlive)
                {
                    try { _cancellationTokenSource?.Dispose(); } catch { }
                    try { _socket?.Dispose(); } catch { }
                }
                var cts = new CancellationTokenSource();
                _cancellationTokenSource = cts;
                _socket = new ClientWebSocket();
                _running = true;
                int session = ++_session;
                var thread = new Thread(() => RunSession(session, cts));
                _receiveThread = thread;
                thread.IsBackground = true;
                thread.Start();
            }
        }

        bool IsSessionActive(int session)
        {
            return _running && Volatile.Read(ref _session) == session;
        }

        int NextBackoffMilliseconds()
        {
            lock (_randomLock)
            {
                return 2000 * _random.Next(1, 5);
            }
        }

        static void ObserveAbandoned(Task task)
        {
            if (task == null || task.IsCompleted) return;
            task.ContinueWith(t => { var ignored = t.Exception; },
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        void RunSession(int session, CancellationTokenSource cts)
        {
            var token = cts.Token;
            while (!token.IsCancellationRequested && IsSessionActive(session))
            {
                Task loopTask = null;
                try
                {
                    loopTask = ReceiveLoop(session, cts);
                    loopTask.Wait(token);
                }
                catch (OperationCanceledException)
                {
                    ObserveAbandoned(loopTask);
                    Log.Info("WebSocket receive loop canceled endpoint={0}", _endpoint);
                    break;
                }
                catch (AggregateException ae)
                {
                    if (token.IsCancellationRequested || !IsSessionActive(session) ||
                        ae.InnerExceptions.All(e => e is OperationCanceledException || e is ObjectDisposedException))
                    {
                        ObserveAbandoned(loopTask);
                        Log.Info("WebSocket receive loop canceled endpoint={0}", _endpoint);
                        break;
                    }
                    int delayMs = NextBackoffMilliseconds();
                    if (LogThrottle.Allow("ws-receive-failed", 60000))
                        Log.Warn("WebSocket receive loop failed endpoint={0}: {1}; retrying in {2}ms",
                            _endpoint, RtdLog.ErrorText(ae), delayMs);
                    if (token.WaitHandle.WaitOne(delayMs))
                        break;
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    if (!IsSessionActive(session) || token.IsCancellationRequested)
                        break;
                    int delayMs = NextBackoffMilliseconds();
                    if (token.WaitHandle.WaitOne(delayMs))
                        break;
                    continue;
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested || !IsSessionActive(session))
                    {
                        Log.Info("WebSocket receive loop stopped endpoint={0}", _endpoint);
                        break;
                    }
                    int delayMs = NextBackoffMilliseconds();
                    if (LogThrottle.Allow("ws-receive-failed", 60000))
                        Log.Warn("WebSocket receive loop failed endpoint={0}: {1}; retrying in {2}ms",
                            _endpoint, RtdLog.SanitizeOneLine(ex.GetType().Name + ": " + ex.Message, 300), delayMs);
                    if (token.WaitHandle.WaitOne(delayMs))
                        break;
                    continue;
                }

                // Normal close from remote: retry with backoff instead of tight loop.
                if (!token.IsCancellationRequested && IsSessionActive(session))
                {
                    int delayMs = NextBackoffMilliseconds();
                    Log.Info("WebSocket closed endpoint={0}; reconnecting in {1}ms", _endpoint, delayMs);
                    if (token.WaitHandle.WaitOne(delayMs))
                        break;
                }
            }
            Log.Info("WebSocket session ended endpoint={0}", _endpoint);
        }

        async Task ReceiveLoop(int session, CancellationTokenSource cts)
        {
            var token = cts.Token;
            while (!token.IsCancellationRequested && IsSessionActive(session))
            {
                try
                {
                    await EnsureConnection(session, token).ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested || !IsSessionActive(session))
                        throw new OperationCanceledException(token);
                    int delayMs = NextBackoffMilliseconds();
                    if (LogThrottle.Allow("ws-connect-failed", 60000))
                        Log.Warn("WebSocket connection failed endpoint={0}: {1}; retrying in {2}ms",
                            _endpoint, RtdLog.SanitizeOneLine(ex.GetType().Name + ": " + ex.Message, 300), delayMs);
                    if (token.WaitHandle.WaitOne(delayMs))
                        throw new OperationCanceledException(token);
                }
            }
            if (!IsSessionActive(session) || token.IsCancellationRequested)
                throw new OperationCanceledException(token);

            ClientWebSocket socket;
            lock (_stateLock)
            {
                socket = _socket;
            }
            if (socket == null)
                throw new OperationCanceledException(token);

            using (var memStream = new MemoryStream(1024 * 100))
            {
                var buffer = new ArraySegment<byte>(new byte[ReceiveBufferBytes]);

                while (socket.State == WebSocketState.Open && !token.IsCancellationRequested && IsSessionActive(session))
                {
                    var result = await socket.ReceiveAsync(buffer, token).ConfigureAwait(false);

                    if (result.MessageType == WebSocketMessageType.Close || result.CloseStatus.HasValue)
                    {
                        Log.Info("WebSocket closed by remote endpoint={0} status={1} description={2}",
                            _endpoint, result.CloseStatus.HasValue ? result.CloseStatus.Value.ToString() : "<none>",
                            RtdLog.SanitizeOneLine(result.CloseStatusDescription ?? string.Empty, 200));
                        if (IsSessionActive(session) && !token.IsCancellationRequested)
                            FireRemoteClosed(result.CloseStatus, result.CloseStatusDescription);
                        break;
                    }

                    if (memStream.Length + result.Count > MaxMessageBytes)
                        throw new InvalidOperationException("WebSocket message exceeded max size " + MaxMessageBytes + " bytes");

                    memStream.Write(buffer.Array, buffer.Offset, result.Count);
                    if (result.EndOfMessage)
                    {
                        var bytes = memStream.ToArray();
                        memStream.SetLength(0);
                        var str = Encoding.UTF8.GetString(bytes);
                        if (IsSessionActive(session) && !token.IsCancellationRequested)
                            OnMessage(str);
                    }
                }
            }
        }

        protected virtual async Task EnsureConnection(int session, CancellationToken token)
        {
            Log.Info("WebSocket connecting endpoint={0}", _endpoint);
            ClientWebSocket oldSocket;
            lock (_stateLock)
            {
                oldSocket = _socket;
            }
            if (oldSocket != null)
            {
                try { oldSocket.Dispose(); } catch { }
            }
            var socket = new ClientWebSocket();
            lock (_stateLock)
            {
                if (!IsSessionActive(session))
                {
                    socket.Dispose();
                    throw new OperationCanceledException(token);
                }
                _socket = socket;
            }
            CancellationTokenSource connectCts = null;
            try
            {
                CancellationToken connectToken = token;
                if (ConnectTimeoutMs > 0)
                {
                    connectCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    connectCts.CancelAfter(ConnectTimeoutMs);
                    connectToken = connectCts.Token;
                }
                await socket.ConnectAsync(_endpoint, connectToken).ConfigureAwait(false);
            }
            catch
            {
                bool timedOut = connectCts != null && connectCts.IsCancellationRequested && !token.IsCancellationRequested;
                try { socket.Dispose(); } catch { }
                if (timedOut)
                    throw new TimeoutException("WebSocket connect timed out after " + ConnectTimeoutMs + "ms");
                throw;
            }
            finally
            {
                if (connectCts != null)
                {
                    try { connectCts.Dispose(); } catch { }
                }
            }
            if (!IsSessionActive(session) || token.IsCancellationRequested)
            {
                try { socket.Abort(); } catch { }
                throw new OperationCanceledException(token);
            }
            Log.Info("WebSocket connected endpoint={0}", _endpoint);
            await ResubscribeInstruments().ConfigureAwait(false);
            Log.Info("WebSocket resubscribed endpoint={0}", _endpoint);
            FireSocketReconnected();
        }

        protected abstract Task ResubscribeInstruments();

        /// <summary>Permanently closes this client; Start() becomes a no-op afterwards.</summary>
        public void ClosePermanently()
        {
            _closed = true;
            Disconnect();
        }

        public void Disconnect()
        {
            Log.Info("WebSocket disconnecting endpoint={0}", _endpoint);
            CancellationTokenSource cts;
            ClientWebSocket socket;
            Thread thread;
            lock (_stateLock)
            {
                _running = false;
                cts = _cancellationTokenSource;
                socket = _socket;
                thread = _receiveThread;
            }
            try { cts?.Cancel(); } catch { }
            try { socket?.Abort(); } catch { }
            try { socket?.Dispose(); } catch { }
            if (thread != null && thread != Thread.CurrentThread)
            {
                int joinMs = Math.Max(50, DisconnectJoinTimeoutMs);
                if (!thread.Join(joinMs))
                {
                    if (LogThrottle.Allow("ws-disconnect-join", 60000))
                        Log.Warn("WebSocket receive thread did not stop within {0}ms endpoint={1}", joinMs, _endpoint);
                }
            }
            lock (_stateLock)
            {
                if (ReferenceEquals(_receiveThread, thread) && (thread == null || !thread.IsAlive))
                    _receiveThread = null;
                if (ReferenceEquals(_socket, socket))
                    _socket = null;
                if (ReferenceEquals(_cancellationTokenSource, cts) && (thread == null || !thread.IsAlive))
                    _cancellationTokenSource = null;
            }
            if (thread == null || !thread.IsAlive)
            {
                try { cts?.Dispose(); } catch { }
            }
        }

        public event EventHandler<WebSocketMessageEventArgs> MessageReceived;
        public event EventHandler<WebSocketClosedEventArgs> RemoteClosed;
        public event EventHandler SocketReconnected;

        protected void FireRemoteClosed(WebSocketCloseStatus? status, string description)
        {
            if (!_running) return;
            EventHandler<WebSocketClosedEventArgs> h = this.RemoteClosed;
            if (h == null) return;
            var args = new WebSocketClosedEventArgs(status, description);
            foreach (EventHandler<WebSocketClosedEventArgs> d in h.GetInvocationList())
            {
                try { d.Invoke(this, args); }
                catch (Exception ex) { Log.Warn(ex, "WebSocket remote-close handler failed endpoint={0}", _endpoint); }
            }
        }

        protected void FireMessageReceived(WebSocketMessageEventArgs e)
        {
            if (!_running) return;
            EventHandler<WebSocketMessageEventArgs> h = this.MessageReceived;
            if (h != null)
            {
                foreach (EventHandler<WebSocketMessageEventArgs> d in h.GetInvocationList())
                {
                    try { d.Invoke(this, e); }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "WebSocket message handler failed endpoint={0}", _endpoint);
                    }
                }
            }
        }

        protected void FireSocketReconnected()
        {
            if (!_running) return;
            EventHandler h = this.SocketReconnected;
            if (h != null)
            {
                foreach (EventHandler d in h.GetInvocationList())
                {
                    try { d.Invoke(this, EventArgs.Empty); }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "WebSocket reconnect handler failed endpoint={0}", _endpoint);
                    }
                }
            }
        }

        protected virtual void OnMessage(string message)
        {
            if (!String.IsNullOrWhiteSpace(message))
            {
                JToken o = null;
                try
                {
                    o = JToken.Parse(message);
                }
                catch (Exception ex)
                {
                    if (LogThrottle.Allow("ws-parse-failed", 60000))
                        Log.Warn(ex, "Failed to parse WebSocket message endpoint={0} length={1} preview={2}",
                            _endpoint, message.Length, RtdLog.Truncate(RtdLog.SanitizeOneLine(message, 300), 300));
                }

                if (o != null)
                {
                    FireMessageReceived(new WebSocketMessageEventArgs(o));
                }
            }
        }

        protected static Task SendStringAsync(
            WebSocket socket,
            string message,
            CancellationToken token)
        {
            byte[] sendBytes = Encoding.UTF8.GetBytes(message);
            var sendBuffer = new ArraySegment<byte>(sendBytes);
            return socket.SendAsync(
                sendBuffer,
                WebSocketMessageType.Text,
                endOfMessage: true,
                cancellationToken: token);
        }

        protected static Task SendStringAsync(
            WebSocket socket,
            string message)
        {
            return SendStringAsync(socket, message, CancellationToken.None);
        }

        public Task SendStringAsync(string message)
        {
            return SendStringAsync(message, CancellationToken.None);
        }

        public async Task SendStringAsync(string message, CancellationToken cancellationToken)
        {
            ClientWebSocket socket;
            CancellationToken sessionToken;
            lock (_stateLock)
            {
                socket = _socket;
                sessionToken = _cancellationTokenSource != null ? _cancellationTokenSource.Token : CancellationToken.None;
            }
            if (socket == null || socket.State != WebSocketState.Open)
                throw new InvalidOperationException("WebSocket is not connected");
            CancellationTokenSource linked = null;
            CancellationToken token;
            if (cancellationToken.CanBeCanceled && sessionToken.CanBeCanceled)
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(sessionToken, cancellationToken);
                token = linked.Token;
            }
            else
            {
                token = cancellationToken.CanBeCanceled ? cancellationToken : sessionToken;
            }
            bool acquired = false;
            try
            {
                await _sendLock.WaitAsync(token).ConfigureAwait(false);
                acquired = true;
                lock (_stateLock)
                {
                    if (!ReferenceEquals(_socket, socket) || socket.State != WebSocketState.Open)
                        throw new InvalidOperationException("WebSocket is not connected");
                }
                await SendStringAsync(socket, message, token).ConfigureAwait(false);
            }
            finally
            {
                if (acquired)
                {
                    try { _sendLock.Release(); } catch { }
                }
                if (linked != null)
                {
                    try { linked.Dispose(); } catch { }
                }
            }
        }
    }

    /// <summary>
    /// Raw JSON WebSocket stream client (no subscribe message, fixed URL).
    /// Used by Binance USD-M/COIN-M futures streams.
    /// </summary>
    public class RawWebSocketClient : WebSocketClientBase
    {
        // Coalesce fast stream messages (e.g. futures bookTicker) before JSON
        // parsing/RTD updates: deliver at most one pending message per interval
        // and always deliver the latest one (bounded latency, much lower CPU).
        internal int MessageThrottleMs;
        readonly object _throttleLock = new object();
        string _pendingMessage;
        Timer _flushTimer;
        DateTime _lastDispatchUtc = DateTime.MinValue;

        public RawWebSocketClient(Uri endpoint) : base(endpoint) { }

        protected override Task ResubscribeInstruments()
        {
            return Task.FromResult(0);
        }

        protected override void OnMessage(string message)
        {
            int interval = MessageThrottleMs;
            if (interval <= 0 || string.IsNullOrEmpty(message))
            {
                base.OnMessage(message);
                return;
            }
            // Never delay error frames.
            if (message.IndexOf("\"error\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("\"code\"", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                base.OnMessage(message);
                return;
            }
            string dispatch = null;
            lock (_throttleLock)
            {
                DateTime now = DateTime.UtcNow;
                int elapsed = _lastDispatchUtc == DateTime.MinValue
                    ? int.MaxValue : (int)(now - _lastDispatchUtc).TotalMilliseconds;
                if (elapsed >= interval || _lastDispatchUtc == DateTime.MinValue)
                {
                    _lastDispatchUtc = now;
                    _pendingMessage = null;
                    dispatch = message;
                }
                else
                {
                    _pendingMessage = message;
                    if (_flushTimer == null)
                        _flushTimer = new Timer(FlushPendingMessage, null, Math.Max(1, interval - elapsed), Timeout.Infinite);
                    return;
                }
            }
            base.OnMessage(dispatch);
        }

        void FlushPendingMessage(object state)
        {
            string message = null;
            lock (_throttleLock)
            {
                if (!IsRunning || _pendingMessage == null)
                {
                    DisposeThrottleTimerLocked();
                    return;
                }
                message = _pendingMessage;
                _pendingMessage = null;
                _lastDispatchUtc = DateTime.UtcNow;
            }
            try { if (message != null) base.OnMessage(message); }
            catch { }
            lock (_throttleLock)
            {
                if (IsRunning && _pendingMessage != null)
                {
                    if (_flushTimer == null)
                        _flushTimer = new Timer(FlushPendingMessage, null, MessageThrottleMs, Timeout.Infinite);
                    else
                        try { _flushTimer.Change(Math.Max(1, MessageThrottleMs), Timeout.Infinite); } catch { DisposeThrottleTimerLocked(); }
                }
                else
                {
                    DisposeThrottleTimerLocked();
                }
            }
        }

        void DisposeThrottleTimerLocked()
        {
            if (_flushTimer != null)
            {
                try { _flushTimer.Dispose(); } catch { }
                _flushTimer = null;
            }
            _pendingMessage = null;
        }
    }

    public class GdaxWebSocketClient : WebSocketClientBase
    {
        readonly HashSet<string> _subscribedInstruments = new HashSet<string>(StringComparer.Ordinal);
        readonly object _instrumentsLock = new object();
        readonly SemaphoreSlim _tickerOpLock = new SemaphoreSlim(1, 1);

        public GdaxWebSocketClient(Uri endpoint) : base(endpoint)
        {
        }

        protected override async Task ResubscribeInstruments()
        {
            await _tickerOpLock.WaitAsync().ConfigureAwait(false);
            try
            {
                string[] subscribeThese;
                lock (_instrumentsLock)
                {
                    subscribeThese = _subscribedInstruments.ToArray();
                }
                if (subscribeThese.Length == 0)
                {
                    Log.Debug("Gdax resubscribe skipped: no products subscribed yet");
                    return;
                }
                Log.Debug("Gdax resubscribe sending products=[{0}]", string.Join(",", subscribeThese));
                await SendSubscribeMessage(subscribeThese, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                try { _tickerOpLock.Release(); } catch { }
            }
        }

        Task SendSubscribeMessage(string[] products, CancellationToken token)
        {
            var msg = new JObject();
            msg["type"] = "subscribe";
            msg["channels"] = new JArray("ticker");
            msg["product_ids"] = new JArray(products);
            return SendStringAsync(msg.ToString(), token);
        }

        public Task SubscribeTickers(params string[] instruments)
        {
            return SubscribeTickers(CancellationToken.None, null, instruments);
        }

        public async Task SubscribeTickers(CancellationToken token, Func<string, bool> stillWanted, params string[] instruments)
        {
            List<string> clean = new List<string>();
            if (instruments != null)
            {
                foreach (var i in instruments)
                {
                    if (string.IsNullOrWhiteSpace(i)) continue;
                    string normalized = i.Trim().ToUpperInvariant();
                    if (!clean.Contains(normalized))
                        clean.Add(normalized);
                }
            }
            if (clean.Count == 0)
            {
                Log.Debug("Gdax SubscribeTickers skipped: empty product list");
                return;
            }

            await _tickerOpLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (token.IsCancellationRequested) return;
                List<string> toSend = new List<string>();
                foreach (var p in clean)
                {
                    bool wanted = stillWanted == null || stillWanted(p);
                    if (wanted) toSend.Add(p);
                }
                if (token.IsCancellationRequested || toSend.Count == 0) return;
                Log.Debug("Gdax SubscribeTickers sending products=[{0}]", string.Join(",", toSend));
                await SendSubscribeMessage(toSend.ToArray(), token).ConfigureAwait(false);
                lock (_instrumentsLock)
                {
                    foreach (var p in toSend)
                        _subscribedInstruments.Add(p);
                }
            }
            finally
            {
                try { _tickerOpLock.Release(); } catch { }
            }
        }

        public void UnsubscribeTickers(string product)
        {
            var ignored = UnsubscribeTickersAsync(product);
        }

        public async Task UnsubscribeTickersAsync(string product, Func<string, bool> stillWanted = null)
        {
            if (string.IsNullOrWhiteSpace(product)) return;
            string normalized = product.Trim().ToUpperInvariant();
            try
            {
                await _tickerOpLock.WaitAsync().ConfigureAwait(false);
            }
            catch { return; }
            try
            {
                if (stillWanted != null && stillWanted(normalized))
                {
                    Log.Debug("Gdax unsubscribe skipped: product wanted again product={0}", normalized);
                    return;
                }
                bool wasKnown;
                lock (_instrumentsLock)
                {
                    wasKnown = _subscribedInstruments.Remove(normalized);
                }
                if (!wasKnown) return;
                try
                {
                    var msg = new JObject();
                    msg["type"] = "unsubscribe";
                    msg["channels"] = new JArray("ticker");
                    msg["product_ids"] = new JArray(normalized);
                    await SendStringAsync(msg.ToString()).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Debug("Gdax unsubscribe send failed product={0}: {1}", normalized, RtdLog.ErrorText(ex));
                }
            }
            finally
            {
                try { _tickerOpLock.Release(); } catch { }
            }
        }

        public void ClearSubscribedInstruments()
        {
            lock (_instrumentsLock)
            {
                _subscribedInstruments.Clear();
            }
        }

        public void RemoveSubscribedInstrument(string product)
        {
            if (string.IsNullOrWhiteSpace(product)) return;
            lock (_instrumentsLock)
            {
                _subscribedInstruments.Remove(product.Trim().ToUpperInvariant());
            }
        }
    }
}
