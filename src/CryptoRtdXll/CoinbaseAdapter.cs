using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NLog;
using CryptoRtdXll;

namespace CryptoRtd
{
    /// <summary>
    /// Coinbase Exchange (former GDAX) ticker adapter.
    /// The old wss://ws-feed.gdax.com endpoint was retired; Coinbase's current
    /// public feed is wss://ws-feed.exchange.coinbase.com and accepts the same
    /// ticker subscribe message.
    /// </summary>
    class CoinbaseAdapter
    {
        static readonly ILogger Log = RtdLog.For("Coinbase");
        public const string COINBASE = "COINBASE";
        public const string GDAX = "GDAX";
        const string Endpoint = "wss://ws-feed.exchange.coinbase.com";

        // Test seams (deterministic offline idle-disconnect/reconnect tests only).
        internal static string EndpointOverrideForTests;
        internal static Action BeforeIdleDisconnectForTests;

        static readonly HashSet<string> Fields = new HashSet<string>(StringComparer.Ordinal)
        {
            "BID", "BID_SIZE", "ASK", "ASK_SIZE", "LAST", "LAST_SIZE", "SIDE",
            "OPEN", "HIGH", "LOW", "VOL", "VOL_30D", "TRADE_ID", "TIME", "SYMBOL"
        };

        static readonly HashSet<string> NumericFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "BID", "BID_SIZE", "ASK", "ASK_SIZE", "LAST", "LAST_SIZE",
            "OPEN", "HIGH", "LOW", "VOL", "VOL_30D"
        };

        readonly SubscriptionManager _subMgr;
        readonly GdaxWebSocketClient _socket;
        readonly object _sync = new object();
        readonly CancellationTokenSource _cts = new CancellationTokenSource();
        readonly HashSet<string> _subscribedProducts = new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string, int> _pathRefs = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly Dictionary<string, HashSet<string>> _productPaths = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        readonly Dictionary<string, Task> _retryTasks = new Dictionary<string, Task>(StringComparer.Ordinal);
        readonly Dictionary<string, CancellationTokenSource> _productCts = new Dictionary<string, CancellationTokenSource>(StringComparer.Ordinal);
        readonly List<Task> _idleTasks = new List<Task>();
        bool _idleDisconnectInProgress;
        int _subscribeSendAttempts;
        int _subscribeRetrySendAttempts;
        volatile bool _stopped;
        volatile bool _started;

        internal int SubscribeSendAttemptsForTests { get { return Volatile.Read(ref _subscribeSendAttempts); } }
        internal int SubscribeRetryAttemptsForTests { get { return Volatile.Read(ref _subscribeRetrySendAttempts); } }

        public CoinbaseAdapter(SubscriptionManager subMgr)
        {
            _subMgr = subMgr;
            string endpoint = string.IsNullOrWhiteSpace(EndpointOverrideForTests) ? Endpoint : EndpointOverrideForTests;
            _socket = new GdaxWebSocketClient(new Uri(endpoint));
            _socket.MessageReceived += OnMessage;
        }

        public static bool IsValidField(string field)
        {
            return Fields.Contains(field ?? string.Empty);
        }

        public void Start()
        {
            if (_stopped || _started) return;
            _started = true;
            Log.Info("Starting Coinbase adapter endpoint={0}", Endpoint);
            try
            {
                _socket.Start();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Coinbase adapter failed to start");
            }
        }

        public void Stop()
        {
            if (_stopped) return;
            _stopped = true;
            Log.Info("Stopping Coinbase adapter");
            try { _socket.MessageReceived -= OnMessage; } catch { }
            try { _cts.Cancel(); } catch { }
            List<Task> tasks;
            List<CancellationTokenSource> productCts;
            lock (_sync)
            {
                tasks = _retryTasks.Values.Concat(_idleTasks).ToList();
                productCts = _productCts.Values.ToList();
                _retryTasks.Clear();
                _idleTasks.Clear();
                _productCts.Clear();
                _pathRefs.Clear();
                _productPaths.Clear();
                _subscribedProducts.Clear();
            }
            foreach (var pcts in productCts)
            {
                try { pcts.Cancel(); } catch { }
            }
            try { _socket.ClosePermanently(); }
            catch (Exception ex) { if (!_stopped) Log.Warn(ex, "Coinbase adapter stop error"); }
            try { _socket.ClearSubscribedInstruments(); } catch { }
            try { Task.WaitAll(tasks.ToArray(), 600); }
            catch (Exception ex) { Log.Debug(ex, "Coinbase background task wait error"); }
        }

        public static string NormalizeField(string field)
        {
            switch (field)
            {
                case "LAST_PRICE":
                case "PRICE":
                    return "LAST";
                case "LAST_SIDE":
                    return "SIDE";
                case "OPEN_24H":
                    return "OPEN";
                case "HIGH_24H":
                    return "HIGH";
                case "LOW_24H":
                    return "LOW";
                case "VOLUME_24H":
                    return "VOL";
                case "VOLUME_30D":
                    return "VOL_30D";
                default:
                    return field;
            }
        }

        public object Subscribe(string origin, string instrument, string field)
        {
            Log.Debug("Subscribe origin={0} instrument={1} field={2}", origin, instrument, field);
            if (_stopped) return SubscriptionManager.UninitializedValue;
            string product = (instrument ?? string.Empty).Trim().ToUpperInvariant();
            field = NormalizeField((field ?? string.Empty).Trim().ToUpperInvariant());
            if (!IsValidField(field)) return "ERROR: Unsupported field";

            string path = SubscriptionManager.FormatPath(COINBASE, string.Empty, product, field);
            bool startRetry = false;
            bool logStart = false;
            lock (_sync)
            {
                if (_stopped) return SubscriptionManager.UninitializedValue;
                int refs;
                _pathRefs.TryGetValue(path, out refs);
                _pathRefs[path] = refs + 1;
                HashSet<string> paths;
                if (!_productPaths.TryGetValue(product, out paths))
                {
                    paths = new HashSet<string>(StringComparer.Ordinal);
                    _productPaths[product] = paths;
                }
                paths.Add(path);
                if (!_started)
                {
                    _started = true;
                    logStart = true;
                }
                // Start lazily under _sync so an idle disconnect cannot interleave with a new subscribe.
                if (_started && !_stopped && !_idleDisconnectInProgress && !_socket.IsRunning)
                {
                    try { _socket.Start(); } catch (Exception ex) { Log.Debug(ex, "Coinbase socket restart failed"); }
                }
                if (!_subscribedProducts.Contains(product) && !_retryTasks.ContainsKey(product))
                {
                    var pcts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    _productCts[product] = pcts;
                    startRetry = true;
                    _retryTasks[product] = LaunchRetry(product, pcts);
                }
            }
            if (logStart)
                Log.Info("Starting Coinbase adapter endpoint={0}", Endpoint);
            if (startRetry)
                Log.Info("Subscribing Coinbase product={0}", product);
            return SubscriptionManager.UninitializedValue;
        }

        public void Unsubscribe(string origin, string instrument, string field, int num)
        {
            if (string.IsNullOrEmpty(instrument) || string.IsNullOrEmpty(field)) return;
            string product = instrument.Trim().ToUpperInvariant();
            field = NormalizeField(field.Trim().ToUpperInvariant());
            string path = SubscriptionManager.FormatPath(COINBASE, string.Empty, product, field);
            string toUnsubscribe = null;
            CancellationTokenSource toCancel = null;
            bool becameIdle = false;
            lock (_sync)
            {
                int refs;
                if (!_pathRefs.TryGetValue(path, out refs)) return;
                if (refs > 1)
                {
                    _pathRefs[path] = refs - 1;
                    return;
                }
                _pathRefs.Remove(path);
                HashSet<string> paths;
                if (_productPaths.TryGetValue(product, out paths))
                {
                    paths.Remove(path);
                    if (paths.Count == 0)
                    {
                        _productPaths.Remove(product);
                        _subscribedProducts.Remove(product);
                        _retryTasks.Remove(product);
                        if (_productCts.TryGetValue(product, out toCancel))
                            _productCts.Remove(product);
                        toUnsubscribe = product;
                        becameIdle = _productPaths.Count == 0;
                    }
                }
            }
            if (toCancel != null)
            {
                try { toCancel.Cancel(); } catch { }
            }
            if (toUnsubscribe != null)
            {
                if (becameIdle && !_stopped)
                {
                    string closingProduct = toUnsubscribe;
                    var idleTask = Task.Run(async () =>
                    {
                        try
                        {
                            await _socket.UnsubscribeTickersAsync(closingProduct, StillWanted).ConfigureAwait(false);
                            bool doDisconnect = false;
                            lock (_sync)
                            {
                                if (!_stopped && _productPaths.Count == 0)
                                {
                                    _idleDisconnectInProgress = true;
                                    doDisconnect = true;
                                }
                            }
                            if (doDisconnect)
                            {
                                try
                                {
                                    Log.Info("Coinbase adapter idle; disconnecting socket");
                                    var hook = BeforeIdleDisconnectForTests;
                                    if (hook != null)
                                    {
                                        try { hook(); }
                                        catch (Exception ex) { Log.Debug(ex, "Coinbase idle disconnect test hook failed"); }
                                    }
                                    try { _socket.Disconnect(); }
                                    catch (Exception ex) { Log.Debug(ex, "Coinbase idle disconnect failed"); }
                                }
                                finally
                                {
                                    lock (_sync) { _idleDisconnectInProgress = false; }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            if (!_stopped) Log.Debug(ex, "Coinbase idle unsubscribe failed");
                        }
                    });
                    idleTask.ContinueWith(t =>
                    {
                        var ignored = t.Exception;
                        RemoveIdleTask(t);
                    }, TaskScheduler.Default);
                    lock (_sync)
                    {
                        _idleTasks.RemoveAll(t => t.IsCompleted);
                        if (!_stopped && !idleTask.IsCompleted)
                            _idleTasks.Add(idleTask);
                    }
                }
                else
                {
                    try
                    {
                        var unsubTask = _socket.UnsubscribeTickersAsync(toUnsubscribe, StillWanted);
                        var ignored = unsubTask.ContinueWith(t => { var ignoredEx = t.Exception; },
                            TaskContinuationOptions.OnlyOnFaulted);
                    }
                    catch (Exception ex) { Log.Debug(ex, "Coinbase unsubscribe failed product={0}", toUnsubscribe); }
                }
            }
        }

        private bool StillWanted(string product)
        {
            lock (_sync) { return _productPaths.ContainsKey(product); }
        }

        private async Task<bool> WaitForSocketConnectedAsync(CancellationToken token)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                if (_stopped || token.IsCancellationRequested) return false;
                if (_socket.IsConnected) return true;
                bool shouldStart = false;
                lock (_sync)
                {
                    if (_stopped) return false;
                    shouldStart = _started && !_idleDisconnectInProgress && !_socket.IsRunning;
                }
                if (shouldStart)
                {
                    try { _socket.Start(); } catch (Exception ex) { Log.Debug(ex, "Coinbase socket restart failed"); }
                }
                if (sw.ElapsedMilliseconds >= 2000) return false;
                try { await Task.Delay(20, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return false; }
            }
        }

        private async Task WaitForIdleDisconnect(CancellationToken token)
        {
            while (true)
            {
                lock (_sync)
                {
                    if (!_idleDisconnectInProgress) return;
                }
                await Task.Delay(10, token).ConfigureAwait(false);
            }
        }

        private void RemoveIdleTask(Task task)
        {
            lock (_sync) { _idleTasks.Remove(task); }
        }

        private Task LaunchRetry(string product, CancellationTokenSource pcts)
        {
            Task task = null;
            task = Task.Run(async () =>
            {
                var token = pcts.Token;
                int maxAttempts = 8;
                try
                {
                    for (int attempt = 1; attempt <= maxAttempts; attempt++)
                    {
                        if (_stopped || token.IsCancellationRequested) return;
                        try
                        {
                            // If an idle disconnect claimed the socket, wait until it finishes,
                            // then re-check and restart the socket below if needed.
                            await WaitForIdleDisconnect(token).ConfigureAwait(false);
                            if (_stopped || token.IsCancellationRequested) return;
                            bool stillWanted;
                            lock (_sync)
                            {
                                stillWanted = _productPaths.ContainsKey(product);
                                if (stillWanted && _started && !_stopped && !_idleDisconnectInProgress && !_socket.IsRunning)
                                {
                                    try { _socket.Start(); }
                                    catch (Exception ex) { Log.Debug(ex, "Coinbase socket restart failed"); }
                                }
                            }
                            if (!stillWanted) return;
                            await WaitForSocketConnectedAsync(token).ConfigureAwait(false);
                            if (_stopped || token.IsCancellationRequested) return;
                            Func<string, bool> desired = p =>
                            {
                                lock (_sync) { return _productPaths.ContainsKey(p); }
                            };
                            Interlocked.Increment(ref _subscribeSendAttempts);
                            if (attempt > 1) Interlocked.Increment(ref _subscribeRetrySendAttempts);
                            await _socket.SubscribeTickers(token, desired, product).ConfigureAwait(false);
                            if (_stopped)
                            {
                                _socket.UnsubscribeTickers(product);
                                return;
                            }
                            bool wantedAfter = false;
                            lock (_sync)
                            {
                                wantedAfter = _productPaths.ContainsKey(product);
                                if (wantedAfter)
                                    _subscribedProducts.Add(product);
                            }
                            if (!wantedAfter || token.IsCancellationRequested)
                            {
                                lock (_sync) { _subscribedProducts.Remove(product); }
                                _socket.UnsubscribeTickers(product);
                                return;
                            }
                            Log.Info("SubscribeTickers sent product={0} attempt={1}", product, attempt);
                            return;
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }
                        catch (Exception ex)
                        {
                            if (_stopped || token.IsCancellationRequested) return;
                            Log.Debug("SubscribeTickers failed product={0} attempt={1}: {2}",
                                product, attempt, RtdLog.ErrorText(ex));
                        }
                        if (attempt < maxAttempts)
                        {
                            try
                            {
                                await Task.Delay(200 * Math.Min(attempt, 3), token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                return;
                            }
                        }
                    }
                    lock (_sync)
                    {
                        _subscribedProducts.Remove(product);
                    }
                    if (!_stopped && !token.IsCancellationRequested)
                    {
                        if (LogThrottle.Allow("coinbase-giveup", 60000))
                            Log.Warn("SubscribeTickers gave up product={0} after {1} attempts", product, maxAttempts);
                        SetProductError(product, "ERROR: subscribe failed");
                    }
                }
                catch (Exception ex)
                {
                    if (!_stopped && !(ex is OperationCanceledException) && !(ex is ObjectDisposedException))
                        Log.Error(ex, "Coinbase subscribe task failed product={0}", product);
                }
                finally
                {
                    lock (_sync)
                    {
                        CancellationTokenSource current;
                        if (_productCts.TryGetValue(product, out current) && ReferenceEquals(current, pcts))
                        {
                            _productCts.Remove(product);
                            _retryTasks.Remove(product);
                        }
                        Task currentTask;
                        if (_retryTasks.TryGetValue(product, out currentTask) && ReferenceEquals(currentTask, task))
                            _retryTasks.Remove(product);
                    }
                    try { pcts.Dispose(); } catch { }
                }
            });
            return task;
        }

        private void SetProductError(string product, string error)
        {
            if (_stopped) return;
            List<string> paths;
            lock (_sync)
            {
                HashSet<string> set;
                paths = _productPaths.TryGetValue(product, out set) ? set.ToList() : new List<string>();
            }
            lock (_subMgr)
            {
                foreach (var path in paths)
                    _subMgr.Set(path, error);
            }
        }

        private static bool IsProductTokenChar(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-';
        }

        private static bool ContainsProductToken(string text, string product)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(product)) return false;
            string up = text.ToUpperInvariant();
            int idx = 0;
            while ((idx = up.IndexOf(product, idx, StringComparison.Ordinal)) >= 0)
            {
                bool leftOk = idx == 0 || !IsProductTokenChar(up[idx - 1]);
                int end = idx + product.Length;
                bool rightOk = end >= up.Length || !IsProductTokenChar(up[end]);
                if (leftOk && rightOk) return true;
                idx = end;
            }
            return false;
        }

        private void OnMessage(object sender, WebSocketMessageEventArgs e)
        {
            if (_stopped) return;
            try
            {
                var msg = e.Message as JObject;
                if (msg == null) return;
                string type = (string)msg["type"];
                if (type == "error")
                {
                    string message = (string)msg["message"] ?? string.Empty;
                    string reason = (string)msg["reason"] ?? string.Empty;
                    string productId = ((string)msg["product_id"] ?? string.Empty).Trim().ToUpperInvariant();
                    if (LogThrottle.Allow("coinbase-error-message", 60000))
                        Log.Warn("Coinbase error message={0} reason={1}",
                            RtdLog.SanitizeOneLine(message, 200), RtdLog.SanitizeOneLine(reason, 200));
                    HandleServerError(message, reason, productId);
                    return;
                }
                if (type == "subscriptions")
                {
                    Log.Debug("Coinbase subscriptions confirmed");
                    return;
                }
                if (type != "ticker") return;

                string product = ((string)msg["product_id"] ?? string.Empty).Trim().ToUpperInvariant();
                if (product.Length == 0) return;

                lock (_subMgr)
                {
                    SetField(product, "BID", msg["best_bid"]);
                    SetField(product, "BID_SIZE", msg["best_bid_size"]);
                    SetField(product, "ASK", msg["best_ask"]);
                    SetField(product, "ASK_SIZE", msg["best_ask_size"]);
                    SetField(product, "LAST", msg["price"]);
                    SetField(product, "LAST_SIZE", msg["last_size"]);
                    SetField(product, "SIDE", msg["side"]);
                    SetField(product, "OPEN", msg["open_24h"]);
                    SetField(product, "HIGH", msg["high_24h"]);
                    SetField(product, "LOW", msg["low_24h"]);
                    SetField(product, "VOL", msg["volume_24h"]);
                    SetField(product, "VOL_30D", msg["volume_30d"]);
                    SetField(product, "TRADE_ID", msg["trade_id"]);
                    SetField(product, "TIME", msg["time"]);
                    SetField(product, "SYMBOL", msg["product_id"]);
                }
            }
            catch (Exception ex)
            {
                // keep the websocket alive
                Log.Error(ex, "Error handling Coinbase message");
            }
        }

        private void HandleServerError(string message, string reason, string productId)
        {
            List<string> affected = new List<string>();
            lock (_sync)
            {
                var candidates = new HashSet<string>(_subscribedProducts, StringComparer.Ordinal);
                foreach (var p in _retryTasks.Keys) candidates.Add(p);
                foreach (var p in _productPaths.Keys) candidates.Add(p);
                foreach (var product in candidates)
                {
                    if ((productId.Length > 0 && string.Equals(product, productId, StringComparison.OrdinalIgnoreCase)) ||
                        ContainsProductToken(reason, product) ||
                        ContainsProductToken(message, product))
                    {
                        affected.Add(product);
                    }
                }
            }
            if (affected.Count == 0)
            {
                bool subscribeError = message.IndexOf("subscribe", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      reason.IndexOf("subscribe", StringComparison.OrdinalIgnoreCase) >= 0;
                if (subscribeError)
                {
                    lock (_sync)
                    {
                        foreach (var p in _retryTasks.Keys)
                        {
                            if (!affected.Contains(p)) affected.Add(p);
                        }
                        if (affected.Count == 0)
                        {
                            foreach (var p in _subscribedProducts)
                            {
                                if (!affected.Contains(p)) affected.Add(p);
                            }
                        }
                    }
                    if (affected.Count > 0 && LogThrottle.Allow("coinbase-generic-error", 60000))
                        Log.Warn("Coinbase generic subscribe error; invalidating products=[{0}]", string.Join(",", affected));
                }
            }
            if (affected.Count == 0) return;
            InvalidateProducts(affected);
        }

        private void InvalidateProducts(List<string> affected)
        {
            List<CancellationTokenSource> toCancel = new List<CancellationTokenSource>();
            lock (_sync)
            {
                foreach (var product in affected)
                {
                    _subscribedProducts.Remove(product);
                    _retryTasks.Remove(product);
                    CancellationTokenSource pcts;
                    if (_productCts.TryGetValue(product, out pcts))
                    {
                        _productCts.Remove(product);
                        toCancel.Add(pcts);
                    }
                }
            }
            foreach (var pcts in toCancel)
            {
                try { pcts.Cancel(); } catch { }
            }
            foreach (var product in affected)
            {
                _socket.UnsubscribeTickers(product);
                if (LogThrottle.Allow("coinbase-product-invalidated", 60000))
                    Log.Warn("Coinbase product rejected/invalidated product={0}", product);
                SetProductError(product, "ERROR: subscribe failed");
            }
        }

        private void SetField(string product, string field, JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return;
            if (!(token is JValue)) return;
            object raw = ((JValue)token).Value;
            if (raw == null) return;

            object value;
            if (NumericFields.Contains(field))
            {
                decimal dec;
                if (raw is decimal || raw is double || raw is float || raw is long || raw is int)
                {
                    try { dec = Convert.ToDecimal(raw, CultureInfo.InvariantCulture); }
                    catch { return; }
                }
                else
                {
                    string s = raw as string;
                    if (s == null || !decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out dec))
                        return;
                }
                value = dec;
            }
            else if (field == "TRADE_ID")
            {
                long id;
                if (raw is long) id = (long)raw;
                else if (!long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                    return;
                value = id;
            }
            else if (field == "TIME")
            {
                DateTime dt;
                if (raw is DateTime)
                {
                    dt = (DateTime)raw;
                }
                else
                {
                    string s = raw as string;
                    if (s == null || !DateTime.TryParse(s, CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt))
                        return;
                }
                if (dt.Kind == DateTimeKind.Utc)
                    dt = dt.ToLocalTime();
                else if (dt.Kind == DateTimeKind.Unspecified)
                    dt = DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();
                value = dt;
            }
            else
            {
                string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
                if (string.IsNullOrEmpty(s)) return;
                value = s;
            }
            _subMgr.Set(SubscriptionManager.FormatPath(COINBASE, string.Empty, product, field), value);
        }
    }
}
