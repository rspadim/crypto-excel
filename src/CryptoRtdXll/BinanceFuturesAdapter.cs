using System;
using System.Collections.Generic;
using System.Globalization;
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
    ///   /public  -> depth (<symbol>@depth10)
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

        static readonly HashSet<string> MarkFields = new HashSet<string>
        {
            "MARK_PRICE", "INDEX_PRICE", "FUNDING_RATE", "NEXT_FUNDING_TIME", "SETTLE_PRICE"
        };

        readonly SubscriptionManager _subMgr;
        readonly Dictionary<string, RawWebSocketClient> _sockets = new Dictionary<string, RawWebSocketClient>();
        readonly object _socketsLock = new object();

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

        static bool IsCoinM(string origin)
        {
            return origin == BINANCE_FUTURES_COIN
                || origin == BINANCE_FUTURES_COIN_DEPTH
                || origin == BINANCE_FUTURES_COIN_CANDLE
                || origin == BINANCE_FUTURES_COIN_TRADE;
        }

        public object Subscribe(string origin, string instrument, string field, int num)
        {
            Log.Debug("Subscribe origin={0} instrument={1} field={2} num={3}", origin, instrument, field, num);
            bool coin = IsCoinM(origin);
            string symbol = instrument.ToUpperInvariant();
            string lower = symbol.ToLowerInvariant();

            switch (origin)
            {
                case BINANCE_FUTURES:
                case BINANCE_FUTURES_COIN:
                    if (MarkFields.Contains(field))
                    {
                        string baseUrl = coin ? CoinmMarket : UsdmMarket;
                        string key = (coin ? "coin" : "usdm") + ":mark:" + symbol;
                        EnsureSocket(key, baseUrl + lower + "@markPrice@1s",
                            msg => HandleMarkPrice(origin, symbol, msg));
                    }
                    else
                    {
                        string baseUrl = coin ? CoinmMarket : UsdmMarket;
                        string key = (coin ? "coin" : "usdm") + ":ticker:" + symbol;
                        EnsureSocket(key, baseUrl + lower + "@ticker",
                            msg => HandleTicker(origin, symbol, msg));
                    }
                    break;

                case BINANCE_FUTURES_DEPTH:
                case BINANCE_FUTURES_COIN_DEPTH:
                    {
                        string baseUrl = coin ? CoinmMarket : UsdmPublic;
                        string key = (coin ? "coin" : "usdm") + ":depth:" + symbol;
                        EnsureSocket(key, baseUrl + lower + "@depth10",
                            msg => HandleDepth(origin, symbol, msg));
                        break;
                    }

                case BINANCE_FUTURES_CANDLE:
                case BINANCE_FUTURES_COIN_CANDLE:
                    {
                        int interval = num;
                        if (interval < 0 || interval >= Intervals.Length) interval = 0;
                        string baseUrl = coin ? CoinmMarket : UsdmMarket;
                        string key = (coin ? "coin" : "usdm") + ":kline:" + symbol + ":" + interval;
                        EnsureSocket(key, baseUrl + lower + "@kline_" + Intervals[interval],
                            msg => HandleCandle(origin, symbol, interval, msg));
                        break;
                    }

                case BINANCE_FUTURES_TRADE:
                case BINANCE_FUTURES_COIN_TRADE:
                    {
                        string baseUrl = coin ? CoinmMarket : UsdmMarket;
                        string key = (coin ? "coin" : "usdm") + ":aggTrade:" + symbol;
                        EnsureSocket(key, baseUrl + lower + "@aggTrade",
                            msg => HandleTrade(origin, symbol, msg));
                        break;
                    }

                default:
                    return "Unsupported origin: " + origin;
            }

            return SubscriptionManager.UninitializedValue;
        }

        public void Stop()
        {
            Log.Info("Stopping Binance futures adapter");
            List<RawWebSocketClient> list;
            lock (_socketsLock)
            {
                list = new List<RawWebSocketClient>(_sockets.Values);
                _sockets.Clear();
            }
            foreach (var client in list)
            {
                try { client.Disconnect(); } catch { }
            }
        }

        private void EnsureSocket(string key, string url, Action<JObject> handler)
        {
            lock (_socketsLock)
            {
                if (_sockets.ContainsKey(key))
                {
                    Log.Debug("Futures stream already open key={0}", key);
                    return;
                }

                Log.Info("Opening futures stream key={0} url={1}", key, url);
                var client = new RawWebSocketClient(new Uri(url));
                client.MessageReceived += (sender, e) =>
                {
                    try
                    {
                        var msg = e.Message as JObject;
                        if (msg != null) handler(msg);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Error handling futures stream message key={0}", key);
                    }
                };
                _sockets[key] = client;
                Task.Run(() =>
                {
                    try { client.Start(); }
                    catch (Exception ex) { Log.Error(ex, "Futures stream failed to start key={0} url={1}", key, url); }
                });
            }
        }

        private void HandleTicker(string origin, string symbol, JObject msg)
        {
            if ((string)msg["e"] != "24hrTicker") return;

            decimal bid = Dec(msg["b"]);
            decimal ask = Dec(msg["a"]);

            CacheResult(origin, symbol, "SYMBOL", (string)msg["s"] ?? symbol);
            CacheResult(origin, symbol, "BID", bid);
            CacheResult(origin, symbol, "BID_SIZE", Dec(msg["B"]));
            CacheResult(origin, symbol, "ASK", ask);
            CacheResult(origin, symbol, "ASK_SIZE", Dec(msg["A"]));
            CacheResult(origin, symbol, "LAST", Dec(msg["c"]));
            CacheResult(origin, symbol, "LAST_SIZE", Dec(msg["Q"]));
            CacheResult(origin, symbol, "OPEN", Dec(msg["o"]));
            CacheResult(origin, symbol, "HIGH", Dec(msg["h"]));
            CacheResult(origin, symbol, "LOW", Dec(msg["l"]));
            CacheResult(origin, symbol, "VOL", Dec(msg["v"]));
            CacheResult(origin, symbol, "QUOTE_VOL", Dec(msg["q"]));
            CacheResult(origin, symbol, "VWAP", Dec(msg["w"]));
            CacheResult(origin, symbol, "PRICE_CHANGE", Dec(msg["p"]));
            CacheResult(origin, symbol, "PRICE%", Dec(msg["P"]) / 100m);
            CacheResult(origin, symbol, "TRADES", Long(msg["n"]));
            CacheResult(origin, symbol, "FIRST_ID", Long(msg["F"]));
            CacheResult(origin, symbol, "LAST_ID", Long(msg["L"]));
            CacheResult(origin, symbol, "OPEN_TIME", TimeLocal(msg["O"]));
            CacheResult(origin, symbol, "CLOSE_TIME", TimeLocal(msg["C"]));
            CacheResult(origin, symbol, "SPREAD", ask - bid);
        }

        private void HandleMarkPrice(string origin, string symbol, JObject msg)
        {
            if ((string)msg["e"] != "markPriceUpdate") return;

            CacheResult(origin, symbol, "MARK_PRICE", Dec(msg["p"]));
            CacheResult(origin, symbol, "SETTLE_PRICE", Dec(msg["ap"]));
            CacheResult(origin, symbol, "INDEX_PRICE", Dec(msg["i"]));
            CacheResult(origin, symbol, "FUNDING_RATE", Dec(msg["r"]));
            CacheResult(origin, symbol, "NEXT_FUNDING_TIME", TimeLocal(msg["T"]));
        }

        private void HandleDepth(string origin, string symbol, JObject msg)
        {
            var bids = msg["b"] as JArray;
            var asks = msg["a"] as JArray;

            if (bids != null)
            {
                for (int i = 0; i < bids.Count; i++)
                {
                    var level = bids[i] as JArray;
                    if (level == null || level.Count < 2) continue;
                    CacheResult(origin, symbol, "BID_DEPTH", i, Dec(level[0]));
                    CacheResult(origin, symbol, "BID_DEPTH_SIZE", i, Dec(level[1]));
                }
            }
            if (asks != null)
            {
                for (int i = 0; i < asks.Count; i++)
                {
                    var level = asks[i] as JArray;
                    if (level == null || level.Count < 2) continue;
                    CacheResult(origin, symbol, "ASK_DEPTH", i, Dec(level[0]));
                    CacheResult(origin, symbol, "ASK_DEPTH_SIZE", i, Dec(level[1]));
                }
            }
        }

        private void HandleCandle(string origin, string symbol, int interval, JObject msg)
        {
            if ((string)msg["e"] != "kline") return;
            var k = msg["k"] as JObject;
            if (k == null) return;

            CacheResult(origin, symbol, "SYMBOL", interval, (string)msg["s"] ?? symbol);
            CacheResult(origin, symbol, "EVENT", interval, (string)msg["e"]);
            CacheResult(origin, symbol, "EVENT_TIME", interval, TimeLocal(msg["E"]));
            CacheResult(origin, symbol, "FIRST_ID", interval, Long(k["f"]));
            CacheResult(origin, symbol, "LAST_ID", interval, Long(k["L"]));
            CacheResult(origin, symbol, "OPEN_TIME", interval, TimeLocal(k["t"]));
            CacheResult(origin, symbol, "CLOSE_TIME", interval, TimeLocal(k["T"]));
            CacheResult(origin, symbol, "OPEN", interval, Dec(k["o"]));
            CacheResult(origin, symbol, "HIGH", interval, Dec(k["h"]));
            CacheResult(origin, symbol, "LOW", interval, Dec(k["l"]));
            CacheResult(origin, symbol, "CLOSE", interval, Dec(k["c"]));
            CacheResult(origin, symbol, "FINAL", interval, Bool(k["x"]));
            CacheResult(origin, symbol, "INTERVAL", interval, (string)k["i"] ?? Intervals[interval]);
            CacheResult(origin, symbol, "TRADES", interval, Long(k["n"]));
            CacheResult(origin, symbol, "QUOTE_VOL", interval, Dec(k["q"]));
            CacheResult(origin, symbol, "VOL", interval, Dec(k["v"]));
            CacheResult(origin, symbol, "TAKE_BUY_VOL", interval, Dec(k["V"]));
            CacheResult(origin, symbol, "TAKE_BUY_QUOTE_VOL", interval, Dec(k["Q"]));
        }

        private void HandleTrade(string origin, string symbol, JObject msg)
        {
            if ((string)msg["e"] != "aggTrade") return;

            CacheResult(origin, symbol, "SYMBOL", (string)msg["s"] ?? symbol);
            CacheResult(origin, symbol, "TRADE_ID", Long(msg["a"]));
            CacheResult(origin, symbol, "PRICE", Dec(msg["p"]));
            CacheResult(origin, symbol, "QUANTITY", Dec(msg["q"]));
            CacheResult(origin, symbol, "FIRST_ID", Long(msg["f"]));
            CacheResult(origin, symbol, "LAST_ID", Long(msg["l"]));
            CacheResult(origin, symbol, "TRADE_TIME", TimeLocal(msg["T"]));
            CacheResult(origin, symbol, "BUYER_IS_MAKER", Bool(msg["m"]));
            CacheResult(origin, symbol, "EVENT_TIME", TimeLocal(msg["E"]));
        }

        private void CacheResult(string origin, string instrument, string field, object value)
        {
            lock (_subMgr)
            {
                _subMgr.Set(SubscriptionManager.FormatPath(origin, string.Empty, instrument, field), value);
            }
        }

        private void CacheResult(string origin, string instrument, string field, int num, object value)
        {
            lock (_subMgr)
            {
                _subMgr.Set(SubscriptionManager.FormatPath(origin, string.Empty, instrument, field, num), value);
            }
        }

        private static decimal Dec(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return 0m;
            decimal value;
            return decimal.TryParse(token.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value) ? value : 0m;
        }

        private static long Long(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return 0L;
            long value;
            return long.TryParse(token.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value) ? value : 0L;
        }

        private static bool Bool(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return false;
            bool value;
            return bool.TryParse(token.ToString(), out value) && value;
        }

        private static DateTime TimeLocal(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return DateTime.MinValue;
            long ms;
            if (!long.TryParse(token.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out ms))
                return DateTime.MinValue;
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        }
    }
}
