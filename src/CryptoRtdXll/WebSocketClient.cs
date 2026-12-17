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

    public abstract class WebSocketClientBase
    {
        protected static readonly ILogger Log = RtdLog.For("WebSocket");
        const int MaxMessageBytes = 4 * 1024 * 1024;
        const int ReceiveBufferBytes = 64 * 1024;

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
            try
            {
                await socket.ConnectAsync(_endpoint, token).ConfigureAwait(false);
            }
            catch
            {
                try { socket.Dispose(); } catch { }
                throw;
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
                if (!thread.Join(1500))
                    Log.Warn("WebSocket receive thread did not stop within 1.5s endpoint={0}", _endpoint);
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
        public event EventHandler SocketReconnected;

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
        public RawWebSocketClient(Uri endpoint) : base(endpoint) { }

        protected override Task ResubscribeInstruments()
        {
            return Task.FromResult(0);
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
