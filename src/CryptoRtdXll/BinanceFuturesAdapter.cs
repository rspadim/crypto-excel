using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NLog;
using CryptoRtdXll;

namespace CryptoRtd
{
    /// <summary>
    /// Binance USDⓈ-M (fstream.binance.com) and COIN-M (dstream.binance.com)
    /// futures streams via raw WebSockets.
    ///
    /// USDⓈ-M streams are split by Binance into routed endpoints:
    ///   /public  -> depth (<symbol>@depth10) and bookTicker (<symbol>@bookTicker)
    ///   /market  -> ticker, aggTrade, kline, markPrice
    /// Legacy root URLs only deliver /public streams since Apr/2026.
    /// COIN-M still uses the single wss://dstream.binance.com/ws/ endpoint.
    /// </summary>
    class BinanceFuturesAdapter
    {
        static readonly ILogger Log = RtdLog.For("BinanceFutures");
        public const string BINANCE_FUTURES = "BINANCE_FUTURES";
        public const string BINANCE_FUTURES_DEPTH = "BINANCE_FUTURES_DEPTH";
        public const string BINANCE_FUTURES_CANDLE = "BINANCE_FUTURES_CANDLE";
        public const string BINANCE_FUTURES_TRADE = "BINANCE_FUTURES_TRADE";

        public const string BINANCE_FUTURES_COIN = "BINANCE_FUTURES_COIN";
        public const string BINANCE_FUTURES_COIN_DEPTH = "BINANCE_FUTURES_COIN_DEPTH";
        public const string BINANCE_FUTURES_COIN_CANDLE = "BINANCE_FUTURES_COIN_CANDLE";
        public const string BINANCE_FUTURES_COIN_TRADE = "BINANCE_FUTURES_COIN_TRADE";

        const string UsdmPublic = "wss://fstream.binance.com/public/ws/";
        const string UsdmMarket = "wss://fstream.binance.com/market/ws/";
        const string CoinmMarket = "wss://dstream.binance.com/ws/";

        static readonly string[] Intervals =
        {
            "1m", "3m", "5m", "15m", "30m", "1h", "2h", "4h", "6h", "8h", "12h", "1d", "3d", "1w", "1M"
        };

        static readonly HashSet<string> TickerFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "SYMBOL", "LAST", "LAST_SIZE", "OPEN", "HIGH", "LOW", "VOL", "QUOTE_VOL", "VWAP",
            "PRICE_CHANGE", "PRICE%", "TRADES", "FIRST_ID", "LAST_ID", "OPEN_TIME", "CLOSE_TIME"
        };

        static readonly HashSet<string> BookFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "BID", "BID_SIZE", "ASK", "ASK_SIZE", "SPREAD"
        };

        static readonly HashSet<string> MarkFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "MARK_PRICE", "INDEX_PRICE", "FUNDING_RATE", "NEXT_FUNDING_TIME", "SETTLE_PRICE"
        };

        static readonly HashSet<string> DepthFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "BID_DEPTH", "ASK_DEPTH", "BID_DEPTH_SIZE", "ASK_DEPTH_SIZE"
        };

        static readonly HashSet<string> CandleFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "SYMBOL", "EVENT", "EVENT_TIME", "FIRST_ID", "LAST_ID", "OPEN_TIME", "CLOSE_TIME",
            "OPEN", "HIGH", "LOW", "CLOSE", "FINAL", "INTERVAL", "TRADES", "QUOTE_VOL", "VOL",
            "TAKE_BUY_VOL", "TAKE_BUY_QUOTE_VOL"
        };

        static readonly HashSet<string> TradeFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "SYMBOL", "TRADE_ID", "PRICE", "QUANTITY", "FIRST_ID", "LAST_ID", "TRADE_TIME",
            "BUYER_IS_MAKER", "EVENT_TIME"
        };

        sealed class SocketState
        {
            public string Key;
            public string Url;
            public RawWebSocketClient Client;
            public Func<JObject, bool> Handler;
            public volatile bool ReceivedMessage;
            public readonly HashSet<string> Paths = new HashSet<string>(StringComparer.Ordinal);
        }

        readonly SubscriptionManager _subMgr;
        readonly object _sync = new object();
        readonly Dictionary<string, RawWebSocketClient> _sockets = new Dictionary<string, RawWebSocketClient>(StringComparer.Ordinal);
        readonly Dictionary<string, SocketState> _socketStates = new Dictionary<string, SocketState>(StringComparer.Ordinal);
        readonly Dictionary<string, int> _pathRefs = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly Dictionary<string, string> _pathToSocket = new Dictionary<string, string>(StringComparer.Ordinal);
        volatile bool _stopped;

        internal static int MaxActiveStreams = 64;
        internal static int ConnectWatchdogMs = 6000;
        internal static int ValidationAttempts = 3;
        internal static int ValidationRetryDelayMs = 400;
        internal static int FirstValueWatchdogMs = 8000;
        internal static int MessageThrottleMs = 100;
        internal static Func<Uri, RawWebSocketClient> RawClientFactoryForTests;
        internal static int CircuitBreakerThreshold = 8;
        internal static int CircuitBreakerOpenMs = 8000;
        static readonly object CircuitSync = new object();
        static int _connectFailureStreak;
        static DateTime _circuitOpenUntilUtc = DateTime.MinValue;

        public BinanceFuturesAdapter(SubscriptionManager subMgr)
        {
            _subMgr = subMgr;
        }

        public static bool IsFuturesOrigin(string origin)
        {
            switch (origin)
            {
                case BINANCE_FUTURES:
                case BINANCE_FUTURES_DEPTH:
                case BINANCE_FUTURES_CANDLE:
                case BINANCE_FUTURES_TRADE:
                case BINANCE_FUTURES_COIN:
                case BINANCE_FUTURES_COIN_DEPTH:
                case BINANCE_FUTURES_COIN_CANDLE:
                case BINANCE_FUTURES_COIN_TRADE:
                    return true;
                default:
                    return false;
            }
        }

        public static bool IsValidField(string origin, string field)
        {
            field = field ?? string.Empty;
            switch (origin)
            {
                case BINANCE_FUTURES:
                case BINANCE_FUTURES_COIN:
                    return TickerFields.Contains(field) || BookFields.Contains(field) || MarkFields.Contains(field);
                case BINANCE_FUTURES_DEPTH:
                case BINANCE_FUTURES_COIN_DEPTH:
                    return DepthFields.Contains(field);
                case BINANCE_FUTURES_CANDLE:
                case BINANCE_FUTURES_COIN_CANDLE:
                    return CandleFields.Contains(field);
                case BINANCE_FUTURES_TRADE:
                case BINANCE_FUTURES_COIN_TRADE:
                    return TradeFields.Contains(field);
                default:
                    return false;
            }
        }

        static bool IsCoinM(string origin)
        {
            return origin == BINANCE_FUTURES_COIN
                || origin == BINANCE_FUTURES_COIN_DEPTH
                || origin == BINANCE_FUTURES_COIN_CANDLE
                || origin == BINANCE_FUTURES_COIN_TRADE;
        }

        static string PathOf(string origin, string instrument, string field, int num)
        {
            switch (origin)
            {
                case BINANCE_FUTURES_DEPTH:
                case BINANCE_FUTURES_COIN_DEPTH:
                case BINANCE_FUTURES_CANDLE:
                case BINANCE_FUTURES_COIN_CANDLE:
                    return SubscriptionManager.FormatPath(origin, string.Empty, instrument, field, num);
                default:
                    return SubscriptionManager.FormatPath(origin, string.Empty, instrument, field);
            }
        }

        public object Subscribe(string origin, string instrument, string field, int num)
        {
            Log.Debug("Subscribe origin={0} instrument={1} field={2} num={3}", origin, instrument, field, num);
            if (_stopped) return SubscriptionManager.UninitializedValue;
            bool coin = IsCoinM(origin);
            string symbol = instrument.ToUpperInvariant();
            string lower = symbol.ToLowerInvariant();
            if (!IsValidField(origin, field))
                return "ERROR: Unsupported field";

            string key, url;
            Func<JObject, bool> handler;
            switch (origin)
            {
                case BINANCE_FUTURES:
                case BINANCE_FUTURES_COIN:
                    if (MarkFields.Contains(field))
                    {
                        string baseUrl = coin ? CoinmMarket : UsdmMarket;
                        key = (coin ? "coin" : "usdm") + ":mark:" + symbol;
                        url = baseUrl + Uri.EscapeDataString(lower) + "@markPrice@1s";
                        handler = msg => HandleMarkPrice(origin, symbol, msg);
                    }
                    else if (BookFields.Contains(field))
                    {
                        // Top-of-book via depth5@500ms (2 Hz) instead of the
                        // unthrottled @bookTicker stream: same BID/ASK/sizes/SPREAD
                        // fields with far fewer frames/CPU under load.
                        string baseUrl = coin ? CoinmMarket : UsdmPublic;
                        key = (coin ? "coin" : "usdm") + ":book:" + symbol;
                        url = baseUrl + Uri.EscapeDataString(lower) + "@depth5@500ms";
                        handler = msg => HandleBookDepth(origin, symbol, msg);
                    }
                    else
                    {
                        string baseUrl = coin ? CoinmMarket : UsdmMarket;
                        key = (coin ? "coin" : "usdm") + ":ticker:" + symbol;
                        url = baseUrl + Uri.EscapeDataString(lower) + "@ticker";
                        handler = msg => HandleTicker(origin, symbol, msg);
                    }
                    break;

                case BINANCE_FUTURES_DEPTH:
                case BINANCE_FUTURES_COIN_DEPTH:
                    {
                        if (num < 0 || num > 9)
                            return "ERROR: Invalid depth (expected 0..9)";
                        string baseUrl = coin ? CoinmMarket : UsdmPublic;
                        key = (coin ? "coin" : "usdm") + ":depth:" + symbol;
                        url = baseUrl + Uri.EscapeDataString(lower) + "@depth10";
                        handler = msg => HandleDepth(origin, symbol, msg);
                        break;
                    }

                case BINANCE_FUTURES_CANDLE:
                case BINANCE_FUTURES_COIN_CANDLE:
                    {
                        int interval = num;
                        if (interval < 0 || interval >= Intervals.Length)
                            return "ERROR: Invalid interval (expected 0..14)";
                        string baseUrl = coin ? CoinmMarket : UsdmMarket;
                        key = (coin ? "coin" : "usdm") + ":kline:" + symbol + ":" + interval;
                        url = baseUrl + Uri.EscapeDataString(lower) + "@kline_" + Intervals[interval];
                        handler = msg => HandleCandle(origin, symbol, interval, msg);
                        break;
                    }

                case BINANCE_FUTURES_TRADE:
                case BINANCE_FUTURES_COIN_TRADE:
                    {
                        string baseUrl = coin ? CoinmMarket : UsdmMarket;
                        key = (coin ? "coin" : "usdm") + ":aggTrade:" + symbol;
                        url = baseUrl + Uri.EscapeDataString(lower) + "@aggTrade";
                        handler = msg => HandleTrade(origin, symbol, msg);
                        break;
                    }

                default:
                    return "ERROR: Unsupported origin";
            }

            string path = PathOf(origin, instrument, field, num);
            bool launch = false;
            lock (_sync)
            {
                if (_stopped) return SubscriptionManager.UninitializedValue;
                SocketState state;
                if (!_socketStates.TryGetValue(key, out state))
                {
                    if (_socketStates.Count >= Math.Max(1, MaxActiveStreams))
                        return "ERROR: stream limit reached";
                    state = new SocketState { Key = key, Url = url, Handler = handler };
                    _socketStates[key] = state;
                    launch = true;
                }
                int refs;
                _pathRefs.TryGetValue(path, out refs);
                _pathRefs[path] = refs + 1;
                state.Paths.Add(path);
                _pathToSocket[path] = key;
                if (launch)
                {
                    var capturedState = state;
                    string checkKind = coin ? "coinm" : "usdm";
                    Task.Run(async () =>
                    {
                        try
                        {
                            if (_stopped) return;
                            if (IsCircuitOpen())
                            {
                                FailSocketState(capturedState, "ERROR: subscribe failed",
                                    "stream service temporarily unavailable (circuit open)");
                                return;
                            }
                            int validationAttempts = Math.Max(1, ValidationAttempts);
                            bool? symbolCheck = null;
                            for (int validationAttempt = 1; validationAttempt <= validationAttempts; validationAttempt++)
                            {
                                if (_stopped) return;
                                try
                                {
                                    symbolCheck = await SymbolValidation.CheckAsync(checkKind, symbol,
                                        validationAttempt > 1).ConfigureAwait(false);
                                }
                                catch { symbolCheck = null; }
                                if (_stopped) return;
                                if (symbolCheck.HasValue) break;
                                if (validationAttempt < validationAttempts)
                                    await Task.Delay(Math.Max(50, ValidationRetryDelayMs) * validationAttempt).ConfigureAwait(false);
                            }
                            if (_stopped) return;
                            if (symbolCheck == true)
                            {
                                FailSocketState(capturedState, "ERROR: subscribe failed", "symbol rejected by Binance exchange");
                                return;
                            }
                            if (!symbolCheck.HasValue)
                            {
                                FailSocketState(capturedState, "ERROR: subscribe failed", "symbol validation timed out/unavailable");
                                return;
                            }
                            RawWebSocketClient client = null;
                            string startUrl = null;
                            lock (_sync)
                            {
                                if (_stopped) return;
                                SocketState current;
                                if (!_socketStates.TryGetValue(capturedState.Key, out current) || !ReferenceEquals(current, capturedState))
                                    return;
                                startUrl = capturedState.Url;
                                var factory = RawClientFactoryForTests;
                                client = factory != null ? factory(new Uri(startUrl)) : new RawWebSocketClient(new Uri(startUrl));
                                client.MessageThrottleMs = MessageThrottleMs;
                                var stateRef = capturedState;
                                var h = stateRef.Handler;
                                client.MessageReceived += (sender, e) =>
                                {
                                    try
                                    {
                                        if (_stopped) return;
                                        HandleSocketMessage(stateRef, h, e.Message as JObject);
                                    }
                                    catch (Exception ex)
                                    {
                                        if (!_stopped && LogThrottle.Allow("futures-message-error", 60000))
                                            Log.Error(ex, "Error handling futures stream message key={0}", stateRef.Key);
                                    }
                                };
                                client.RemoteClosed += (sender, closeArgs) =>
                                {
                                    try
                                    {
                                        if (_stopped) return;
                                        HandleRemoteClosed(stateRef, closeArgs);
                                    }
                                    catch (Exception ex)
                                    {
                                        if (!_stopped)
                                            Log.Debug(ex, "Futures stream close handling failed key={0}", stateRef.Key);
                                    }
                                };
                                client.SocketReconnected += (sender, args) =>
                                {
                                    RecordConnectSuccess();
                                };
                                capturedState.Client = client;
                                _sockets[capturedState.Key] = client;
                            }
                            if (_stopped || client == null) return;
                            Log.Info("Opening futures stream key={0} url={1}", capturedState.Key, startUrl);
                            try { client.Start(); }
                            catch (Exception ex)
                            {
                                RecordConnectFailure();
                                if (!_stopped && LogThrottle.Allow("futures-start-error", 60000))
                                    Log.Error(ex, "Futures stream failed to start key={0} url={1}", capturedState.Key, startUrl);
                                FailSocketState(capturedState, "ERROR: subscribe failed", "stream start failed");
                                return;
                            }
                            var watchClient = client;
                            var watchState = capturedState;
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    var sw = Stopwatch.StartNew();
                                    int timeout = Math.Max(100, ConnectWatchdogMs);
                                    while (sw.ElapsedMilliseconds < timeout)
                                    {
                                        if (_stopped || !IsSocketStateCurrent(watchState)) return;
                                        if (watchClient.IsConnected) break;
                                        await Task.Delay(50).ConfigureAwait(false);
                                    }
                                    if (_stopped || !IsSocketStateCurrent(watchState)) return;
                                    if (!watchClient.IsConnected)
                                    {
                                        RecordConnectFailure();
                                        FailSocketState(watchState, "ERROR: subscribe failed", "stream connect timeout");
                                        return;
                                    }
                                    int firstTimeout = Math.Max(50, FirstValueWatchdogMs);
                                    sw.Restart();
                                    while (sw.ElapsedMilliseconds < firstTimeout)
                                    {
                                        if (_stopped || !IsSocketStateCurrent(watchState)) return;
                                        if (watchState.ReceivedMessage) return;
                                        await Task.Delay(50).ConfigureAwait(false);
                                    }
                                    if (!_stopped && IsSocketStateCurrent(watchState) && !watchState.ReceivedMessage)
                                    {
                                        FailSocketState(watchState, "ERROR: subscribe failed",
                                            "stream produced no data within " + firstTimeout + "ms (symbol may be invalid/unavailable)");
                                    }
                                }
                                catch (Exception ex)
                                {
                                    if (!_stopped)
                                        Log.Debug(ex, "Futures stream watchdog failed key={0}", watchState.Key);
                                }
                            });
                        }
                        catch (Exception ex)
                        {
                            RecordConnectFailure();
                            if (!_stopped && LogThrottle.Allow("futures-start-error", 60000))
                                Log.Error(ex, "Futures stream validation/start failed key={0} url={1}", key, url);
                            FailSocketState(capturedState, "ERROR: subscribe failed", "stream start failed");
                        }
                    });
                }
            }

            return SubscriptionManager.UninitializedValue;
        }

        static bool IsCircuitOpen()
        {
            lock (CircuitSync)
            {
                if (_circuitOpenUntilUtc != DateTime.MinValue && DateTime.UtcNow >= _circuitOpenUntilUtc)
                {
                    _circuitOpenUntilUtc = DateTime.MinValue;
                    _connectFailureStreak = 0;
                }
                return _circuitOpenUntilUtc != DateTime.MinValue;
            }
        }

        static void RecordConnectFailure()
        {
            lock (CircuitSync)
            {
                _connectFailureStreak++;
                if (_connectFailureStreak >= Math.Max(1, CircuitBreakerThreshold))
                {
                    _circuitOpenUntilUtc = DateTime.UtcNow.AddMilliseconds(Math.Max(100, CircuitBreakerOpenMs));
                    _connectFailureStreak = 0;
                    if (LogThrottle.Allow("futures-circuit-open", 60000))
                        Log.Warn("Futures stream connect circuit open for {0}ms", CircuitBreakerOpenMs);
                }
            }
        }

        static void RecordConnectSuccess()
        {
            lock (CircuitSync)
            {
                _connectFailureStreak = 0;
                _circuitOpenUntilUtc = DateTime.MinValue;
            }
        }

        private bool IsSocketStateCurrent(SocketState state)
        {
            lock (_sync)
            {
                SocketState current;
                return _socketStates.TryGetValue(state.Key, out current) && ReferenceEquals(current, state);
            }
        }

        private void HandleSocketMessage(SocketState stateRef, Func<JObject, bool> handler, JObject msg)
        {
            if (_stopped) return;
            bool current;
            lock (_sync)
            {
                SocketState cur;
                current = _socketStates.TryGetValue(stateRef.Key, out cur) && ReferenceEquals(cur, stateRef);
            }
            if (!current) return;

            if (msg == null)
            {
                FailSocketState(stateRef, "ERROR: subscribe failed", "invalid stream frame (not a JSON object)");
                return;
            }
            string evt = (string)msg["e"];
            if (string.Equals(evt, "error", StringComparison.OrdinalIgnoreCase) || msg["code"] != null || msg["error"] != null)
            {
                string detail = (string)msg["msg"] ?? (string)msg["m"] ?? (string)msg["error"]
                    ?? msg.ToString(Newtonsoft.Json.Formatting.None);
                FailSocketState(stateRef, "ERROR: subscribe failed",
                    "stream error frame: " + RtdLog.SanitizeOneLine(detail, 200));
                return;
            }

            bool handled = false;
            if (handler != null)
                handled = handler(msg);
            if (!handled)
            {
                FailSocketState(stateRef, "ERROR: subscribe failed",
                    "unexpected stream frame: " + RtdLog.SanitizeOneLine(msg.ToString(Newtonsoft.Json.Formatting.None), 200));
            }
            else
            {
                stateRef.ReceivedMessage = true;
            }
        }

        private void HandleRemoteClosed(SocketState stateRef, WebSocketClosedEventArgs closeArgs)
        {
            if (_stopped) return;
            string status = closeArgs != null && closeArgs.Status.HasValue
                ? closeArgs.Status.Value.ToString() : "<none>";
            string desc = closeArgs != null ? closeArgs.Description : string.Empty;
            FailSocketState(stateRef, "ERROR: subscribe failed",
                "stream closed by server status=" + status + " " + desc);
        }

        private void FailSocketState(SocketState state, string cellError, string reason)
        {
            List<string> paths = null;
            RawWebSocketClient client = null;
            bool wasCurrent = false;
            lock (_sync)
            {
                SocketState current;
                if (_socketStates.TryGetValue(state.Key, out current) && ReferenceEquals(current, state))
                {
                    wasCurrent = true;
                    _socketStates.Remove(state.Key);
                    _sockets.Remove(state.Key);
                    paths = state.Paths.ToList();
                    foreach (var p in paths)
                    {
                        _pathRefs.Remove(p);
                        string mapped;
                        if (_pathToSocket.TryGetValue(p, out mapped) && mapped == state.Key)
                            _pathToSocket.Remove(p);
                    }
                    state.Paths.Clear();
                    client = state.Client;
                    state.Client = null;
                }
            }
            if (client != null)
            {
                try { client.ClosePermanently(); } catch { }
            }
            if (!_stopped && wasCurrent)
            {
                if (paths != null && !string.IsNullOrEmpty(cellError))
                {
                    foreach (var path in paths)
                    {
                        lock (_subMgr) { _subMgr.Set(path, cellError); }
                    }
                }
                if (LogThrottle.Allow("futures-fail|" + (cellError ?? string.Empty), 60000))
                    Log.Warn("Futures stream failed key={0}: {1}", state.Key, RtdLog.SanitizeOneLine(reason ?? "unknown error", 240));
            }
        }

        public void Unsubscribe(string origin, string instrument, string field, int num)
        {
            if (string.IsNullOrEmpty(origin) || string.IsNullOrEmpty(instrument) || string.IsNullOrEmpty(field)) return;
            string path = PathOf(origin, instrument, field, num);
            RawWebSocketClient toClose = null;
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
                string key;
                if (_pathToSocket.TryGetValue(path, out key))
                {
                    _pathToSocket.Remove(path);
                    SocketState state;
                    if (_socketStates.TryGetValue(key, out state))
                    {
                        state.Paths.Remove(path);
                        if (state.Paths.Count == 0)
                        {
                            _socketStates.Remove(key);
                            _sockets.Remove(key);
                            toClose = state.Client;
                        }
                    }
                }
            }
            if (toClose != null)
            {
                var client = toClose;
                Task.Run(() =>
                {
                    try { client.ClosePermanently(); }
                    catch (Exception ex) { Log.Warn(ex, "Futures stream disconnect failed"); }
                });
            }
        }

        public void Stop()
        {
            if (_stopped) return;
            _stopped = true;
            Log.Info("Stopping Binance futures adapter");
            List<RawWebSocketClient> list;
            lock (_sync)
            {
                list = _sockets.Values.ToList();
                _sockets.Clear();
                _socketStates.Clear();
                _pathRefs.Clear();
                _pathToSocket.Clear();
            }
            var tasks = new List<Task>();
            foreach (var client in list)
            {
                var c = client;
                tasks.Add(Task.Run(() =>
                {
                    try { c.ClosePermanently(); }
                    catch (Exception ex) { if (!_stopped) Log.Warn(ex, "Futures stream stop error"); }
                }));
            }
            try { Task.WaitAll(tasks.ToArray(), 800); }
            catch (Exception ex) { Log.Debug(ex, "Futures stop wait error"); }
        }

        private void Put(string origin, string symbol, string field, object value)
        {
            if (_stopped || value == null) return;
            lock (_subMgr)
            {
                _subMgr.Set(SubscriptionManager.FormatPath(origin, string.Empty, symbol, field), value);
            }
        }

        private void PutN(string origin, string symbol, string field, int num, object value)
        {
            if (_stopped || value == null) return;
            lock (_subMgr)
            {
                _subMgr.Set(SubscriptionManager.FormatPath(origin, string.Empty, symbol, field, num), value);
            }
        }

        private void PutDec(string origin, string symbol, string field, JToken token)
        {
            decimal v;
            if (TryDec(token, out v)) Put(origin, symbol, field, v);
        }

        private void PutLong(string origin, string symbol, string field, JToken token)
        {
            long v;
            if (TryLong(token, out v)) Put(origin, symbol, field, v);
        }

        private void PutBool(string origin, string symbol, string field, JToken token)
        {
            bool v;
            if (TryBool(token, out v)) Put(origin, symbol, field, v);
        }

        private void PutTime(string origin, string symbol, string field, JToken token)
        {
            DateTime v;
            if (TryTimeLocal(token, out v)) Put(origin, symbol, field, v);
        }

        private void PutDecN(string origin, string symbol, string field, int num, JToken token)
        {
            decimal v;
            if (TryDec(token, out v)) PutN(origin, symbol, field, num, v);
        }

        private void PutLongN(string origin, string symbol, string field, int num, JToken token)
        {
            long v;
            if (TryLong(token, out v)) PutN(origin, symbol, field, num, v);
        }

        private void PutBoolN(string origin, string symbol, string field, int num, JToken token)
        {
            bool v;
            if (TryBool(token, out v)) PutN(origin, symbol, field, num, v);
        }

        private void PutTimeN(string origin, string symbol, string field, int num, JToken token)
        {
            DateTime v;
            if (TryTimeLocal(token, out v)) PutN(origin, symbol, field, num, v);
        }

        private bool HandleTicker(string origin, string symbol, JObject msg)
        {
            if ((string)msg["e"] != "24hrTicker") return false;

            string sym = (string)msg["s"] ?? symbol;
            Put(origin, symbol, "SYMBOL", sym);
            PutDec(origin, symbol, "LAST", msg["c"]);
            PutDec(origin, symbol, "LAST_SIZE", msg["Q"]);
            PutDec(origin, symbol, "OPEN", msg["o"]);
            PutDec(origin, symbol, "HIGH", msg["h"]);
            PutDec(origin, symbol, "LOW", msg["l"]);
            PutDec(origin, symbol, "VOL", msg["v"]);
            PutDec(origin, symbol, "QUOTE_VOL", msg["q"]);
            PutDec(origin, symbol, "VWAP", msg["w"]);
            PutDec(origin, symbol, "PRICE_CHANGE", msg["p"]);
            decimal pct;
            if (TryDec(msg["P"], out pct)) Put(origin, symbol, "PRICE%", pct / 100m);
            PutLong(origin, symbol, "TRADES", msg["n"]);
            PutLong(origin, symbol, "FIRST_ID", msg["F"]);
            PutLong(origin, symbol, "LAST_ID", msg["L"]);
            PutTime(origin, symbol, "OPEN_TIME", msg["O"]);
            PutTime(origin, symbol, "CLOSE_TIME", msg["C"]);
            return true;
        }

        private bool HandleBookTicker(string origin, string symbol, JObject msg)
        {
            string ev = (string)msg["e"];
            if (!string.IsNullOrEmpty(ev) && ev != "bookTicker") return false;
            if (msg["s"] == null && msg["b"] == null && msg["a"] == null) return false;

            string sym = (string)msg["s"] ?? symbol;
            Put(origin, symbol, "SYMBOL", sym);
            decimal bid, ask;
            bool hasBid = TryDec(msg["b"], out bid);
            bool hasAsk = TryDec(msg["a"], out ask);
            if (hasBid) Put(origin, symbol, "BID", bid);
            if (hasAsk) Put(origin, symbol, "ASK", ask);
            PutDec(origin, symbol, "BID_SIZE", msg["B"]);
            PutDec(origin, symbol, "ASK_SIZE", msg["A"]);
            if (hasBid && hasAsk) Put(origin, symbol, "SPREAD", ask - bid);
            return true;
        }

        private bool HandleBookDepth(string origin, string symbol, JObject msg)
        {
            string ev = (string)msg["e"];
            if (!string.IsNullOrEmpty(ev) && ev != "depthUpdate") return false;
            var bids = msg["b"] as JArray;
            var asks = msg["a"] as JArray;
            if (bids == null && asks == null) return false;
            string sym = (string)msg["s"];
            if (!string.IsNullOrEmpty(sym)) Put(origin, symbol, "SYMBOL", sym);
            JArray bid = bids != null && bids.Count > 0 ? bids[0] as JArray : null;
            JArray ask = asks != null && asks.Count > 0 ? asks[0] as JArray : null;
            decimal bidPrice = 0m, askPrice = 0m;
            bool hasBid = bid != null && bid.Count >= 2 && TryDec(bid[0], out bidPrice);
            bool hasAsk = ask != null && ask.Count >= 2 && TryDec(ask[0], out askPrice);
            if (hasBid)
            {
                Put(origin, symbol, "BID", bidPrice);
                decimal size;
                if (TryDec(bid[1], out size)) Put(origin, symbol, "BID_SIZE", size);
            }
            else
            {
                Put(origin, symbol, "BID", SubscriptionManager.UninitializedValue);
                Put(origin, symbol, "BID_SIZE", SubscriptionManager.UninitializedValue);
            }
            if (hasAsk)
            {
                Put(origin, symbol, "ASK", askPrice);
                decimal size;
                if (TryDec(ask[1], out size)) Put(origin, symbol, "ASK_SIZE", size);
            }
            else
            {
                Put(origin, symbol, "ASK", SubscriptionManager.UninitializedValue);
                Put(origin, symbol, "ASK_SIZE", SubscriptionManager.UninitializedValue);
            }
            if (hasBid && hasAsk) Put(origin, symbol, "SPREAD", askPrice - bidPrice);
            else Put(origin, symbol, "SPREAD", SubscriptionManager.UninitializedValue);
            return true;
        }

        private bool HandleMarkPrice(string origin, string symbol, JObject msg)
        {
            if ((string)msg["e"] != "markPriceUpdate") return false;

            PutDec(origin, symbol, "MARK_PRICE", msg["p"]);
            PutDec(origin, symbol, "SETTLE_PRICE", msg["P"]);
            PutDec(origin, symbol, "INDEX_PRICE", msg["i"]);
            PutDec(origin, symbol, "FUNDING_RATE", msg["r"]);
            PutTime(origin, symbol, "NEXT_FUNDING_TIME", msg["T"]);
            return true;
        }

        private bool HandleDepth(string origin, string symbol, JObject msg)
        {
            string ev = (string)msg["e"];
            if (!string.IsNullOrEmpty(ev) && ev != "depthUpdate") return false;
            if (msg["b"] == null && msg["a"] == null) return false;
            var bids = msg["b"] as JArray;
            var asks = msg["a"] as JArray;
            int bidCount = bids != null ? Math.Min(bids.Count, 10) : 0;
            int askCount = asks != null ? Math.Min(asks.Count, 10) : 0;

            for (int i = 0; i < bidCount; i++)
            {
                var level = bids[i] as JArray;
                if (level == null || level.Count < 2) continue;
                PutDecN(origin, symbol, "BID_DEPTH", i, level[0]);
                PutDecN(origin, symbol, "BID_DEPTH_SIZE", i, level[1]);
            }
            for (int i = bidCount; i < 10; i++)
            {
                PutN(origin, symbol, "BID_DEPTH", i, SubscriptionManager.UninitializedValue);
                PutN(origin, symbol, "BID_DEPTH_SIZE", i, SubscriptionManager.UninitializedValue);
            }
            for (int i = 0; i < askCount; i++)
            {
                var level = asks[i] as JArray;
                if (level == null || level.Count < 2) continue;
                PutDecN(origin, symbol, "ASK_DEPTH", i, level[0]);
                PutDecN(origin, symbol, "ASK_DEPTH_SIZE", i, level[1]);
            }
            for (int i = askCount; i < 10; i++)
            {
                PutN(origin, symbol, "ASK_DEPTH", i, SubscriptionManager.UninitializedValue);
                PutN(origin, symbol, "ASK_DEPTH_SIZE", i, SubscriptionManager.UninitializedValue);
            }
            return true;
        }

        private bool HandleCandle(string origin, string symbol, int interval, JObject msg)
        {
            if ((string)msg["e"] != "kline") return false;
            var k = msg["k"] as JObject;
            if (k == null) return false;

            PutN(origin, symbol, "SYMBOL", interval, (string)msg["s"] ?? symbol);
            PutN(origin, symbol, "EVENT", interval, (string)msg["e"]);
            PutTimeN(origin, symbol, "EVENT_TIME", interval, msg["E"]);
            PutLongN(origin, symbol, "FIRST_ID", interval, k["f"]);
            PutLongN(origin, symbol, "LAST_ID", interval, k["L"]);
            PutTimeN(origin, symbol, "OPEN_TIME", interval, k["t"]);
            PutTimeN(origin, symbol, "CLOSE_TIME", interval, k["T"]);
            PutDecN(origin, symbol, "OPEN", interval, k["o"]);
            PutDecN(origin, symbol, "HIGH", interval, k["h"]);
            PutDecN(origin, symbol, "LOW", interval, k["l"]);
            PutDecN(origin, symbol, "CLOSE", interval, k["c"]);
            PutBoolN(origin, symbol, "FINAL", interval, k["x"]);
            string intervalText = (string)k["i"];
            if (!string.IsNullOrEmpty(intervalText))
                PutN(origin, symbol, "INTERVAL", interval, intervalText);
            PutLongN(origin, symbol, "TRADES", interval, k["n"]);
            PutDecN(origin, symbol, "QUOTE_VOL", interval, k["q"]);
            PutDecN(origin, symbol, "VOL", interval, k["v"]);
            PutDecN(origin, symbol, "TAKE_BUY_VOL", interval, k["V"]);
            PutDecN(origin, symbol, "TAKE_BUY_QUOTE_VOL", interval, k["Q"]);
            return true;
        }

        private bool HandleTrade(string origin, string symbol, JObject msg)
        {
            if ((string)msg["e"] != "aggTrade") return false;

            Put(origin, symbol, "SYMBOL", (string)msg["s"] ?? symbol);
            PutLong(origin, symbol, "TRADE_ID", msg["a"]);
            PutDec(origin, symbol, "PRICE", msg["p"]);
            PutDec(origin, symbol, "QUANTITY", msg["q"]);
            PutLong(origin, symbol, "FIRST_ID", msg["f"]);
            PutLong(origin, symbol, "LAST_ID", msg["l"]);
            PutTime(origin, symbol, "TRADE_TIME", msg["T"]);
            PutBool(origin, symbol, "BUYER_IS_MAKER", msg["m"]);
            PutTime(origin, symbol, "EVENT_TIME", msg["E"]);
            return true;
        }

        private static bool TryDec(JToken token, out decimal value)
        {
            value = 0m;
            if (token == null || token.Type == JTokenType.Null) return false;
            if (token.Type == JTokenType.String && string.IsNullOrWhiteSpace((string)token)) return false;
            return decimal.TryParse(token.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryLong(JToken token, out long value)
        {
            value = 0L;
            if (token == null || token.Type == JTokenType.Null) return false;
            if (token.Type == JTokenType.String && string.IsNullOrWhiteSpace((string)token)) return false;
            return long.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryBool(JToken token, out bool value)
        {
            value = false;
            if (token == null || token.Type == JTokenType.Null) return false;
            if (token.Type == JTokenType.Boolean)
            {
                value = (bool)token;
                return true;
            }
            if (token.Type == JTokenType.String && string.IsNullOrWhiteSpace((string)token)) return false;
            return bool.TryParse(token.ToString(), out value);
        }

        private static bool TryTimeLocal(JToken token, out DateTime value)
        {
            value = default(DateTime);
            long ms;
            if (!TryLong(token, out ms)) return false;
            if (ms <= 0) return false;
            try
            {
                value = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
