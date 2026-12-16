using System;
using System.Collections.Generic;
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

        readonly SubscriptionManager _subMgr;
        readonly GdaxWebSocketClient _socket;
        readonly HashSet<string> _subscribedProducts = new HashSet<string>();
        readonly object _lock = new object();

        public CoinbaseAdapter(SubscriptionManager subMgr)
        {
            _subMgr = subMgr;
            _socket = new GdaxWebSocketClient(new Uri(Endpoint));
            _socket.MessageReceived += OnMessage;
        }

        public void Start()
        {
            Log.Info("Starting Coinbase adapter endpoint={0}", Endpoint);
            Task.Run(() =>
            {
                try { _socket.Start(); }
                catch (Exception ex) { Log.Error(ex, "Coinbase adapter failed to start"); }
            });
        }

        public void Stop()
        {
            Log.Info("Stopping Coinbase adapter");
            try { _socket.Disconnect(); }
            catch (Exception ex) { Log.Warn(ex, "Coinbase adapter stop error"); }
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
            bool first;
            lock (_lock)
            {
                first = _subscribedProducts.Add(instrument);
            }
            if (first)
            {
                Log.Info("Subscribing Coinbase product={0}", instrument);
                Task.Run(() =>
                {
                    for (int attempt = 0; attempt < 5; attempt++)
                    {
                        try
                        {
                            _socket.SubscribeTickers(instrument);
                            Log.Info("SubscribeTickers sent product={0} attempt={1}", instrument, attempt + 1);
                            return;
                        }
                        catch (Exception ex)
                        {
                            // The feed socket may still be connecting on the first attempt;
                            // CoinbaseAdapter retries after 500 ms. Keep retries at Debug.
                            Log.Debug(ex, "SubscribeTickers failed product={0} attempt={1}", instrument, attempt + 1);
                            Thread.Sleep(500);
                        }
                    }
                    Log.Error("SubscribeTickers gave up product={0} after 5 attempts", instrument);
                });
            }
            return SubscriptionManager.UninitializedValue;
        }

        private void OnMessage(object sender, WebSocketMessageEventArgs e)
        {
            try
            {
                var msg = e.Message as JObject;
                if (msg == null) return;
                if ((string)msg["type"] != "ticker") return;

                string product = ((string)msg["product_id"] ?? string.Empty).ToUpperInvariant();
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

        private void SetField(string product, string field, JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return;
            object value = token is JValue ? ((JValue)token).Value : token.ToString();
            _subMgr.Set(SubscriptionManager.FormatPath(COINBASE, string.Empty, product, field), value);
        }
    }
}
