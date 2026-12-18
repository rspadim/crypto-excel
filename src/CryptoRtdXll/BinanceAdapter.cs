using Binance.Net;
using Binance.Net.Objects;
using CryptoExchange.Net;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using CryptoRtdXll;
using NLog;

namespace CryptoRtd
{
    class BinanceAdapter
    {
        static readonly ILogger Log = RtdLog.For("Binance");
        public const string BINANCE = "BINANCE";
        public const string BINANCE_24H = "BINANCE_24H";
        public const string BINANCE_CANDLE = "BINANCE_CANDLE";
        public const string BINANCE_DEPTH = "BINANCE_DEPTH";
        public const string BINANCE_TRADE = "BINANCE_TRADE";
        public const string BINANCE_HISTORY = "BINANCE_HISTORY";

        internal static int DriftRefreshMs = 30000;
        internal static int DriftRetryMs = 5000;
        internal static int MaxActiveStreams = 64;
        internal static int RetryAttempts = 3;
        internal static int BaseRetryDelayMs = 500;
        internal static int ValidationAttempts = 3;
        internal static int ValidationRetryDelayMs = 400;
        internal static int FirstValueWatchdogMs = 8000;
        internal static int SocketReconnectMaxAttempts = 5;
        internal static int SocketReconnectIntervalMs = 5000;
        internal static int CircuitBreakerThreshold = 8;
        internal static int CircuitBreakerOpenMs = 8000;
        const int ConnectGateConcurrency = 8;
        static readonly SemaphoreSlim ConnectGate = new SemaphoreSlim(ConnectGateConcurrency, ConnectGateConcurrency);
        static readonly object CircuitSync = new object();
        static int _connectFailureStreak;
        static DateTime _circuitOpenUntilUtc = DateTime.MinValue;

        static readonly string[] KlineIntervals =
        {
            "1m", "3m", "5m", "15m", "30m", "1h", "2h", "4h", "6h", "8h", "12h", "1d", "3d", "1w", "1M"
        };

        static readonly HashSet<string> TickFields = new HashSet<string>(StringComparer.Ordinal)
        {
            RtdFields.SYMBOL, RtdFields.FIRST_ID, RtdFields.LAST_ID, RtdFields.QUOTE_VOL, RtdFields.VOL,
            RtdFields.ASK, RtdFields.ASK_SIZE, RtdFields.BID, RtdFields.BID_SIZE, RtdFields.LOW, RtdFields.HIGH,
            RtdFields.LAST, RtdFields.PRICE, RtdFields.LAST_SIZE, RtdFields.OPEN, RtdFields.OPEN_TIME,
            RtdFields.CLOSE, RtdFields.CLOSE_TIME, RtdFields.VWAP, RtdFields.PRICE_PCT, RtdFields.PRICE_CHG,
            RtdFields.TRADES, RtdFields.SPREAD
        };

        static readonly HashSet<string> SpotFields = new HashSet<string>(TickFields, StringComparer.Ordinal)
        {
            RtdFields.DRIFT
        };

        static readonly HashSet<string> Fields24H = new HashSet<string>(TickFields, StringComparer.Ordinal);

        static readonly HashSet<string> DepthFields = new HashSet<string>(StringComparer.Ordinal)
        {
            RtdFields.BID_DEPTH, RtdFields.ASK_DEPTH, RtdFields.BID_DEPTH_SIZE, RtdFields.ASK_DEPTH_SIZE
        };

        static readonly HashSet<string> TradeFields = new HashSet<string>(StringComparer.Ordinal)
        {
            RtdFields.SYMBOL, RtdFields.TRADE_ID, RtdFields.PRICE, RtdFields.QUANTITY,
            RtdFields.FIRST_ID, RtdFields.LAST_ID, RtdFields.TRADE_TIME, RtdFields.BUYER_IS_MAKER, RtdFields.IGNORE
        };

        static readonly HashSet<string> CandleFields = new HashSet<string>(StringComparer.Ordinal)
        {
            RtdFields.SYMBOL, RtdFields.EVENT, RtdFields.EVENT_TIME, RtdFields.FIRST_ID, RtdFields.LAST_ID,
            RtdFields.HIGH, RtdFields.LOW, RtdFields.OPEN_TIME, RtdFields.OPEN, RtdFields.CLOSE_TIME, RtdFields.CLOSE,
            RtdFields.FINAL, RtdFields.INTERVAL, RtdFields.TRADES, RtdFields.QUOTE_VOL, RtdFields.VOL,
            RtdFields.TAKE_BUY_VOL, RtdFields.TAKE_BUY_QUOTE_VOL
        };

        static readonly HashSet<string> HistoryFields = new HashSet<string>(StringComparer.Ordinal)
        {
            RtdFields.SYMBOL, RtdFields.TRADE_ID, RtdFields.PRICE, RtdFields.QUANTITY,
            RtdFields.TRADE_TIME, RtdFields.IS_BEST_MATCH, RtdFields.BUYER_IS_MAKER
        };

        public static bool IsValidField(string origin, string field)
        {
            if (origin == BINANCE) return SpotFields.Contains(field ?? string.Empty);
            if (origin == BINANCE_24H) return Fields24H.Contains(field ?? string.Empty);
            if (origin == BINANCE_DEPTH) return DepthFields.Contains(field ?? string.Empty);
            if (origin == BINANCE_CANDLE) return CandleFields.Contains(field ?? string.Empty);
            if (origin == BINANCE_TRADE) return TradeFields.Contains(field ?? string.Empty);
            if (origin == BINANCE_HISTORY) return HistoryFields.Contains(field ?? string.Empty);
            return false;
        }

        public static bool IsValidDepthField(string field)
        {
            return DepthFields.Contains(field ?? string.Empty);
        }

        public static bool IsValidCandleField(string field)
        {
            return CandleFields.Contains(field ?? string.Empty);
        }

        public static bool IsValidHistoryField(string field)
        {
            return HistoryFields.Contains(field ?? string.Empty);
        }

        sealed class StreamState
        {
            public string Key;
            public string Kind;
            public string Origin;
            public string Instrument;
            public int Num;
            public readonly HashSet<string> Paths = new HashSet<string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> PathFields = new Dictionary<string, string>(StringComparer.Ordinal);
            public bool Active;
            public bool Pending;
            public BinanceStreamSubscription Subscription;
            public object Cache;
            public CancellationTokenSource LoopCts;
            public string LastError;
            public DateTime LastUpdatedUtc;
        }

        private readonly SubscriptionManager _subMgr;
        private readonly object _sync = new object();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly Dictionary<string, StreamState> _states = new Dictionary<string, StreamState>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _pathRefs = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _pathToStream = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<Task> _tasks = new HashSet<Task>();
        private volatile bool _stopped;
        private BinanceSocketClient socketClient;

        public BinanceAdapter(SubscriptionManager subMgr)
        {
            _subMgr = subMgr;

            var cfg = CryptoConfig.Current;
            string apiKey = cfg != null ? cfg.BinanceApiKey : string.Empty;
            string secret = cfg != null ? cfg.BinanceSecret : string.Empty;
            CryptoExchange.Net.Authentication.ApiCredentials credentials = null;
            if (!string.IsNullOrEmpty(apiKey) && !string.IsNullOrEmpty(secret))
                credentials = new CryptoExchange.Net.Authentication.ApiCredentials(apiKey, secret);

            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var logWriter = new RtdLogTextWriter("BinanceNet");
            BinanceSocketClient.SetDefaultOptions(new BinanceSocketClientOptions()
            {
                ApiCredentials = credentials,
                LogVerbosity = CryptoExchange.Net.Logging.LogVerbosity.Warning,
                LogWriters = { logWriter },
                MaxReconnectAttempts = Math.Max(1, SocketReconnectMaxAttempts),
                ReconnectTryInterval = TimeSpan.FromMilliseconds(Math.Max(10, SocketReconnectIntervalMs))
            });

            BinanceClient.SetDefaultOptions(new BinanceClientOptions()
            {
                ApiCredentials = credentials,
                LogVerbosity = CryptoExchange.Net.Logging.LogVerbosity.Warning,
                LogWriters = { logWriter }
            });

            socketClient = new BinanceSocketClient();
            Log.Info("Binance adapter initialized (credentials={0})", credentials != null ? "configured" : "public");
        }

        internal void UnsubscribeAllStreams()
        {
            if (_stopped) return;
            _stopped = true;
            Log.Info("Closing all Binance streams");
            try { _cts.Cancel(); } catch { }
            List<Task> tasks;
            List<CancellationTokenSource> loops = new List<CancellationTokenSource>();
            lock (_sync)
            {
                foreach (var state in _states.Values)
                {
                    state.Active = false;
                    state.Pending = false;
                    state.Subscription = null;
                    if (state.LoopCts != null)
                    {
                        loops.Add(state.LoopCts);
                        state.LoopCts = null;
                    }
                }
                _states.Clear();
                _pathRefs.Clear();
                _pathToStream.Clear();
                tasks = _tasks.ToList();
            }
            foreach (var loop in loops)
            {
                try { loop.Cancel(); } catch { }
            }
            // Vendor Dispose can touch sockets still connecting; never block shutdown on it.
            try
            {
                var disposeTask = Task.Run(() =>
                {
                    try { socketClient.Dispose(); }
                    catch (Exception ex) { Log.Debug(ex, "Binance socket client dispose failed"); }
                });
                if (!disposeTask.Wait(300))
                    Log.Debug("Binance socket client dispose deferred");
            }
            catch (Exception ex) { Log.Debug(ex, "Binance socket client dispose scheduling failed"); }
            if (tasks.Count > 0)
            {
                try { Task.WaitAll(tasks.ToArray(), 500); }
                catch (Exception ex) { Log.Debug(ex, "Binance tasks wait ended"); }
            }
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
                int threshold = Math.Max(1, CircuitBreakerThreshold);
                if (_connectFailureStreak >= threshold)
                {
                    _circuitOpenUntilUtc = DateTime.UtcNow.AddMilliseconds(Math.Max(100, CircuitBreakerOpenMs));
                    _connectFailureStreak = 0;
                    if (LogThrottle.Allow("binance-circuit-open", 60000))
                        Log.Warn("Binance stream connect circuit open for {0}ms", CircuitBreakerOpenMs);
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

        private void TrackTask(Task task)
        {
            if (task == null) return;
            lock (_sync)
            {
                if (!_stopped)
                    _tasks.Add(task);
            }
            task.ContinueWith(t =>
            {
                var ignored = t.Exception;
                lock (_sync) { _tasks.Remove(t); }
            }, TaskScheduler.Default);
        }

        private string PathOf(string origin, string instrument, string field, int num)
        {
            if (origin == BINANCE_HISTORY || origin == BINANCE_CANDLE || origin == BINANCE_DEPTH)
                return SubscriptionManager.FormatPath(origin, string.Empty, instrument, field, num);
            return SubscriptionManager.FormatPath(origin, string.Empty, instrument, field);
        }

        private static string KeyFor(string origin, string instrument, string field, int num)
        {
            switch (origin)
            {
                case BINANCE:
                    return field == RtdFields.DRIFT ? "drift" : "tick|" + instrument;
                case BINANCE_24H:
                    return "24h|" + instrument;
                case BINANCE_CANDLE:
                    return "candle|" + instrument + "|" + num;
                case BINANCE_DEPTH:
                    return "depth|" + instrument;
                case BINANCE_TRADE:
                    return "trade|" + instrument;
                case BINANCE_HISTORY:
                    return "history|" + instrument + "|" + num;
                default:
                    return origin + "|" + instrument;
            }
        }

        private static string KindFor(string origin, string field)
        {
            switch (origin)
            {
                case BINANCE: return field == RtdFields.DRIFT ? "drift" : "tick";
                case BINANCE_24H: return "24h";
                case BINANCE_CANDLE: return "candle";
                case BINANCE_DEPTH: return "depth";
                case BINANCE_TRADE: return "trade";
                case BINANCE_HISTORY: return "history";
                default: return origin;
            }
        }

        private object CacheResult(string origin, string instrument, string field, object value)
        {
            lock (_subMgr)
            {
                _subMgr.Set(SubscriptionManager.FormatPath(origin, string.Empty, instrument, field), value);
            }
            return value;
        }

        private object CacheResult(string origin, string instrument, string field, int depth, object value)
        {
            lock (_subMgr)
            {
                _subMgr.Set(SubscriptionManager.FormatPath(origin, string.Empty, instrument, field, depth), value);
            }
            return value;
        }

        private StreamState RegisterPath(string origin, string instrument, string field, int num)
        {
            string path = PathOf(origin, instrument, field, num);
            string key = KeyFor(origin, instrument, field, num);
            lock (_sync)
            {
                StreamState state;
                if (!_states.TryGetValue(key, out state))
                {
                    if (_states.Count >= Math.Max(1, MaxActiveStreams))
                        return null;
                    state = new StreamState
                    {
                        Key = key,
                        Kind = KindFor(origin, field),
                        Origin = origin,
                        Instrument = instrument,
                        Num = num
                    };
                    _states[key] = state;
                }
                int refs;
                _pathRefs.TryGetValue(path, out refs);
                _pathRefs[path] = refs + 1;
                state.Paths.Add(path);
                state.PathFields[path] = field;
                _pathToStream[path] = key;
                return state;
            }
        }

        private bool IsStateCurrent(StreamState state)
        {
            lock (_sync)
            {
                StreamState current;
                return _states.TryGetValue(state.Key, out current) && ReferenceEquals(current, state);
            }
        }

        private bool IsStateCurrentLocked(StreamState state)
        {
            StreamState current;
            return _states.TryGetValue(state.Key, out current) && ReferenceEquals(current, state);
        }

        private List<string> SnapshotPaths(StreamState state)
        {
            lock (_sync)
            {
                return state.Paths.ToList();
            }
        }

        private void FailState(StreamState state, string cellError, string reason)
        {
            List<string> paths = null;
            BinanceStreamSubscription sub = null;
            CancellationTokenSource loopCts = null;
            bool current;
            lock (_sync)
            {
                current = IsStateCurrentLocked(state);
                if (current)
                {
                    state.Pending = false;
                    state.Active = false;
                    _states.Remove(state.Key);
                    paths = state.Paths.ToList();
                    foreach (var p in paths)
                    {
                        _pathRefs.Remove(p);
                        string mapped;
                        if (_pathToStream.TryGetValue(p, out mapped) && mapped == state.Key)
                            _pathToStream.Remove(p);
                    }
                    state.Paths.Clear();
                    state.PathFields.Clear();
                    sub = state.Subscription;
                    state.Subscription = null;
                    loopCts = state.LoopCts;
                    state.LoopCts = null;
                }
            }
            if (loopCts != null)
            {
                try { loopCts.Cancel(); } catch { }
            }
            if (sub != null && !_stopped)
            {
                try { socketClient.UnsubscribeFromStream(sub); } catch { }
            }
            if (current && !_stopped)
            {
                if (paths != null && !string.IsNullOrEmpty(cellError))
                {
                    foreach (var path in paths)
                    {
                        lock (_subMgr) { _subMgr.Set(path, cellError); }
                    }
                }
                if (LogThrottle.Allow("binance-fail|" + state.Kind + "|" + (cellError ?? string.Empty), 60000))
                    Log.Warn("Binance {0} subscribe failed instrument={1}: {2}",
                        state.Kind, state.Instrument, RtdLog.SanitizeOneLine(reason ?? "unknown error", 240));
            }
        }

        public object Subscribe(string origin, string instrument, string field, int num)
        {
            Log.Debug("Subscribe origin={0} instrument={1} field={2} num={3}", origin, instrument, field, num);
            if (_stopped) return SubscriptionManager.UninitializedValue;
            if (!IsValidField(origin, field))
                return "ERROR: Unsupported field";
            if (origin == BINANCE_CANDLE && (num < 0 || num >= KlineIntervals.Length))
                return "ERROR: Invalid interval (expected 0..14)";
            if (origin == BINANCE_DEPTH && (num < 0 || num > 9))
                return "ERROR: Invalid depth (expected 0..9)";
            if (origin == BINANCE_HISTORY && (num < 1 || num > 500))
                return "ERROR: Invalid limit (expected 1..500)";

            if (origin == BINANCE && field == RtdFields.DRIFT)
                return SubscribeDrift(origin, instrument, field);
            if (origin == BINANCE_24H)
                return Subscribe24H(origin, instrument, field);
            if (origin == BINANCE_HISTORY)
                return SubscribeHistory(origin, instrument, field, num);
            if (origin == BINANCE_CANDLE)
                return SubscribeCandle(origin, instrument, field, num);
            if (origin == BINANCE_DEPTH)
                return SubscribeDepth(origin, instrument, field, num);
            if (origin == BINANCE_TRADE)
                return SubscribeTrade(origin, instrument, field);
            if (origin == BINANCE)
                return SubscribeTick(origin, instrument, field);
            return "ERROR: Unsupported origin";
        }

        public void Unsubscribe(string origin, string instrument, string field, int num)
        {
            if (string.IsNullOrEmpty(origin) || string.IsNullOrEmpty(instrument) || string.IsNullOrEmpty(field)) return;
            string path;
            try { path = PathOf(origin, instrument, field, num); }
            catch { return; }
            BinanceStreamSubscription toClose = null;
            CancellationTokenSource loopCts = null;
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
                if (_pathToStream.TryGetValue(path, out key))
                {
                    _pathToStream.Remove(path);
                    StreamState state;
                    if (_states.TryGetValue(key, out state))
                    {
                        state.Paths.Remove(path);
                        state.PathFields.Remove(path);
                        if (state.Paths.Count == 0)
                        {
                            _states.Remove(key);
                            state.Active = false;
                            state.Pending = false;
                            toClose = state.Subscription;
                            state.Subscription = null;
                            loopCts = state.LoopCts;
                            state.LoopCts = null;
                        }
                    }
                }
            }
            if (loopCts != null)
            {
                try { loopCts.Cancel(); } catch { }
            }
            if (toClose != null)
            {
                try { socketClient.UnsubscribeFromStream(toClose); }
                catch (Exception ex) { Log.Warn(ex, "Unsubscribe failed path={0}", path); }
            }
        }

        // ---- Ticker ---------------------------------------------------------
        private object SubscribeTick(string origin, string instrument, string field)
        {
            var state = RegisterPath(origin, instrument, field, -1);
            if (state == null) return "ERROR: stream limit reached";
            BinanceStreamTick cached;
            bool launch = false;
            lock (_sync)
            {
                cached = state.Cache as BinanceStreamTick;
                if (state.Cache == null && !state.Pending && !state.Active && state.Subscription == null &&
                    !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            if (cached != null) return DecodeTick(cached, field);
            if (launch)
            {
                Log.Info("Subscribing Binance ticker instrument={0}", instrument);
                LaunchSubscription(state, "ticker", () =>
                    socketClient.SubscribeToSymbolTickerAsync(instrument, data =>
                    {
                        try
                        {
                            if (_stopped || !IsStateCurrent(state)) return;
                            lock (_sync)
                            {
                                if (!IsStateCurrentLocked(state)) return;
                                state.Cache = data;
                            }
                            CacheTick(state.Instrument, data);
                        }
                        catch (Exception ex)
                        {
                            if (LogThrottle.Allow("binance-callback-error", 60000))
                                Log.Error(ex, "Error processing Binance ticker instrument={0}", instrument);
                        }
                    }));
            }
            return SubscriptionManager.UninitializedValue;
        }

        static bool IsValidSpotTime(DateTime? dt)
        {
            return dt.HasValue && dt.Value.Year > 2000 && dt.Value.Year < 9999;
        }

        private void CacheTick(string instrument, BinanceStreamTick data)
        {
            if (!string.IsNullOrEmpty(data.Symbol))
                CacheResult(BINANCE, instrument, RtdFields.SYMBOL, data.Symbol);
            if (data.FirstTradeId.HasValue) CacheResult(BINANCE, instrument, RtdFields.FIRST_ID, data.FirstTradeId.Value);
            if (data.LastTradeId.HasValue) CacheResult(BINANCE, instrument, RtdFields.LAST_ID, data.LastTradeId.Value);
            if (data.TotalTradedQuoteAssetVolume.HasValue) CacheResult(BINANCE, instrument, RtdFields.QUOTE_VOL, data.TotalTradedQuoteAssetVolume.Value);
            if (data.TotalTradedBaseAssetVolume.HasValue) CacheResult(BINANCE, instrument, RtdFields.VOL, data.TotalTradedBaseAssetVolume.Value);

            if (data.BestAskPrice.HasValue) CacheResult(BINANCE, instrument, RtdFields.ASK, data.BestAskPrice.Value);
            if (data.BestAskQuantity.HasValue) CacheResult(BINANCE, instrument, RtdFields.ASK_SIZE, data.BestAskQuantity.Value);
            if (data.BestBidPrice.HasValue) CacheResult(BINANCE, instrument, RtdFields.BID, data.BestBidPrice.Value);
            if (data.BestBidQuantity.HasValue) CacheResult(BINANCE, instrument, RtdFields.BID_SIZE, data.BestBidQuantity.Value);

            if (data.LowPrice.HasValue) CacheResult(BINANCE, instrument, RtdFields.LOW, data.LowPrice.Value);
            if (data.HighPrice.HasValue) CacheResult(BINANCE, instrument, RtdFields.HIGH, data.HighPrice.Value);
            if (data.CurrentDayClosePrice.HasValue)
            {
                CacheResult(BINANCE, instrument, RtdFields.LAST, data.CurrentDayClosePrice.Value);
                CacheResult(BINANCE, instrument, RtdFields.PRICE, data.CurrentDayClosePrice.Value);
            }
            if (data.CloseTradesQuantity.HasValue) CacheResult(BINANCE, instrument, RtdFields.LAST_SIZE, data.CloseTradesQuantity.Value);
            if (data.OpenPrice.HasValue) CacheResult(BINANCE, instrument, RtdFields.OPEN, data.OpenPrice.Value);
            if (IsValidSpotTime(data.StatisticsOpenTime)) CacheResult(BINANCE, instrument, RtdFields.OPEN_TIME, data.StatisticsOpenTime.Value.ToLocalTime());
            // CLOSE follows BINANCE_24H: previous day close (x), not last price.
            if (data.PrevDayClosePrice.HasValue) CacheResult(BINANCE, instrument, RtdFields.CLOSE, data.PrevDayClosePrice.Value);
            if (IsValidSpotTime(data.StatisticsCloseTime)) CacheResult(BINANCE, instrument, RtdFields.CLOSE_TIME, data.StatisticsCloseTime.Value.ToLocalTime());

            if (data.WeightedAverage.HasValue) CacheResult(BINANCE, instrument, RtdFields.VWAP, data.WeightedAverage.Value);
            if (data.PriceChangePercentage.HasValue) CacheResult(BINANCE, instrument, RtdFields.PRICE_PCT, data.PriceChangePercentage.Value / 100m);
            if (data.PriceChange.HasValue) CacheResult(BINANCE, instrument, RtdFields.PRICE_CHG, data.PriceChange.Value);
            if (data.TotalTrades.HasValue) CacheResult(BINANCE, instrument, RtdFields.TRADES, data.TotalTrades.Value);

            if (data.BestAskPrice.HasValue && data.BestBidPrice.HasValue)
                CacheResult(BINANCE, instrument, RtdFields.SPREAD, data.BestAskPrice.Value - data.BestBidPrice.Value);
        }

        private object DecodeTick(BinanceStreamTick data, string field)
        {
            switch (field)
            {
                case RtdFields.SYMBOL: return string.IsNullOrEmpty(data.Symbol) ? SubscriptionManager.UninitializedValue : (object)data.Symbol;
                case RtdFields.FIRST_ID: return data.FirstTradeId.HasValue ? (object)data.FirstTradeId.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.LAST_ID: return data.LastTradeId.HasValue ? (object)data.LastTradeId.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.QUOTE_VOL: return data.TotalTradedQuoteAssetVolume.HasValue ? (object)data.TotalTradedQuoteAssetVolume.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.VOL: return data.TotalTradedBaseAssetVolume.HasValue ? (object)data.TotalTradedBaseAssetVolume.Value : SubscriptionManager.UninitializedValue;

                case RtdFields.ASK: return data.BestAskPrice.HasValue ? (object)data.BestAskPrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.ASK_SIZE: return data.BestAskQuantity.HasValue ? (object)data.BestAskQuantity.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.BID: return data.BestBidPrice.HasValue ? (object)data.BestBidPrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.BID_SIZE: return data.BestBidQuantity.HasValue ? (object)data.BestBidQuantity.Value : SubscriptionManager.UninitializedValue;

                case RtdFields.LOW: return data.LowPrice.HasValue ? (object)data.LowPrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.HIGH: return data.HighPrice.HasValue ? (object)data.HighPrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.LAST: return data.CurrentDayClosePrice.HasValue ? (object)data.CurrentDayClosePrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.PRICE: return data.CurrentDayClosePrice.HasValue ? (object)data.CurrentDayClosePrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.LAST_SIZE: return data.CloseTradesQuantity.HasValue ? (object)data.CloseTradesQuantity.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.OPEN: return data.OpenPrice.HasValue ? (object)data.OpenPrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.OPEN_TIME: return IsValidSpotTime(data.StatisticsOpenTime) ? (object)data.StatisticsOpenTime.Value.ToLocalTime() : SubscriptionManager.UninitializedValue;
                case RtdFields.CLOSE: return data.PrevDayClosePrice.HasValue ? (object)data.PrevDayClosePrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.CLOSE_TIME: return IsValidSpotTime(data.StatisticsCloseTime) ? (object)data.StatisticsCloseTime.Value.ToLocalTime() : SubscriptionManager.UninitializedValue;

                case RtdFields.VWAP: return data.WeightedAverage.HasValue ? (object)data.WeightedAverage.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.PRICE_PCT: return data.PriceChangePercentage.HasValue ? (object)(data.PriceChangePercentage.Value / 100m) : SubscriptionManager.UninitializedValue;
                case RtdFields.PRICE_CHG: return data.PriceChange.HasValue ? (object)data.PriceChange.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.TRADES: return data.TotalTrades.HasValue ? (object)data.TotalTrades.Value : SubscriptionManager.UninitializedValue;

                case RtdFields.SPREAD:
                    if (data.BestAskPrice.HasValue && data.BestBidPrice.HasValue)
                        return data.BestAskPrice.Value - data.BestBidPrice.Value;
                    return SubscriptionManager.UninitializedValue;
                default: return SubscriptionManager.UnsupportedField;
            }
        }

        // ---- Depth ----------------------------------------------------------
        private void CacheOrderBook(string instrument, BinanceStreamOrderBook stream)
        {
            var bids = stream.Bids ?? new List<BinanceOrderBookEntry>();
            var asks = stream.Asks ?? new List<BinanceOrderBookEntry>();
            int bidCount = Math.Min(bids.Count, 10);
            int askCount = Math.Min(asks.Count, 10);

            for (int depth = 0; depth < bidCount; depth++)
            {
                CacheResult(BINANCE_DEPTH, instrument, RtdFields.BID_DEPTH, depth, bids[depth].Price);
                CacheResult(BINANCE_DEPTH, instrument, RtdFields.BID_DEPTH_SIZE, depth, bids[depth].Quantity);
            }
            for (int depth = bidCount; depth < 10; depth++)
            {
                CacheResult(BINANCE_DEPTH, instrument, RtdFields.BID_DEPTH, depth, SubscriptionManager.UninitializedValue);
                CacheResult(BINANCE_DEPTH, instrument, RtdFields.BID_DEPTH_SIZE, depth, SubscriptionManager.UninitializedValue);
            }

            for (int depth = 0; depth < askCount; depth++)
            {
                CacheResult(BINANCE_DEPTH, instrument, RtdFields.ASK_DEPTH, depth, asks[depth].Price);
                CacheResult(BINANCE_DEPTH, instrument, RtdFields.ASK_DEPTH_SIZE, depth, asks[depth].Quantity);
            }
            for (int depth = askCount; depth < 10; depth++)
            {
                CacheResult(BINANCE_DEPTH, instrument, RtdFields.ASK_DEPTH, depth, SubscriptionManager.UninitializedValue);
                CacheResult(BINANCE_DEPTH, instrument, RtdFields.ASK_DEPTH_SIZE, depth, SubscriptionManager.UninitializedValue);
            }
        }

        private object DecodeOrderBook(BinanceStreamOrderBook stream, string field, int depth)
        {
            if (depth < 0) return SubscriptionManager.UnsupportedField;
            int askCount = stream.Asks != null ? stream.Asks.Count : 0;
            int bidCount = stream.Bids != null ? stream.Bids.Count : 0;

            switch (field)
            {
                case RtdFields.ASK_DEPTH:
                    if (depth >= askCount) return SubscriptionManager.UninitializedValue;
                    return stream.Asks[depth].Price;

                case RtdFields.ASK_DEPTH_SIZE:
                    if (depth >= askCount) return SubscriptionManager.UninitializedValue;
                    return stream.Asks[depth].Quantity;

                case RtdFields.BID_DEPTH:
                    if (depth >= bidCount) return SubscriptionManager.UninitializedValue;
                    return stream.Bids[depth].Price;

                case RtdFields.BID_DEPTH_SIZE:
                    if (depth >= bidCount) return SubscriptionManager.UninitializedValue;
                    return stream.Bids[depth].Quantity;
            }
            return SubscriptionManager.UnsupportedField;
        }

        private object SubscribeDepth(string origin, string instrument, string field, int depth)
        {
            if (!IsValidDepthField(field)) return "ERROR: Unsupported field";
            if (depth < 0 || depth > 9) return "ERROR: Invalid depth (expected 0..9)";
            var state = RegisterPath(origin, instrument, field, depth);
            if (state == null) return "ERROR: stream limit reached";
            BinanceStreamOrderBook cached;
            bool launch = false;
            lock (_sync)
            {
                cached = state.Cache as BinanceStreamOrderBook;
                if (state.Cache == null && !state.Pending && !state.Active && state.Subscription == null &&
                    !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            if (cached != null) return DecodeOrderBook(cached, field, depth);
            if (launch)
            {
                Log.Info("Subscribing Binance depth instrument={0}", instrument);
                LaunchSubscription(state, "depth", () =>
                    socketClient.SubscribeToPartialBookDepthStreamAsync(instrument, 10, stream =>
                    {
                        try
                        {
                            if (_stopped || !IsStateCurrent(state)) return;
                            lock (_sync)
                            {
                                if (!IsStateCurrentLocked(state)) return;
                                state.Cache = stream;
                            }
                            CacheOrderBook(state.Instrument, stream);
                        }
                        catch (Exception ex)
                        {
                            if (LogThrottle.Allow("binance-callback-error", 60000))
                                Log.Error(ex, "Error processing Binance depth instrument={0}", instrument);
                        }
                    }));
            }
            return SubscriptionManager.UninitializedValue;
        }

        // ---- Trade ----------------------------------------------------------
        private void CacheTrade(string instrument, BinanceStreamAggregatedTrade stream)
        {
            if (!string.IsNullOrEmpty(stream.Symbol))
                CacheResult(BINANCE_TRADE, instrument, RtdFields.SYMBOL, stream.Symbol);
            if (stream.AggregatedTradeId.HasValue) CacheResult(BINANCE_TRADE, instrument, RtdFields.TRADE_ID, stream.AggregatedTradeId.Value);
            if (stream.Price.HasValue) CacheResult(BINANCE_TRADE, instrument, RtdFields.PRICE, stream.Price.Value);
            if (stream.Quantity.HasValue) CacheResult(BINANCE_TRADE, instrument, RtdFields.QUANTITY, stream.Quantity.Value);
            if (stream.FirstTradeId.HasValue) CacheResult(BINANCE_TRADE, instrument, RtdFields.FIRST_ID, stream.FirstTradeId.Value);
            if (stream.LastTradeId.HasValue) CacheResult(BINANCE_TRADE, instrument, RtdFields.LAST_ID, stream.LastTradeId.Value);
            if (IsValidSpotTime(stream.TradeTime)) CacheResult(BINANCE_TRADE, instrument, RtdFields.TRADE_TIME, stream.TradeTime.Value.ToLocalTime());
            if (stream.BuyerIsMaker.HasValue) CacheResult(BINANCE_TRADE, instrument, RtdFields.BUYER_IS_MAKER, stream.BuyerIsMaker.Value);
            if (stream.Ignore.HasValue) CacheResult(BINANCE_TRADE, instrument, RtdFields.IGNORE, stream.Ignore.Value);
        }

        private object DecodeTrade(BinanceStreamAggregatedTrade stream, string field)
        {
            switch (field)
            {
                case RtdFields.SYMBOL: return string.IsNullOrEmpty(stream.Symbol) ? SubscriptionManager.UninitializedValue : (object)stream.Symbol;
                case RtdFields.TRADE_ID: return stream.AggregatedTradeId.HasValue ? (object)stream.AggregatedTradeId.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.PRICE: return stream.Price.HasValue ? (object)stream.Price.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.QUANTITY: return stream.Quantity.HasValue ? (object)stream.Quantity.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.FIRST_ID: return stream.FirstTradeId.HasValue ? (object)stream.FirstTradeId.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.LAST_ID: return stream.LastTradeId.HasValue ? (object)stream.LastTradeId.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.TRADE_TIME: return IsValidSpotTime(stream.TradeTime) ? (object)stream.TradeTime.Value.ToLocalTime() : SubscriptionManager.UninitializedValue;
                case RtdFields.BUYER_IS_MAKER: return stream.BuyerIsMaker.HasValue ? (object)stream.BuyerIsMaker.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.IGNORE: return stream.Ignore.HasValue ? (object)stream.Ignore.Value : SubscriptionManager.UninitializedValue;
            }
            return SubscriptionManager.UnsupportedField;
        }

        private object SubscribeTrade(string origin, string instrument, string field)
        {
            var state = RegisterPath(origin, instrument, field, -1);
            if (state == null) return "ERROR: stream limit reached";
            BinanceStreamAggregatedTrade cached;
            bool launch = false;
            lock (_sync)
            {
                cached = state.Cache as BinanceStreamAggregatedTrade;
                if (state.Cache == null && !state.Pending && !state.Active && state.Subscription == null &&
                    !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            if (cached != null) return DecodeTrade(cached, field);
            if (launch)
            {
                Log.Info("Subscribing Binance trade instrument={0}", instrument);
                LaunchSubscription(state, "aggTrade", () =>
                    socketClient.SubscribeToAggregatedTradesStreamAsync(instrument, stream =>
                    {
                        try
                        {
                            if (_stopped || !IsStateCurrent(state)) return;
                            lock (_sync)
                            {
                                if (!IsStateCurrentLocked(state)) return;
                                state.Cache = stream;
                            }
                            CacheTrade(state.Instrument, stream);
                        }
                        catch (Exception ex)
                        {
                            if (LogThrottle.Allow("binance-callback-error", 60000))
                                Log.Error(ex, "Error processing Binance trade instrument={0}", instrument);
                        }
                    }));
            }
            return SubscriptionManager.UninitializedValue;
        }

        // ---- Candle ---------------------------------------------------------
        private static string IntervalToCanonical(KlineInterval? interval)
        {
            if (!interval.HasValue) return null;
            int index = (int)interval.Value;
            if (index >= 0 && index < KlineIntervals.Length)
                return KlineIntervals[index];
            return interval.Value.ToString();
        }

        private void CacheCandle(string instrument, int interval, BinanceStreamKlineData stream)
        {
            var data = stream.Data;
            if (data == null) return;
            if (!string.IsNullOrEmpty(stream.Symbol)) CacheResult(BINANCE_CANDLE, instrument, RtdFields.SYMBOL, interval, stream.Symbol);
            if (!string.IsNullOrEmpty(stream.Event)) CacheResult(BINANCE_CANDLE, instrument, RtdFields.EVENT, interval, stream.Event);
            if (IsValidSpotTime(stream.EventTime)) CacheResult(BINANCE_CANDLE, instrument, RtdFields.EVENT_TIME, interval, stream.EventTime.Value.ToLocalTime());

            if (data.FirstTrade.HasValue) CacheResult(BINANCE_CANDLE, instrument, RtdFields.FIRST_ID, interval, data.FirstTrade.Value);
            if (data.LastTrade.HasValue) CacheResult(BINANCE_CANDLE, instrument, RtdFields.LAST_ID, interval, data.LastTrade.Value);

            if (data.High.HasValue) CacheResult(BINANCE_CANDLE, instrument, RtdFields.HIGH, interval, data.High.Value);
            if (data.Low.HasValue) CacheResult(BINANCE_CANDLE, instrument, RtdFields.LOW, interval, data.Low.Value);
            if (IsValidSpotTime(data.OpenTime)) CacheResult(BINANCE_CANDLE, instrument, RtdFields.OPEN_TIME, interval, data.OpenTime.Value.ToLocalTime());
            if (data.Open.HasValue) CacheResult(BINANCE_CANDLE, instrument, RtdFields.OPEN, interval, data.Open.Value);
            if (IsValidSpotTime(data.CloseTime)) CacheResult(BINANCE_CANDLE, instrument, RtdFields.CLOSE_TIME, interval, data.CloseTime.Value.ToLocalTime());
            if (data.Close.HasValue) CacheResult(BINANCE_CANDLE, instrument, RtdFields.CLOSE, interval, data.Close.Value);
            if (data.Final.HasValue) CacheResult(BINANCE_CANDLE, instrument, RtdFields.FINAL, interval, data.Final.Value);
            string intervalText = IntervalToCanonical(data.Interval);
            if (!string.IsNullOrEmpty(intervalText))
                CacheResult(BINANCE_CANDLE, instrument, RtdFields.INTERVAL, interval, intervalText);

            if (data.TradeCount.HasValue) CacheResult(BINANCE_CANDLE, instrument, RtdFields.TRADES, interval, data.TradeCount.Value);
            if (data.QuoteAssetVolume.HasValue) CacheResult(BINANCE_CANDLE, instrument, RtdFields.QUOTE_VOL, interval, data.QuoteAssetVolume.Value);
            if (data.Volume.HasValue) CacheResult(BINANCE_CANDLE, instrument, RtdFields.VOL, interval, data.Volume.Value);
            if (data.TakerBuyBaseAssetVolume.HasValue) CacheResult(BINANCE_CANDLE, instrument, RtdFields.TAKE_BUY_VOL, interval, data.TakerBuyBaseAssetVolume.Value);
            if (data.TakerBuyQuoteAssetVolume.HasValue) CacheResult(BINANCE_CANDLE, instrument, RtdFields.TAKE_BUY_QUOTE_VOL, interval, data.TakerBuyQuoteAssetVolume.Value);
        }

        private object DecodeCandle(BinanceStreamKlineData stream, string field)
        {
            var data = stream != null ? stream.Data : null;
            if (data == null) return SubscriptionManager.UninitializedValue;
            switch (field)
            {
                case RtdFields.SYMBOL: return string.IsNullOrEmpty(stream.Symbol) ? SubscriptionManager.UninitializedValue : (object)stream.Symbol;
                case RtdFields.EVENT: return string.IsNullOrEmpty(stream.Event) ? SubscriptionManager.UninitializedValue : (object)stream.Event;
                case RtdFields.EVENT_TIME: return IsValidSpotTime(stream.EventTime) ? (object)stream.EventTime.Value.ToLocalTime() : SubscriptionManager.UninitializedValue;

                case RtdFields.FIRST_ID: return data.FirstTrade.HasValue ? (object)data.FirstTrade.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.LAST_ID: return data.LastTrade.HasValue ? (object)data.LastTrade.Value : SubscriptionManager.UninitializedValue;

                case RtdFields.HIGH: return data.High.HasValue ? (object)data.High.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.LOW: return data.Low.HasValue ? (object)data.Low.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.OPEN: return data.Open.HasValue ? (object)data.Open.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.CLOSE: return data.Close.HasValue ? (object)data.Close.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.OPEN_TIME: return IsValidSpotTime(data.OpenTime) ? (object)data.OpenTime.Value.ToLocalTime() : SubscriptionManager.UninitializedValue;
                case RtdFields.CLOSE_TIME: return IsValidSpotTime(data.CloseTime) ? (object)data.CloseTime.Value.ToLocalTime() : SubscriptionManager.UninitializedValue;
                case RtdFields.FINAL: return data.Final.HasValue ? (object)data.Final.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.INTERVAL:
                    string intervalText = IntervalToCanonical(data.Interval);
                    return string.IsNullOrEmpty(intervalText) ? SubscriptionManager.UninitializedValue : (object)intervalText;

                case RtdFields.TRADES: return data.TradeCount.HasValue ? (object)data.TradeCount.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.QUOTE_VOL: return data.QuoteAssetVolume.HasValue ? (object)data.QuoteAssetVolume.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.VOL: return data.Volume.HasValue ? (object)data.Volume.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.TAKE_BUY_VOL: return data.TakerBuyBaseAssetVolume.HasValue ? (object)data.TakerBuyBaseAssetVolume.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.TAKE_BUY_QUOTE_VOL: return data.TakerBuyQuoteAssetVolume.HasValue ? (object)data.TakerBuyQuoteAssetVolume.Value : SubscriptionManager.UninitializedValue;
            }
            return SubscriptionManager.UnsupportedField;
        }

        private object SubscribeCandle(string origin, string instrument, string field, int interval)
        {
            if (interval < 0 || interval >= KlineIntervals.Length)
                return "ERROR: Invalid interval (expected 0..14)";
            if (!IsValidCandleField(field))
                return "ERROR: Unsupported field";
            var state = RegisterPath(origin, instrument, field, interval);
            if (state == null) return "ERROR: stream limit reached";
            BinanceStreamKlineData cached;
            bool launch = false;
            lock (_sync)
            {
                cached = state.Cache as BinanceStreamKlineData;
                if (state.Cache == null && !state.Pending && !state.Active && state.Subscription == null &&
                    !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            if (cached != null) return DecodeCandle(cached, field);
            if (launch)
            {
                KlineInterval klineInterval = (KlineInterval)interval;
                Log.Info("Subscribing Binance candle instrument={0} interval={1}", instrument, interval);
                LaunchSubscription(state, "kline", () =>
                    socketClient.SubscribeToKlineStreamAsync(instrument, klineInterval, stream =>
                    {
                        try
                        {
                            if (_stopped || !IsStateCurrent(state)) return;
                            lock (_sync)
                            {
                                if (!IsStateCurrentLocked(state)) return;
                                state.Cache = stream;
                            }
                            CacheCandle(state.Instrument, interval, stream);
                        }
                        catch (Exception ex)
                        {
                            if (LogThrottle.Allow("binance-callback-error", 60000))
                                Log.Error(ex, "Error processing Binance candle instrument={0} interval={1}", instrument, interval);
                        }
                    }));
            }
            return SubscriptionManager.UninitializedValue;
        }

        // ---- Legacy 24H -----------------------------------------------------
        private object Subscribe24H(string origin, string instrument, string field)
        {
            var state = RegisterPath(origin, instrument, field, -1);
            if (state == null) return "ERROR: stream limit reached";
            bool launch = false;
            Binance24HPrice cached;
            lock (_sync)
            {
                cached = state.Cache as Binance24HPrice;
                if (state.Cache == null && !state.Pending && !state.Active && state.Subscription == null &&
                    !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            if (cached != null) return Decode24H(cached, field);
            if (launch)
            {
                var task = Task.Run(async () =>
                {
                    string lastError = "unknown";
                    try
                    {
                        if (_stopped || _cts.IsCancellationRequested || !IsStateCurrent(state)) return;
                        using (var client = new BinanceClient())
                        {
                            if (_stopped || _cts.IsCancellationRequested) return;
                            var result = await client.Get24HPriceAsync(instrument).ConfigureAwait(false);
                            if (_stopped || _cts.IsCancellationRequested || !IsStateCurrent(state)) return;
                            if (result != null && result.Success && result.Data != null)
                            {
                                lock (_sync)
                                {
                                    if (!IsStateCurrentLocked(state)) return;
                                    state.Cache = result.Data;
                                    state.Pending = false;
                                    state.Active = true;
                                }
                                Cache24H(state.Instrument, result.Data);
                                Log.Debug("Get24HPrice received instrument={0}", instrument);
                            }
                            else
                            {
                                lastError = result != null && result.Error != null ? result.Error.Message : "no data";
                                FailState(state, "ERROR: 24h request failed", "24h request failed: " + lastError);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (_stopped || _cts.IsCancellationRequested) return;
                        FailState(state, "ERROR: 24h request failed", "24h request exception: " + RtdLog.ErrorText(ex));
                    }
                });
                TrackTask(task);
            }
            return SubscriptionManager.UninitializedValue;
        }

        private void Cache24H(string instrument, Binance24HPrice data)
        {
            if (data == null) return;
            if (!string.IsNullOrEmpty(data.Symbol)) CacheResult(BINANCE_24H, instrument, RtdFields.SYMBOL, data.Symbol);
            if (data.FirstId.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.FIRST_ID, data.FirstId.Value);
            if (data.LastId.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.LAST_ID, data.LastId.Value);
            if (data.QuoteVolume.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.QUOTE_VOL, data.QuoteVolume.Value);
            if (data.Volume.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.VOL, data.Volume.Value);
            if (data.AskPrice.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.ASK, data.AskPrice.Value);
            if (data.AskQuantity.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.ASK_SIZE, data.AskQuantity.Value);
            if (data.BidPrice.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.BID, data.BidPrice.Value);
            if (data.BidQuantity.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.BID_SIZE, data.BidQuantity.Value);
            if (data.LowPrice.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.LOW, data.LowPrice.Value);
            if (data.HighPrice.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.HIGH, data.HighPrice.Value);
            if (data.LastPrice.HasValue)
            {
                CacheResult(BINANCE_24H, instrument, RtdFields.LAST, data.LastPrice.Value);
                CacheResult(BINANCE_24H, instrument, RtdFields.PRICE, data.LastPrice.Value);
            }
            if (data.LastQuantity.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.LAST_SIZE, data.LastQuantity.Value);
            if (data.OpenPrice.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.OPEN, data.OpenPrice.Value);
            if (IsValidSpotTime(data.OpenTime)) CacheResult(BINANCE_24H, instrument, RtdFields.OPEN_TIME, data.OpenTime.Value.ToLocalTime());
            if (data.PreviousClosePrice.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.CLOSE, data.PreviousClosePrice.Value);
            if (IsValidSpotTime(data.CloseTime)) CacheResult(BINANCE_24H, instrument, RtdFields.CLOSE_TIME, data.CloseTime.Value.ToLocalTime());
            if (data.WeightedAveragePrice.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.VWAP, data.WeightedAveragePrice.Value);
            if (data.PriceChangePercent.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.PRICE_PCT, data.PriceChangePercent.Value / 100m);
            if (data.PriceChange.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.PRICE_CHG, data.PriceChange.Value);
            if (data.Trades.HasValue) CacheResult(BINANCE_24H, instrument, RtdFields.TRADES, data.Trades.Value);
            if (data.AskPrice.HasValue && data.BidPrice.HasValue)
                CacheResult(BINANCE_24H, instrument, RtdFields.SPREAD, data.AskPrice.Value - data.BidPrice.Value);
        }

        private object Decode24H(Binance24HPrice data, string field)
        {
            if (data == null) return SubscriptionManager.UninitializedValue;
            switch (field)
            {
                case RtdFields.SYMBOL: return string.IsNullOrEmpty(data.Symbol) ? SubscriptionManager.UninitializedValue : (object)data.Symbol;
                case RtdFields.FIRST_ID: return data.FirstId.HasValue ? (object)data.FirstId.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.LAST_ID: return data.LastId.HasValue ? (object)data.LastId.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.QUOTE_VOL: return data.QuoteVolume.HasValue ? (object)data.QuoteVolume.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.VOL: return data.Volume.HasValue ? (object)data.Volume.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.ASK: return data.AskPrice.HasValue ? (object)data.AskPrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.ASK_SIZE: return data.AskQuantity.HasValue ? (object)data.AskQuantity.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.BID: return data.BidPrice.HasValue ? (object)data.BidPrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.BID_SIZE: return data.BidQuantity.HasValue ? (object)data.BidQuantity.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.LOW: return data.LowPrice.HasValue ? (object)data.LowPrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.HIGH: return data.HighPrice.HasValue ? (object)data.HighPrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.LAST: return data.LastPrice.HasValue ? (object)data.LastPrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.PRICE: return data.LastPrice.HasValue ? (object)data.LastPrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.LAST_SIZE: return data.LastQuantity.HasValue ? (object)data.LastQuantity.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.OPEN: return data.OpenPrice.HasValue ? (object)data.OpenPrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.OPEN_TIME: return IsValidSpotTime(data.OpenTime) ? (object)data.OpenTime.Value.ToLocalTime() : SubscriptionManager.UninitializedValue;
                case RtdFields.CLOSE: return data.PreviousClosePrice.HasValue ? (object)data.PreviousClosePrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.CLOSE_TIME: return IsValidSpotTime(data.CloseTime) ? (object)data.CloseTime.Value.ToLocalTime() : SubscriptionManager.UninitializedValue;
                case RtdFields.VWAP: return data.WeightedAveragePrice.HasValue ? (object)data.WeightedAveragePrice.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.PRICE_PCT: return data.PriceChangePercent.HasValue ? (object)(data.PriceChangePercent.Value / 100m) : SubscriptionManager.UninitializedValue;
                case RtdFields.PRICE_CHG: return data.PriceChange.HasValue ? (object)data.PriceChange.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.TRADES: return data.Trades.HasValue ? (object)data.Trades.Value : SubscriptionManager.UninitializedValue;
                case RtdFields.SPREAD:
                    if (data.AskPrice.HasValue && data.BidPrice.HasValue)
                        return data.AskPrice.Value - data.BidPrice.Value;
                    return SubscriptionManager.UninitializedValue;
                default: return SubscriptionManager.UnsupportedField;
            }
        }

        // ---- DRIFT (periodic refresh; errors are not cached forever) ---------
        private object SubscribeDrift(string origin, string instrument, string field)
        {
            var state = RegisterPath(origin, instrument, field, -1);
            if (state == null) return "ERROR: stream limit reached";
            CancellationTokenSource loopCts = null;
            bool launch = false;
            lock (_sync)
            {
                if (state.LoopCts == null && !_stopped && IsStateCurrentLocked(state))
                {
                    loopCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    state.LoopCts = loopCts;
                    state.Pending = true;
                    launch = true;
                }
                if (state.Cache is decimal) return state.Cache;
                if (!string.IsNullOrEmpty(state.LastError)) return state.LastError;
            }
            if (launch && loopCts != null)
            {
                var captured = loopCts;
                var task = Task.Run(async () => await DriftLoop(state, captured).ConfigureAwait(false));
                TrackTask(task);
            }
            return SubscriptionManager.UninitializedValue;
        }

        private void SetDriftError(StreamState state, string error)
        {
            List<string> paths;
            lock (_sync)
            {
                if (!IsStateCurrentLocked(state) || _stopped) return;
                state.LastError = error;
                state.Pending = false;
                state.Active = false;
                paths = state.Paths.ToList();
            }
            foreach (var path in paths)
            {
                lock (_subMgr) { _subMgr.Set(path, error); }
            }
        }

        private async Task DriftLoop(StreamState state, CancellationTokenSource pcts)
        {
            var token = pcts.Token;
            try
            {
                while (!_stopped && !token.IsCancellationRequested && IsStateCurrent(state))
                {
                    int delayMs = DriftRefreshMs;
                    try
                    {
                        if (_stopped || token.IsCancellationRequested) break;
                        using (var client = new BinanceClient())
                        {
                            if (_stopped || token.IsCancellationRequested) break;
                            var result = await client.GetServerTimeAsync().ConfigureAwait(false);
                            if (_stopped || token.IsCancellationRequested || !IsStateCurrent(state)) break;
                            if (result != null && result.Success && result.Data != default(DateTime))
                            {
                                DateTime server = result.Data.Kind == DateTimeKind.Local
                                    ? result.Data
                                    : result.Data.ToLocalTime();
                                DateTime after = DateTime.Now;
                                TimeSpan drift = after.Subtract(server);
                                decimal seconds = Math.Round((decimal)drift.TotalSeconds, 3, MidpointRounding.AwayFromZero);
                                List<string> paths;
                                lock (_sync)
                                {
                                    if (_stopped || !IsStateCurrentLocked(state)) break;
                                    state.Cache = seconds;
                                    state.Pending = false;
                                    state.Active = true;
                                    state.LastError = null;
                                    state.LastUpdatedUtc = DateTime.UtcNow;
                                    paths = state.Paths.ToList();
                                }
                                foreach (var path in paths)
                                {
                                    lock (_subMgr) { _subMgr.Set(path, seconds); }
                                }
                            }
                            else
                            {
                                string err = result != null && result.Error != null ? result.Error.Message : "no data";
                                if (!_stopped && !token.IsCancellationRequested)
                                {
                                    if (LogThrottle.Allow("binance-drift-warn", 60000))
                                        Log.Warn("GetServerTime failed error={0}", RtdLog.SanitizeOneLine(err, 200));
                                    SetDriftError(state, "ERROR: drift request failed");
                                    delayMs = DriftRetryMs;
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (_stopped || token.IsCancellationRequested) break;
                        if (LogThrottle.Allow("binance-drift-warn", 60000))
                            Log.Warn("GetServerTime exception: {0}", RtdLog.ErrorText(ex));
                        SetDriftError(state, "ERROR: drift request failed");
                        delayMs = DriftRetryMs;
                    }
                    try
                    {
                        await Task.Delay(delayMs, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { break; }
                }
            }
            catch (Exception ex)
            {
                if (!_stopped && !token.IsCancellationRequested)
                    if (LogThrottle.Allow("binance-drift-warn", 60000))
                        Log.Warn("DRIFT loop failed: {0}", RtdLog.ErrorText(ex));
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(state.LoopCts, pcts))
                    {
                        state.LoopCts = null;
                        state.Pending = false;
                    }
                }
                try { pcts.Dispose(); } catch { }
            }
        }

        // ---- Legacy HISTORY (compact scalar per field; tables via UDF) -------
        private object SubscribeHistory(string origin, string instrument, string field, int limit)
        {
            var state = RegisterPath(origin, instrument, field, limit);
            if (state == null) return "ERROR: stream limit reached";
            bool launch = false;
            BinanceRecentTrade[] cached;
            lock (_sync)
            {
                cached = state.Cache as BinanceRecentTrade[];
                if (state.Cache == null && !state.Pending && !state.Active && state.Subscription == null &&
                    !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            if (cached != null)
                return DecodeHistoricTradeField(instrument, cached, field);
            if (launch)
            {
                var task = Task.Run(async () =>
                {
                    try
                    {
                        if (_stopped || _cts.IsCancellationRequested || !IsStateCurrent(state)) return;
                        using (var client = new BinanceClient())
                        {
                            if (_stopped || _cts.IsCancellationRequested) return;
                            var result = await client.GetHistoricalTradesAsync(instrument, limit).ConfigureAwait(false);
                            if (_stopped || _cts.IsCancellationRequested || !IsStateCurrent(state)) return;
                            if (result != null && result.Success && result.Data != null)
                            {
                                Dictionary<string, string> paths;
                                BinanceRecentTrade[] data = result.Data;
                                lock (_sync)
                                {
                                    if (!IsStateCurrentLocked(state)) return;
                                    state.Cache = data;
                                    state.Pending = false;
                                    state.Active = true;
                                    paths = new Dictionary<string, string>(state.PathFields, StringComparer.Ordinal);
                                }
                                foreach (var kv in paths)
                                {
                                    object value = DecodeHistoricTradeField(instrument, data, kv.Value);
                                    lock (_subMgr) { _subMgr.Set(kv.Key, value); }
                                }
                                Log.Debug("GetHistoricalTrades received instrument={0} limit={1} count={2}", instrument, limit, data.Length);
                            }
                            else
                            {
                                string err = result != null && result.Error != null ? result.Error.Message : "no data";
                                FailState(state, "ERROR: history request failed", "history request failed: " + err);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (_stopped || _cts.IsCancellationRequested) return;
                        FailState(state, "ERROR: history request failed", "history request exception: " + RtdLog.ErrorText(ex));
                    }
                });
                TrackTask(task);
            }
            return SubscriptionManager.UninitializedValue;
        }

        private static object DecodeHistoricTradeField(string instrument, BinanceRecentTrade[] arr, string field)
        {
            if (arr == null || arr.Length == 0) return SubscriptionManager.UninitializedValue;
            var data = arr[0];
            switch (field)
            {
                case RtdFields.SYMBOL: return instrument;
                case RtdFields.TRADE_ID: return data.Id;
                case RtdFields.PRICE: return data.Price;
                case RtdFields.QUANTITY: return data.Quantity;
                case RtdFields.TRADE_TIME: return data.Time.ToLocalTime();
                case RtdFields.IS_BEST_MATCH: return data.IsBestMatch;
                case RtdFields.BUYER_IS_MAKER: return data.IsBuyerMaker;
                default: return SubscriptionManager.UnsupportedField;
            }
        }

        // ---- Shared subscribe retry/cleanup ---------------------------------
        private void HandleSubscriptionTerminal(StreamState state, BinanceStreamSubscription subscription, string kind, string reason)
        {
            if (_stopped) return;
            bool current;
            lock (_sync)
            {
                current = IsStateCurrentLocked(state) && ReferenceEquals(state.Subscription, subscription);
            }
            if (!current) return;
            FailState(state, "ERROR: subscribe failed", reason);
        }

        private void StartFirstValueWatchdog(StreamState state, string kind)
        {
            int timeout = Math.Max(50, FirstValueWatchdogMs);
            var token = _cts.Token;
            var task = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(timeout, token).ConfigureAwait(false);
                    if (_stopped || token.IsCancellationRequested) return;
                    bool current;
                    lock (_sync)
                    {
                        current = IsStateCurrentLocked(state) && state.Cache == null;
                    }
                    if (!current) return;
                    FailState(state, "ERROR: subscribe failed",
                        kind + " stream produced no data within " + timeout + "ms (symbol may be invalid/unavailable)");
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (!_stopped) Log.Debug(ex, "First value watchdog failed instrument={0}", state.Instrument);
                }
            });
            TrackTask(task);
        }

        private void LaunchSubscription(StreamState state, string kind,
            Func<Task<CallResult<BinanceStreamSubscription>>> subscribe)
        {
            var task = Task.Run(async () =>
            {
                try
                {
                    if (_stopped || _cts.IsCancellationRequested) return;
                    // Existence check for syntactically valid but non-existent symbols.
                    // Unknown (timeout/rate limit) is NOT treated as valid: retry
                    // with backoff and fail clearly if validation remains unavailable.
                    int validationAttempts = Math.Max(1, ValidationAttempts);
                    bool? symbolCheck = null;
                    for (int validationAttempt = 1; validationAttempt <= validationAttempts; validationAttempt++)
                    {
                        if (_stopped || _cts.IsCancellationRequested) return;
                        try
                        {
                            symbolCheck = await SymbolValidation.CheckAsync("spot", state.Instrument,
                                validationAttempt > 1).ConfigureAwait(false);
                        }
                        catch { symbolCheck = null; }
                        if (_stopped || _cts.IsCancellationRequested) return;
                        if (symbolCheck.HasValue) break;
                        if (validationAttempt < validationAttempts)
                        {
                            int validationDelay = Math.Max(50, ValidationRetryDelayMs) * validationAttempt;
                            if (_cts.Token.WaitHandle.WaitOne(validationDelay)) return;
                        }
                    }
                    if (_stopped || _cts.IsCancellationRequested) return;
                    if (symbolCheck == true)
                    {
                        FailState(state, "ERROR: subscribe failed", "symbol rejected by Binance exchange");
                        return;
                    }
                    if (!symbolCheck.HasValue)
                    {
                        FailState(state, "ERROR: subscribe failed", "symbol validation timed out/unavailable");
                        return;
                    }

                    string lastError = "unknown";
                    int maxAttempts = Math.Max(1, RetryAttempts);
                    for (int attempt = 1; attempt <= maxAttempts; attempt++)
                    {
                        if (_stopped || _cts.IsCancellationRequested) return;
                        if (IsCircuitOpen())
                        {
                            lastError = "stream service temporarily unavailable (circuit open)";
                            break;
                        }
                        bool gateAcquired = false;
                        try
                        {
                            await ConnectGate.WaitAsync(_cts.Token).ConfigureAwait(false);
                            gateAcquired = true;
                            if (_stopped || _cts.IsCancellationRequested) return;
                            var result = await subscribe().ConfigureAwait(false);
                            if (_stopped || _cts.IsCancellationRequested)
                            {
                                if (result != null && result.Data != null)
                                {
                                    try { socketClient.UnsubscribeFromStream(result.Data); } catch { }
                                }
                                return;
                            }
                            if (result != null && result.Success && result.Data != null)
                            {
                                RecordConnectSuccess();
                                bool keep;
                                var subscription = result.Data;
                                lock (_sync)
                                {
                                    keep = !_stopped && IsStateCurrentLocked(state);
                                    if (keep)
                                    {
                                        state.Active = true;
                                        state.Pending = false;
                                        state.Subscription = subscription;
                                    }
                                }
                                if (!keep)
                                {
                                    try { socketClient.UnsubscribeFromStream(subscription); } catch { }
                                    Log.Debug("Discarding late Binance {0} subscription instrument={1}", kind, state.Instrument);
                                    return;
                                }
                                subscription.Closed += () =>
                                    HandleSubscriptionTerminal(state, subscription, kind, "stream closed (reconnect failed)");
                                subscription.Error += ex =>
                                {
                                    if (_stopped) return;
                                    if (ex is BinanceStreamException)
                                    {
                                        HandleSubscriptionTerminal(state, subscription, kind,
                                            "stream error: " + RtdLog.SanitizeOneLine(ex.Message, 160));
                                    }
                                    else if (LogThrottle.Allow("binance-socket-error|" + kind, 60000))
                                    {
                                        Log.Warn("Binance {0} socket error instrument={1}: {2}",
                                            kind, state.Instrument, RtdLog.SanitizeOneLine(ex != null ? ex.Message : "unknown", 160));
                                    }
                                };
                                Log.Info("Binance {0} subscribed instrument={1}", kind, state.Instrument);
                                StartFirstValueWatchdog(state, kind);
                                return;
                            }
                            RecordConnectFailure();
                            lastError = result != null && result.Error != null ? result.Error.Message : "no result";
                            if (!_stopped && !_cts.IsCancellationRequested)
                                if (LogThrottle.Allow("binance-retry|" + kind, 60000))
                                    Log.Warn("Binance {0} subscribe attempt={1} failed instrument={2}: {3}",
                                        kind, attempt, state.Instrument, RtdLog.SanitizeOneLine(lastError, 200));
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }
                        catch (Exception ex)
                        {
                            RecordConnectFailure();
                            lastError = RtdLog.ErrorText(ex);
                            if (!_stopped && !_cts.IsCancellationRequested)
                                if (LogThrottle.Allow("binance-retry|" + kind, 60000))
                                    Log.Warn("Binance {0} subscribe attempt={1} exception instrument={2}: {3}",
                                        kind, attempt, state.Instrument, lastError);
                        }
                        finally
                        {
                            if (gateAcquired)
                            {
                                try { ConnectGate.Release(); } catch { }
                            }
                        }
                        if (attempt < maxAttempts)
                        {
                            int delayMs = Math.Max(50, BaseRetryDelayMs) * attempt;
                            if (_cts.Token.WaitHandle.WaitOne(delayMs))
                                return;
                        }
                    }
                    if (_stopped || _cts.IsCancellationRequested) return;
                    FailState(state, "ERROR: subscribe failed", "gave up after " + maxAttempts + " attempts: " + lastError);
                }
                catch (Exception ex)
                {
                    if (!_stopped && !_cts.IsCancellationRequested && LogThrottle.Allow("binance-task-error", 60000))
                        Log.Error(ex, "Binance {0} subscribe task failed instrument={1}", kind, state.Instrument);
                }
            });
            TrackTask(task);
        }
    }
}
