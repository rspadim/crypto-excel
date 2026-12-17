using Binance.Net;
using Binance.Net.Objects;
using CryptoExchange.Net;
using Newtonsoft.Json;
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
            RtdFields.TRADE_TIME, RtdFields.IS_BEST_MATCH, RtdFields.BUYER_IS_MAKER, RtdFields.TRADES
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
            public bool Active;
            public bool Pending;
            public BinanceStreamSubscription Subscription;
            public object Cache;
        }

        private readonly SubscriptionManager _subMgr;
        private readonly object _sync = new object();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly Dictionary<string, StreamState> _states = new Dictionary<string, StreamState>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _pathRefs = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _pathToStream = new Dictionary<string, string>(StringComparer.Ordinal);
        private volatile bool _stopped;
        private BinanceSocketClient socketClient;

        public BinanceAdapter(SubscriptionManager subMgr)
        {
            _subMgr = subMgr;

            string BINANCE_API_KEY = Environment.GetEnvironmentVariable("BINANCE_API_KEY");
            string BINANCE_SECRET = Environment.GetEnvironmentVariable("BINANCE_SECRET");
            CryptoExchange.Net.Authentication.ApiCredentials credentials = null;
            if (!string.IsNullOrEmpty(BINANCE_API_KEY) && !string.IsNullOrEmpty(BINANCE_SECRET))
                credentials = new CryptoExchange.Net.Authentication.ApiCredentials(BINANCE_API_KEY, BINANCE_SECRET);

            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var logWriter = new RtdLogTextWriter("BinanceNet");
            BinanceSocketClient.SetDefaultOptions(new BinanceSocketClientOptions()
            {
                ApiCredentials = credentials,
                LogVerbosity = CryptoExchange.Net.Logging.LogVerbosity.Warning,
                LogWriters = { logWriter }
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
            lock (_sync)
            {
                foreach (var state in _states.Values)
                {
                    state.Active = false;
                    state.Pending = false;
                    state.Subscription = null;
                }
                _states.Clear();
                _pathRefs.Clear();
                _pathToStream.Clear();
            }
            try { socketClient.Dispose(); }
            catch (Exception ex) { Log.Warn(ex, "Binance socket client dispose failed"); }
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
                int refs;
                _pathRefs.TryGetValue(path, out refs);
                _pathRefs[path] = refs + 1;
                StreamState state;
                if (!_states.TryGetValue(key, out state))
                {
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
                state.Paths.Add(path);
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
                        if (state.Paths.Count == 0)
                        {
                            _states.Remove(key);
                            state.Active = false;
                            state.Pending = false;
                            toClose = state.Subscription;
                            state.Subscription = null;
                        }
                    }
                }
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
            BinanceStreamTick cached;
            bool launch = false;
            lock (_sync)
            {
                cached = state.Cache as BinanceStreamTick;
                if (state.Cache == null && !state.Pending && !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            if (cached != null) return DecodeTick(state.Instrument, cached, field);
            if (state.Cache is string) return state.Cache;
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
                            Log.Error(ex, "Error processing Binance ticker instrument={0}", instrument);
                        }
                    }));
            }
            return SubscriptionManager.UninitializedValue;
        }

        private void CacheTick(string instrument, BinanceStreamTick data)
        {
            CacheResult(BINANCE, instrument, RtdFields.SYMBOL, data.Symbol);
            CacheResult(BINANCE, instrument, RtdFields.FIRST_ID, data.FirstTradeId);
            CacheResult(BINANCE, instrument, RtdFields.LAST_ID, data.LastTradeId);
            CacheResult(BINANCE, instrument, RtdFields.QUOTE_VOL, data.TotalTradedQuoteAssetVolume);
            CacheResult(BINANCE, instrument, RtdFields.VOL, data.TotalTradedBaseAssetVolume);

            CacheResult(BINANCE, instrument, RtdFields.ASK, data.BestAskPrice);
            CacheResult(BINANCE, instrument, RtdFields.ASK_SIZE, data.BestAskQuantity);
            CacheResult(BINANCE, instrument, RtdFields.BID, data.BestBidPrice);
            CacheResult(BINANCE, instrument, RtdFields.BID_SIZE, data.BestBidQuantity);

            CacheResult(BINANCE, instrument, RtdFields.LOW, data.LowPrice);
            CacheResult(BINANCE, instrument, RtdFields.HIGH, data.HighPrice);
            CacheResult(BINANCE, instrument, RtdFields.LAST, data.CurrentDayClosePrice);
            CacheResult(BINANCE, instrument, RtdFields.PRICE, data.CurrentDayClosePrice);
            CacheResult(BINANCE, instrument, RtdFields.LAST_SIZE, data.CloseTradesQuantity);
            CacheResult(BINANCE, instrument, RtdFields.OPEN, data.OpenPrice);
            CacheResult(BINANCE, instrument, RtdFields.OPEN_TIME, data.StatisticsOpenTime.ToLocalTime());
            // CLOSE follows BINANCE_24H: previous day close (x), not last price.
            CacheResult(BINANCE, instrument, RtdFields.CLOSE, data.PrevDayClosePrice);
            CacheResult(BINANCE, instrument, RtdFields.CLOSE_TIME, data.StatisticsCloseTime.ToLocalTime());

            CacheResult(BINANCE, instrument, RtdFields.VWAP, data.WeightedAverage);
            CacheResult(BINANCE, instrument, RtdFields.PRICE_PCT, data.PriceChangePercentage / 100);
            CacheResult(BINANCE, instrument, RtdFields.PRICE_CHG, data.PriceChange);
            CacheResult(BINANCE, instrument, RtdFields.TRADES, data.TotalTrades);

            CacheResult(BINANCE, instrument, RtdFields.SPREAD, data.BestAskPrice - data.BestBidPrice);
        }

        private object DecodeTick(string instrument, BinanceStreamTick data, string field)
        {
            switch (field)
            {
                case RtdFields.SYMBOL: return data.Symbol;
                case RtdFields.FIRST_ID: return data.FirstTradeId;
                case RtdFields.LAST_ID: return data.LastTradeId;
                case RtdFields.QUOTE_VOL: return data.TotalTradedQuoteAssetVolume;
                case RtdFields.VOL: return data.TotalTradedBaseAssetVolume;

                case RtdFields.ASK: return data.BestAskPrice;
                case RtdFields.ASK_SIZE: return data.BestAskQuantity;
                case RtdFields.BID: return data.BestBidPrice;
                case RtdFields.BID_SIZE: return data.BestBidQuantity;

                case RtdFields.LOW: return data.LowPrice;
                case RtdFields.HIGH: return data.HighPrice;
                case RtdFields.LAST: return data.CurrentDayClosePrice;
                case RtdFields.PRICE: return data.CurrentDayClosePrice;
                case RtdFields.LAST_SIZE: return data.CloseTradesQuantity;
                case RtdFields.OPEN: return data.OpenPrice;
                case RtdFields.OPEN_TIME: return data.StatisticsOpenTime.ToLocalTime();
                case RtdFields.CLOSE: return data.PrevDayClosePrice;
                case RtdFields.CLOSE_TIME: return data.StatisticsCloseTime.ToLocalTime();

                case RtdFields.VWAP: return data.WeightedAverage;
                case RtdFields.PRICE_PCT: return data.PriceChangePercentage / 100;
                case RtdFields.PRICE_CHG: return data.PriceChange;
                case RtdFields.TRADES: return data.TotalTrades;

                case RtdFields.SPREAD: return data.BestAskPrice - data.BestBidPrice;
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
            var state = RegisterPath(origin, instrument, field, depth);
            BinanceStreamOrderBook cached;
            bool launch = false;
            lock (_sync)
            {
                cached = state.Cache as BinanceStreamOrderBook;
                if (state.Cache == null && !state.Pending && !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            if (cached != null) return DecodeOrderBook(cached, field, depth);
            if (state.Cache is string) return state.Cache;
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
                            Log.Error(ex, "Error processing Binance depth instrument={0}", instrument);
                        }
                    }));
            }
            return SubscriptionManager.UninitializedValue;
        }

        // ---- Trade ----------------------------------------------------------
        private void CacheTrade(string instrument, BinanceStreamAggregatedTrade stream)
        {
            CacheResult(BINANCE_TRADE, instrument, RtdFields.SYMBOL, stream.Symbol);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.TRADE_ID, stream.AggregatedTradeId);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.PRICE, stream.Price);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.QUANTITY, stream.Quantity);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.FIRST_ID, stream.FirstTradeId);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.LAST_ID, stream.LastTradeId);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.TRADE_TIME, stream.TradeTime.ToLocalTime());
            CacheResult(BINANCE_TRADE, instrument, RtdFields.BUYER_IS_MAKER, stream.BuyerIsMaker);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.IGNORE, stream.Ignore);
        }

        private object DecodeTrade(BinanceStreamAggregatedTrade stream, string field)
        {
            switch (field)
            {
                case RtdFields.SYMBOL: return stream.Symbol;
                case RtdFields.TRADE_ID: return stream.AggregatedTradeId;
                case RtdFields.PRICE: return stream.Price;
                case RtdFields.QUANTITY: return stream.Quantity;
                case RtdFields.FIRST_ID: return stream.FirstTradeId;
                case RtdFields.LAST_ID: return stream.LastTradeId;
                case RtdFields.TRADE_TIME: return stream.TradeTime.ToLocalTime();
                case RtdFields.BUYER_IS_MAKER: return stream.BuyerIsMaker;
                case RtdFields.IGNORE: return stream.Ignore;
            }
            return SubscriptionManager.UnsupportedField;
        }

        private object SubscribeTrade(string origin, string instrument, string field)
        {
            var state = RegisterPath(origin, instrument, field, -1);
            BinanceStreamAggregatedTrade cached;
            bool launch = false;
            lock (_sync)
            {
                cached = state.Cache as BinanceStreamAggregatedTrade;
                if (state.Cache == null && !state.Pending && !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            if (cached != null) return DecodeTrade(cached, field);
            if (state.Cache is string) return state.Cache;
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
                            Log.Error(ex, "Error processing Binance trade instrument={0}", instrument);
                        }
                    }));
            }
            return SubscriptionManager.UninitializedValue;
        }

        // ---- Candle ---------------------------------------------------------
        private static string IntervalToCanonical(KlineInterval interval)
        {
            int index = (int)interval;
            if (index >= 0 && index < KlineIntervals.Length)
                return KlineIntervals[index];
            return interval.ToString();
        }

        private void CacheCandle(string instrument, int interval, BinanceStreamKlineData stream)
        {
            var data = stream.Data;
            if (data == null) return;
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.SYMBOL, interval, stream.Symbol);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.EVENT, interval, stream.Event);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.EVENT_TIME, interval, stream.EventTime.ToLocalTime());

            CacheResult(BINANCE_CANDLE, instrument, RtdFields.FIRST_ID, interval, data.FirstTrade);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.LAST_ID, interval, data.LastTrade);

            CacheResult(BINANCE_CANDLE, instrument, RtdFields.HIGH, interval, data.High);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.LOW, interval, data.Low);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.OPEN_TIME, interval, data.OpenTime.ToLocalTime());
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.OPEN, interval, data.Open);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.CLOSE_TIME, interval, data.CloseTime.ToLocalTime());
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.CLOSE, interval, data.Close);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.FINAL, interval, data.Final);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.INTERVAL, interval, IntervalToCanonical(data.Interval));

            CacheResult(BINANCE_CANDLE, instrument, RtdFields.TRADES, interval, data.TradeCount);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.QUOTE_VOL, interval, data.QuoteAssetVolume);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.VOL, interval, data.Volume);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.TAKE_BUY_VOL, interval, data.TakerBuyBaseAssetVolume);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.TAKE_BUY_QUOTE_VOL, interval, data.TakerBuyQuoteAssetVolume);
        }

        private object DecodeCandle(BinanceStreamKlineData stream, string field)
        {
            var data = stream.Data;
            if (data == null) return SubscriptionManager.UninitializedValue;
            switch (field)
            {
                case RtdFields.SYMBOL: return stream.Symbol;
                case RtdFields.EVENT: return stream.Event;
                case RtdFields.EVENT_TIME: return stream.EventTime.ToLocalTime();

                case RtdFields.FIRST_ID: return data.FirstTrade;
                case RtdFields.LAST_ID: return data.LastTrade;

                case RtdFields.HIGH: return data.High;
                case RtdFields.LOW: return data.Low;
                case RtdFields.OPEN: return data.Open;
                case RtdFields.CLOSE: return data.Close;
                case RtdFields.OPEN_TIME: return data.OpenTime.ToLocalTime();
                case RtdFields.CLOSE_TIME: return data.CloseTime.ToLocalTime();
                case RtdFields.FINAL: return data.Final;
                case RtdFields.INTERVAL: return IntervalToCanonical(data.Interval);

                case RtdFields.TRADES: return data.TradeCount;
                case RtdFields.QUOTE_VOL: return data.QuoteAssetVolume;
                case RtdFields.VOL: return data.Volume;
                case RtdFields.TAKE_BUY_VOL: return data.TakerBuyBaseAssetVolume;
                case RtdFields.TAKE_BUY_QUOTE_VOL: return data.TakerBuyQuoteAssetVolume;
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
            BinanceStreamKlineData cached;
            bool launch = false;
            lock (_sync)
            {
                cached = state.Cache as BinanceStreamKlineData;
                if (state.Cache == null && !state.Pending && !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            if (cached != null) return DecodeCandle(cached, field);
            if (state.Cache is string) return state.Cache;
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
            bool launch = false;
            lock (_sync)
            {
                if (state.Cache == null && !state.Pending && !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            object cached = state.Cache;
            if (cached is Binance24HPrice) return Decode24H((Binance24HPrice)cached, field);
            if (cached is string) return cached;
            if (launch)
            {
                Task.Run(async () =>
                {
                    try
                    {
                        using (var client = new BinanceClient())
                        {
                            var result = await client.Get24HPriceAsync(instrument).ConfigureAwait(false);
                            if (_stopped || !IsStateCurrent(state)) return;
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
                                Log.Info("Get24HPrice received instrument={0}", instrument);
                            }
                            else
                            {
                                string err = result != null && result.Error != null ? result.Error.Message : "no data";
                                Log.Warn("Get24HPrice failed instrument={0} error={1}", instrument,
                                    RtdLog.SanitizeOneLine(err, 200));
                                SetStreamError(state, "ERROR: 24h request failed");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Get24HPrice exception instrument={0}: {1}", instrument, RtdLog.ErrorText(ex));
                        if (!_stopped) SetStreamError(state, "ERROR: 24h request failed");
                    }
                });
            }
            return SubscriptionManager.UninitializedValue;
        }

        private void SetStreamError(StreamState state, string error)
        {
            List<string> paths;
            lock (_sync)
            {
                state.Pending = false;
                state.Active = false;
                if (!IsStateCurrentLocked(state)) return;
                state.Cache = error;
                paths = state.Paths.ToList();
            }
            foreach (var path in paths)
            {
                lock (_subMgr) { _subMgr.Set(path, error); }
            }
        }

        private void Cache24H(string instrument, Binance24HPrice data)
        {
            CacheResult(BINANCE_24H, instrument, RtdFields.SYMBOL, data.Symbol ?? instrument);
            CacheResult(BINANCE_24H, instrument, RtdFields.FIRST_ID, data.FirstId);
            CacheResult(BINANCE_24H, instrument, RtdFields.LAST_ID, data.LastId);
            CacheResult(BINANCE_24H, instrument, RtdFields.QUOTE_VOL, data.QuoteVolume);
            CacheResult(BINANCE_24H, instrument, RtdFields.VOL, data.Volume);
            CacheResult(BINANCE_24H, instrument, RtdFields.ASK, data.AskPrice);
            CacheResult(BINANCE_24H, instrument, RtdFields.ASK_SIZE, data.AskQuantity);
            CacheResult(BINANCE_24H, instrument, RtdFields.BID, data.BidPrice);
            CacheResult(BINANCE_24H, instrument, RtdFields.BID_SIZE, data.BidQuantity);
            CacheResult(BINANCE_24H, instrument, RtdFields.LOW, data.LowPrice);
            CacheResult(BINANCE_24H, instrument, RtdFields.HIGH, data.HighPrice);
            CacheResult(BINANCE_24H, instrument, RtdFields.LAST, data.LastPrice);
            CacheResult(BINANCE_24H, instrument, RtdFields.PRICE, data.LastPrice);
            CacheResult(BINANCE_24H, instrument, RtdFields.LAST_SIZE, data.LastQuantity);
            CacheResult(BINANCE_24H, instrument, RtdFields.OPEN, data.OpenPrice);
            CacheResult(BINANCE_24H, instrument, RtdFields.OPEN_TIME, data.OpenTime.ToLocalTime());
            CacheResult(BINANCE_24H, instrument, RtdFields.CLOSE, data.PreviousClosePrice);
            CacheResult(BINANCE_24H, instrument, RtdFields.CLOSE_TIME, data.CloseTime.ToLocalTime());
            CacheResult(BINANCE_24H, instrument, RtdFields.VWAP, data.WeightedAveragePrice);
            CacheResult(BINANCE_24H, instrument, RtdFields.PRICE_PCT, data.PriceChangePercent / 100);
            CacheResult(BINANCE_24H, instrument, RtdFields.PRICE_CHG, data.PriceChange);
            CacheResult(BINANCE_24H, instrument, RtdFields.TRADES, data.Trades);
            CacheResult(BINANCE_24H, instrument, RtdFields.SPREAD, data.AskPrice - data.BidPrice);
        }

        private object Decode24H(Binance24HPrice data, string field)
        {
            switch (field)
            {
                case RtdFields.SYMBOL: return data.Symbol;
                case RtdFields.FIRST_ID: return data.FirstId;
                case RtdFields.LAST_ID: return data.LastId;
                case RtdFields.QUOTE_VOL: return data.QuoteVolume;
                case RtdFields.VOL: return data.Volume;
                case RtdFields.ASK: return data.AskPrice;
                case RtdFields.ASK_SIZE: return data.AskQuantity;
                case RtdFields.BID: return data.BidPrice;
                case RtdFields.BID_SIZE: return data.BidQuantity;
                case RtdFields.LOW: return data.LowPrice;
                case RtdFields.HIGH: return data.HighPrice;
                case RtdFields.LAST: return data.LastPrice;
                case RtdFields.PRICE: return data.LastPrice;
                case RtdFields.LAST_SIZE: return data.LastQuantity;
                case RtdFields.OPEN: return data.OpenPrice;
                case RtdFields.OPEN_TIME: return data.OpenTime.ToLocalTime();
                case RtdFields.CLOSE: return data.PreviousClosePrice;
                case RtdFields.CLOSE_TIME: return data.CloseTime.ToLocalTime();
                case RtdFields.VWAP: return data.WeightedAveragePrice;
                case RtdFields.PRICE_PCT: return data.PriceChangePercent / 100;
                case RtdFields.PRICE_CHG: return data.PriceChange;
                case RtdFields.TRADES: return data.Trades;
                case RtdFields.SPREAD: return data.AskPrice - data.BidPrice;
                default: return SubscriptionManager.UnsupportedField;
            }
        }

        // ---- DRIFT ----------------------------------------------------------
        private object SubscribeDrift(string origin, string instrument, string field)
        {
            var state = RegisterPath(origin, instrument, field, -1);
            bool launch = false;
            lock (_sync)
            {
                if (state.Cache == null && !state.Pending && !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            object cached = state.Cache;
            if (cached is decimal) return cached;
            if (cached is string) return cached;
            if (launch)
            {
                Task.Run(async () =>
                {
                    try
                    {
                        using (var client = new BinanceClient())
                        {
                            var result = await client.GetServerTimeAsync().ConfigureAwait(false);
                            if (_stopped || !IsStateCurrent(state)) return;
                            if (result == null || !result.Success || result.Data == default(DateTime))
                            {
                                string err = result != null && result.Error != null ? result.Error.Message : "no data";
                                Log.Warn("GetServerTime failed instrument={0} error={1}", instrument,
                                    RtdLog.SanitizeOneLine(err, 200));
                                SetStreamError(state, "ERROR: drift request failed");
                                return;
                            }
                            DateTime server = result.Data.Kind == DateTimeKind.Local
                                ? result.Data
                                : result.Data.ToLocalTime();
                            DateTime after = DateTime.Now;
                            TimeSpan drift = after.Subtract(server);
                            decimal seconds = Math.Round((decimal)drift.TotalSeconds, 3, MidpointRounding.AwayFromZero);
                            lock (_sync)
                            {
                                if (!IsStateCurrentLocked(state)) return;
                                state.Cache = seconds;
                                state.Pending = false;
                                state.Active = true;
                            }
                            foreach (var path in SnapshotPaths(state))
                            {
                                lock (_subMgr) { _subMgr.Set(path, seconds); }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("GetServerTime exception instrument={0}: {1}", instrument, RtdLog.ErrorText(ex));
                        if (!_stopped) SetStreamError(state, "ERROR: drift request failed");
                    }
                });
            }
            return SubscriptionManager.UninitializedValue;
        }

        private List<string> SnapshotPaths(StreamState state)
        {
            lock (_sync)
            {
                return state.Paths.ToList();
            }
        }

        // ---- Legacy HISTORY -------------------------------------------------
        private object SubscribeHistory(string origin, string instrument, string field, int limit)
        {
            var state = RegisterPath(origin, instrument, field, limit);
            bool launch = false;
            lock (_sync)
            {
                if (state.Cache == null && !state.Pending && !_stopped && IsStateCurrentLocked(state))
                {
                    state.Pending = true;
                    launch = true;
                }
            }
            object cached = state.Cache;
            if (cached is BinanceRecentTrade[]) return DecodeHistoricTrade(instrument, (BinanceRecentTrade[])cached, field);
            if (cached is string) return cached;
            if (launch)
            {
                Task.Run(async () =>
                {
                    try
                    {
                        using (var client = new BinanceClient())
                        {
                            var result = await client.GetHistoricalTradesAsync(instrument, limit).ConfigureAwait(false);
                            if (_stopped || !IsStateCurrent(state)) return;
                            if (result != null && result.Success && result.Data != null)
                            {
                                List<string> paths;
                                lock (_sync)
                                {
                                    if (!IsStateCurrentLocked(state)) return;
                                    state.Cache = result.Data;
                                    state.Pending = false;
                                    state.Active = true;
                                    paths = state.Paths.ToList();
                                }
                                string encoded = DecodeHistoricTrade(instrument, result.Data, field);
                                foreach (var path in paths)
                                {
                                    lock (_subMgr) { _subMgr.Set(path, encoded); }
                                }
                                Log.Info("GetHistoricalTrades received instrument={0} limit={1} count={2}",
                                    instrument, limit, result.Data.Length);
                            }
                            else
                            {
                                string err = result != null && result.Error != null ? result.Error.Message : "no data";
                                Log.Warn("GetHistoricalTrades failed instrument={0} limit={1} error={2}",
                                    instrument, limit, RtdLog.SanitizeOneLine(err, 200));
                                SetStreamError(state, "ERROR: history request failed");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("GetHistoricalTrades exception instrument={0}: {1}", instrument, RtdLog.ErrorText(ex));
                        if (!_stopped) SetStreamError(state, "ERROR: history request failed");
                    }
                });
            }
            return SubscriptionManager.UninitializedValue;
        }

        private string DecodeHistoricTrade(string instrument, BinanceRecentTrade[] arr, string field)
        {
            object[,] result = new object[arr.Length + 1, 7];

            result[0, 0] = RtdFields.SYMBOL;
            result[0, 1] = RtdFields.TRADE_ID;
            result[0, 2] = RtdFields.PRICE;
            result[0, 3] = RtdFields.QUANTITY;
            result[0, 4] = RtdFields.TRADE_TIME;
            result[0, 5] = RtdFields.IS_BEST_MATCH;
            result[0, 6] = RtdFields.BUYER_IS_MAKER;

            for (int i = 1; i < arr.Length + 1; i++)
            {
                var data = arr[i - 1];
                result[i, 0] = instrument;
                result[i, 1] = data.Id;
                result[i, 2] = data.Price;
                result[i, 3] = data.Quantity;
                result[i, 4] = data.Time.ToLocalTime();
                result[i, 5] = data.IsBestMatch;
                result[i, 6] = data.IsBuyerMaker;
            }
            return JsonConvert.SerializeObject(result, Formatting.None, new JsonSerializerSettings
            {
                Culture = CultureInfo.InvariantCulture
            });
        }

        // ---- Shared subscribe retry/cleanup ---------------------------------
        private void LaunchSubscription(StreamState state, string kind,
            Func<Task<CallResult<BinanceStreamSubscription>>> subscribe)
        {
            Task.Run(async () =>
            {
                try
                {
                    string lastError = "unknown";
                    for (int attempt = 1; attempt <= 3; attempt++)
                    {
                        if (_stopped || _cts.IsCancellationRequested) return;
                        try
                        {
                            var result = await subscribe().ConfigureAwait(false);
                            if (result != null && result.Success && result.Data != null)
                            {
                                bool keep;
                                lock (_sync)
                                {
                                    keep = !_stopped && IsStateCurrentLocked(state);
                                    if (keep)
                                    {
                                        state.Active = true;
                                        state.Pending = false;
                                        state.Subscription = result.Data;
                                    }
                                }
                                if (!keep)
                                {
                                    try { socketClient.UnsubscribeFromStream(result.Data); } catch { }
                                    Log.Debug("Discarding late Binance {0} subscription instrument={1}", kind, state.Instrument);
                                    return;
                                }
                                Log.Info("Binance {0} subscribed instrument={1}", kind, state.Instrument);
                                return;
                            }
                            lastError = result != null && result.Error != null ? result.Error.Message : "no result";
                            Log.Warn("Binance {0} subscribe attempt={1} failed instrument={2}: {3}",
                                kind, attempt, state.Instrument, RtdLog.SanitizeOneLine(lastError, 200));
                        }
                        catch (Exception ex)
                        {
                            lastError = RtdLog.ErrorText(ex);
                            Log.Warn("Binance {0} subscribe attempt={1} exception instrument={2}: {3}",
                                kind, attempt, state.Instrument, lastError);
                        }
                        if (attempt < 3)
                        {
                            if (_cts.Token.WaitHandle.WaitOne(1000 * attempt))
                                return;
                        }
                    }
                    bool current;
                    List<string> paths = null;
                    lock (_sync)
                    {
                        state.Pending = false;
                        state.Active = false;
                        current = !_stopped && IsStateCurrentLocked(state);
                        if (current)
                        {
                            _states.Remove(state.Key);
                            paths = state.Paths.ToList();
                        }
                    }
                    Log.Error("Binance {0} subscribe gave up instrument={1}: {2}",
                        kind, state.Instrument, lastError);
                    if (current && paths != null)
                    {
                        foreach (var path in paths)
                        {
                            lock (_subMgr) { _subMgr.Set(path, "ERROR: subscribe failed"); }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Binance {0} subscribe task failed instrument={1}", kind, state.Instrument);
                }
            });
        }
    }
}
