using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using Binance.Net.Objects;
using CryptoRtd;
using CryptoRtdXll;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static void TestCultureAndSubscriptionManager()
        {
            Console.WriteLine("=== culture pt-BR/UpdatedValue + SubscriptionManager ===");
            var oldCulture = Thread.CurrentThread.CurrentCulture;
            foreach (var cultureName in new[] { "en-US", "pt-BR" })
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo(cultureName);
                Check("culture " + cultureName + " decimal string",
                    MakeUpdate(1, "60968.1") is decimal && (decimal)MakeUpdate(1, "60968.1") == 60968.1m &&
                    MakeUpdate(1, "0.00001234") is decimal && (decimal)MakeUpdate(1, "0.00001234") == 0.00001234m);
                Check("culture " + cultureName + " JValue string",
                    MakeUpdate(1, new JValue("44349.24")) is decimal && (decimal)MakeUpdate(1, new JValue("44349.24")) == 44349.24m);
                Check("culture " + cultureName + " big volumes stay decimal not DateTime",
                    MakeUpdate(1, "1550000000000") is decimal && (decimal)MakeUpdate(1, "1550000000000") == 1550000000000m &&
                    MakeUpdate(1, "1500000000000") is decimal && MakeUpdate(1, "1600000000000") is decimal);
                Check("culture " + cultureName + " explicit DateTime preserved",
                    MakeUpdate(1, new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Local)) is DateTime);
            }
            Thread.CurrentThread.CurrentCulture = oldCulture;

            var mgr = new SubscriptionManager();
            Sub(mgr, 1, "BINANCE", "BTC/USDT", "BID");
            Sub(mgr, 2, "BINANCE", "BTC", "USDT/BID");
            mgr.Set("BINANCE//BTC_USDT/BID", 999m);
            var updates = mgr.GetUpdatedValues();
            Check("SubscriptionManager slash collision isolated",
                updates.Count == 1 && updates[0].TopicId == 1 && (decimal)updates[0].Value == 999m,
                "count=" + updates.Count);
            Sub(mgr, 1, "BINANCE", "ETHUSDT", "BID");
            mgr.Set("BINANCE//BTC_USDT/BID", 111m);
            Check("SubscriptionManager reused TopicId removes old path", mgr.GetUpdatedValues().Count == 0);
            mgr.Set("BINANCE//ETHUSDT/BID", 222m);
            var u2 = mgr.GetUpdatedValues();
            Check("SubscriptionManager reused TopicId new path delivered", u2.Count == 1 && (decimal)u2[0].Value == 222m);
            Sub(mgr, 10, "BINANCE", "SOLUSDT", "BID");
            mgr.GetUpdatedValues();
            mgr.Set("BINANCE//SOLUSDT/BID", 10m);
            mgr.GetUpdatedValues();
            mgr.Set("BINANCE//SOLUSDT/BID", 10m);
            Check("SubscriptionManager equal decimal not dirty", !mgr.IsDirty);
            mgr.Set("BINANCE//SOLUSDT/BID", 11m);
            Check("SubscriptionManager different decimal dirty", mgr.IsDirty);
            Thread.CurrentThread.CurrentCulture = new CultureInfo("pt-BR");
            Check("SubscriptionManager FormatPath invariant", SubscriptionManager.FormatPath("BINANCE_DEPTH", "", "BTCUSDT", "BID_DEPTH", 3) == "BINANCE_DEPTH//BTCUSDT/BID_DEPTH/3");
            Thread.CurrentThread.CurrentCulture = oldCulture;
        }

        static void TestFuturesHandlers()
        {
            Console.WriteLine("=== futures bookTicker/SETTLE/P/defaults/interval/depth ===");
            var mgr = new SubscriptionManager();
            var adapter = new BinanceFuturesAdapter(mgr);
            string origin = "BINANCE_FUTURES";
            string coin = "BINANCE_FUTURES_COIN";
            string[] fields = { "SYMBOL","BID","BID_SIZE","ASK","ASK_SIZE","LAST","LAST_SIZE","OPEN","HIGH","LOW","VOL","QUOTE_VOL","VWAP","PRICE_CHANGE","PRICE%","TRADES","FIRST_ID","LAST_ID","OPEN_TIME","CLOSE_TIME","SPREAD","MARK_PRICE","INDEX_PRICE","FUNDING_RATE","NEXT_FUNDING_TIME","SETTLE_PRICE" };
            int id = 1;
            foreach (var f in fields) Sub(mgr, id++, origin, "BTCUSDT", f);
            Call(adapter, "HandleTicker", origin, "BTCUSDT", JObject.Parse("{\"e\":\"24hrTicker\",\"E\":1700000000000,\"s\":\"BTCUSDT\",\"p\":\"100.50\",\"P\":\"2.50\",\"w\":\"59950.25\",\"c\":\"60000.50\",\"Q\":\"0.100\",\"o\":\"59000.00\",\"h\":\"61000.00\",\"l\":\"58000.00\",\"v\":\"1234.567\",\"q\":\"74000000.12\",\"O\":1699913600000,\"C\":1699999999999,\"F\":10,\"L\":20,\"n\":30}"));
            Call(adapter, "HandleBookTicker", origin, "BTCUSDT", JObject.Parse("{\"e\":\"bookTicker\",\"u\":1,\"s\":\"BTCUSDT\",\"b\":\"60000.10\",\"B\":\"1.20\",\"a\":\"60001.20\",\"A\":\"0.80\",\"T\":1700000000000,\"E\":1700000000001}"));
            Call(adapter, "HandleMarkPrice", origin, "BTCUSDT", JObject.Parse("{\"e\":\"markPriceUpdate\",\"E\":1700000000000,\"s\":\"BTCUSDT\",\"p\":\"60000.12345678\",\"i\":\"59999.87654321\",\"P\":\"60010.00\",\"r\":\"0.00010000\",\"ap\":\"59998.00\",\"T\":1700003600000}"));
            Sub(mgr, id++, coin, "BTCUSD_240927", "FUNDING_RATE");
            Sub(mgr, id++, coin, "BTCUSD_240927", "NEXT_FUNDING_TIME");
            Sub(mgr, id++, coin, "BTCUSD_240927", "SETTLE_PRICE");
            Call(adapter, "HandleMarkPrice", coin, "BTCUSD_240927", JObject.Parse("{\"e\":\"markPriceUpdate\",\"E\":1700000000000,\"s\":\"BTCUSD_240927\",\"p\":\"60000.5\",\"P\":\"60010.0\",\"i\":\"59999.5\",\"r\":\"\",\"T\":0}"));
            var snap = SnapshotSubs(mgr);
            Check("futures BID/ASK/SPREAD from bookTicker",
                (decimal)snap["BINANCE_FUTURES//BTCUSDT/BID"] == 60000.10m &&
                (decimal)snap["BINANCE_FUTURES//BTCUSDT/ASK"] == 60001.20m &&
                (decimal)snap["BINANCE_FUTURES//BTCUSDT/SPREAD"] == 1.10m);
            Check("futures SETTLE_PRICE reads P not ap", (decimal)snap["BINANCE_FUTURES//BTCUSDT/SETTLE_PRICE"] == 60010.00m,
                snap["BINANCE_FUTURES//BTCUSDT/SETTLE_PRICE"] + "");
            Check("futures delivery missing r/T stays <?>",
                (string)snap["BINANCE_FUTURES_COIN//BTCUSD_240927/FUNDING_RATE"] == "<?>" &&
                (string)snap["BINANCE_FUTURES_COIN//BTCUSD_240927/NEXT_FUNDING_TIME"] == "<?>" &&
                (decimal)snap["BINANCE_FUTURES_COIN//BTCUSD_240927/SETTLE_PRICE"] == 60010.0m);

            foreach (var f in new[] { "BID_DEPTH", "BID_DEPTH_SIZE", "ASK_DEPTH", "ASK_DEPTH_SIZE" })
                for (int d = 0; d < 10; d++) Sub(mgr, id++, "BINANCE_FUTURES_DEPTH", "ETHUSDT", f, d);
            Call(adapter, "HandleDepth", "BINANCE_FUTURES_DEPTH", "ETHUSDT", JObject.Parse("{\"e\":\"depthUpdate\",\"s\":\"ETHUSDT\",\"b\":[[\"3000.0\",\"1.0\"],[\"2999.0\",\"2.0\"]],\"a\":[[\"3001.0\",\"1.5\"]]}"));
            Call(adapter, "HandleDepth", "BINANCE_FUTURES_DEPTH", "ETHUSDT", JObject.Parse("{\"e\":\"depthUpdate\",\"s\":\"ETHUSDT\",\"b\":[],\"a\":[]}"));
            var snap2 = SnapshotSubs(mgr);
            Check("futures depth cleared when book empty",
                (string)snap2["BINANCE_FUTURES_DEPTH//ETHUSDT/BID_DEPTH/0"] == "<?>" &&
                (string)snap2["BINANCE_FUTURES_DEPTH//ETHUSDT/ASK_DEPTH/0"] == "<?>");

            Sub(mgr, id++, "BINANCE_FUTURES_CANDLE", "SOLUSDT", "OPEN", 1);
            Sub(mgr, id++, "BINANCE_FUTURES_CANDLE", "SOLUSDT", "FINAL", 1);
            Sub(mgr, id++, "BINANCE_FUTURES_CANDLE", "SOLUSDT", "INTERVAL", 1);
            Call(adapter, "HandleCandle", "BINANCE_FUTURES_CANDLE", "SOLUSDT", 1, JObject.Parse("{\"e\":\"kline\",\"E\":1700000000123,\"s\":\"SOLUSDT\",\"k\":{\"t\":1699999980000,\"T\":1699999999999}}"));
            var snap3 = SnapshotSubs(mgr);
            Check("futures partial kline no fake 0/false/1m",
                (string)snap3["BINANCE_FUTURES_CANDLE//SOLUSDT/OPEN/1"] == "<?>" &&
                (string)snap3["BINANCE_FUTURES_CANDLE//SOLUSDT/FINAL/1"] == "<?>" &&
                (string)snap3["BINANCE_FUTURES_CANDLE//SOLUSDT/INTERVAL/1"] == "<?>");
            Sub(mgr, id++, "BINANCE_FUTURES_CANDLE", "ADAUSDT", "INTERVAL", 7);
            Call(adapter, "HandleCandle", "BINANCE_FUTURES_CANDLE", "ADAUSDT", 7, JObject.Parse("{\"e\":\"kline\",\"E\":1700000000123,\"s\":\"ADAUSDT\",\"k\":{\"t\":1699999980000,\"T\":1699999999999,\"i\":\"4h\",\"o\":\"1\",\"c\":\"2\",\"h\":\"3\",\"l\":\"1\",\"v\":\"4\",\"n\":5,\"x\":true,\"q\":\"8\",\"V\":\"2\",\"Q\":\"4\"}}"));
            Check("futures candle interval canonical", (string)SnapshotSubs(mgr)["BINANCE_FUTURES_CANDLE//ADAUSDT/INTERVAL/7"] == "4h");

            Sub(mgr, id++, "BINANCE_FUTURES_TRADE", "BTCUSDT", "TRADE_ID");
            Call(adapter, "HandleTrade", "BINANCE_FUTURES_TRADE", "BTCUSDT", JObject.Parse("{\"e\":\"aggTrade\",\"E\":1700000000010,\"s\":\"BTCUSDT\",\"a\":123,\"p\":\"60000\",\"q\":\"0.1\",\"f\":1,\"l\":2,\"T\":1700000000000,\"m\":false}"));
            Check("futures TRADE_ID", (long)SnapshotSubs(mgr)["BINANCE_FUTURES_TRADE//BTCUSDT/TRADE_ID"] == 123L);
            Check("futures invalid interval/field rejected",
                ((string)adapter.Subscribe("BINANCE_FUTURES_CANDLE", "BTCUSDT", "CLOSE", 99)).Contains("Invalid interval") &&
                ((string)adapter.Subscribe("BINANCE_FUTURES", "BTCUSDT", "FOO", -1)).Contains("Unsupported field") &&
                ((string)adapter.Subscribe("BINANCE_FUTURES_DEPTH", "BTCUSDT", "BID_DEPTH", 10)).Contains("Invalid depth"));
            adapter.Stop();
        }

        static void TestSpotHandlersAndPartialPayloads()
        {
            Console.WriteLine("=== spot cache/decode/partial payloads ===");
            var mgr = new SubscriptionManager();
            var adapter = new BinanceAdapter(mgr);
            var settings = new JsonSerializerSettings { DateTimeZoneHandling = DateTimeZoneHandling.Utc };
            int id = 1;
            string[] tickFields = { "SYMBOL","FIRST_ID","LAST_ID","QUOTE_VOL","VOL","ASK","ASK_SIZE","BID","BID_SIZE","LOW","HIGH","LAST","PRICE","LAST_SIZE","OPEN","OPEN_TIME","CLOSE","CLOSE_TIME","VWAP","PRICE%","PRICE_CHANGE","TRADES","SPREAD" };
            foreach (var f in tickFields) Sub(mgr, id++, "BINANCE", "BTCUSDT", f);
            var tick = JsonConvert.DeserializeObject<BinanceStreamTick>(
                "{\"e\":\"24hrTicker\",\"E\":1700000000000,\"s\":\"BTCUSDT\",\"p\":\"100.50\",\"P\":\"2.50\",\"w\":\"59950.25\",\"x\":\"59000.00\",\"c\":\"60000.50\",\"Q\":\"0.100\",\"b\":\"60000.10\",\"B\":\"1.20\",\"a\":\"60001.20\",\"A\":\"0.80\",\"o\":\"59000.00\",\"h\":\"61000.00\",\"l\":\"58000.00\",\"v\":\"1234.567\",\"q\":\"74000000.12\",\"O\":1699913600000,\"C\":1699999999999,\"F\":10,\"L\":20,\"n\":30}",
                settings);
            Call(adapter, "CacheTick", "BTCUSDT", tick);
            var snap = SnapshotSubs(mgr);
            Check("spot CLOSE PrevDayClosePrice", (decimal)snap["BINANCE//BTCUSDT/CLOSE"] == 59000.00m && (decimal)snap["BINANCE//BTCUSDT/LAST"] == 60000.50m);
            foreach (var kv in snap)
            {
                var field = kv.Key.Substring(kv.Key.LastIndexOf('/') + 1);
                object dv = Call(adapter, "DecodeTick", tick, field);
                if (!object.Equals(kv.Value, dv)) Check("spot Cache/Decode align " + field, false, kv.Value + " vs " + dv);
            }

            // Partial ticker must not publish fake 0/0001/Now.
            var mgrP = new SubscriptionManager();
            var adapterP = new BinanceAdapter(mgrP);
            int pid = 1;
            foreach (var f in new[] { "LAST", "OPEN_TIME", "CLOSE_TIME", "HIGH", "SPREAD", "CLOSE" }) Sub(mgrP, pid++, "BINANCE", "BTCUSDT", f);
            var partialTick = JsonConvert.DeserializeObject<BinanceStreamTick>("{\"e\":\"24hrTicker\",\"s\":\"BTCUSDT\",\"c\":\"60000.50\"}", settings);
            Call(adapterP, "CacheTick", "BTCUSDT", partialTick);
            var snapP = SnapshotSubs(mgrP);
            Check("spot partial ticker only publishes present fields",
                (decimal)snapP["BINANCE//BTCUSDT/LAST"] == 60000.50m &&
                (string)snapP["BINANCE//BTCUSDT/OPEN_TIME"] == "<?>" &&
                (string)snapP["BINANCE//BTCUSDT/CLOSE_TIME"] == "<?>" &&
                (string)snapP["BINANCE//BTCUSDT/HIGH"] == "<?>" &&
                (string)snapP["BINANCE//BTCUSDT/SPREAD"] == "<?>" &&
                (string)snapP["BINANCE//BTCUSDT/CLOSE"] == "<?>");
            Check("spot partial ticker decode absent returns <?>",
                (string)Call(adapterP, "DecodeTick", partialTick, "OPEN_TIME") == "<?>" &&
                (string)Call(adapterP, "DecodeTick", partialTick, "SPREAD") == "<?>");

            // Trade full + partial
            string tradeJson = "{\"e\":\"aggTrade\",\"E\":1700000000010,\"s\":\"BTCUSDT\",\"a\":123,\"p\":\"60000\",\"q\":\"0.1\",\"f\":1,\"l\":2,\"T\":1700000000000,\"m\":true,\"M\":true}";
            var trade = JsonConvert.DeserializeObject<BinanceStreamAggregatedTrade>(tradeJson, settings);
            string[] tradeFields = { "SYMBOL","TRADE_ID","PRICE","QUANTITY","FIRST_ID","LAST_ID","TRADE_TIME","BUYER_IS_MAKER","IGNORE" };
            foreach (var f in tradeFields) Sub(mgr, id++, "BINANCE_TRADE", "BTCUSDT", f);
            Call(adapter, "CacheTrade", "BTCUSDT", trade);
            var snapT = SnapshotSubs(mgr);
            Check("spot trade TRADE_ID cache/decode", (long)snapT["BINANCE_TRADE//BTCUSDT/TRADE_ID"] == 123L && (long)Call(adapter, "DecodeTrade", trade, "TRADE_ID") == 123L);
            foreach (var f in tradeFields)
                if (!object.Equals(snapT["BINANCE_TRADE//BTCUSDT/" + f], Call(adapter, "DecodeTrade", trade, f))) Check("spot trade align " + f, false);
            var mgrPT = new SubscriptionManager();
            var adapterPT = new BinanceAdapter(mgrPT);
            int ptid = 1;
            foreach (var f in new[] { "TRADE_ID", "PRICE", "QUANTITY", "TRADE_TIME" }) Sub(mgrPT, ptid++, "BINANCE_TRADE", "BTCUSDT", f);
            var partialTrade = JsonConvert.DeserializeObject<BinanceStreamAggregatedTrade>("{\"e\":\"aggTrade\",\"s\":\"BTCUSDT\",\"a\":123}", settings);
            Call(adapterPT, "CacheTrade", "BTCUSDT", partialTrade);
            var snapPT = SnapshotSubs(mgrPT);
            Check("spot partial trade only publishes present fields",
                (long)snapPT["BINANCE_TRADE//BTCUSDT/TRADE_ID"] == 123L &&
                (string)snapPT["BINANCE_TRADE//BTCUSDT/PRICE"] == "<?>" &&
                (string)snapPT["BINANCE_TRADE//BTCUSDT/QUANTITY"] == "<?>" &&
                (string)snapPT["BINANCE_TRADE//BTCUSDT/TRADE_TIME"] == "<?>");

            // Candle full + partial
            string klineJson = "{\"e\":\"kline\",\"E\":1700000000123,\"s\":\"BTCUSDT\",\"k\":{\"t\":1699999980000,\"T\":1699999999999,\"s\":\"BTCUSDT\",\"i\":\"15m\",\"f\":1,\"L\":2,\"o\":\"60000.00\",\"c\":\"60001.00\",\"h\":\"60002.00\",\"l\":\"59999.00\",\"v\":\"12.34\",\"n\":5,\"x\":true,\"q\":\"740000.5\",\"V\":\"6.1\",\"Q\":\"366000.2\"}}";
            var kl = JsonConvert.DeserializeObject<BinanceStreamKlineData>(klineJson, settings);
            string[] candleFields = { "SYMBOL","EVENT","EVENT_TIME","FIRST_ID","LAST_ID","HIGH","LOW","OPEN_TIME","OPEN","CLOSE_TIME","CLOSE","FINAL","INTERVAL","TRADES","QUOTE_VOL","VOL","TAKE_BUY_VOL","TAKE_BUY_QUOTE_VOL" };
            foreach (var f in candleFields) Sub(mgr, id++, "BINANCE_CANDLE", "BTCUSDT", f, 3);
            Call(adapter, "CacheCandle", "BTCUSDT", 3, kl);
            var snapC = SnapshotSubs(mgr);
            Check("spot candle INTERVAL canonical 15m", (string)snapC["BINANCE_CANDLE//BTCUSDT/INTERVAL/3"] == "15m");
            foreach (var f in candleFields)
                if (!object.Equals(snapC["BINANCE_CANDLE//BTCUSDT/" + f + "/3"], Call(adapter, "DecodeCandle", kl, f))) Check("spot candle align " + f, false);
            var mgrPC = new SubscriptionManager();
            var adapterPC = new BinanceAdapter(mgrPC);
            int pcid = 1;
            foreach (var f in new[] { "OPEN", "FINAL", "INTERVAL", "OPEN_TIME" }) Sub(mgrPC, pcid++, "BINANCE_CANDLE", "BTCUSDT", f, 1);
            var partialKl = JsonConvert.DeserializeObject<BinanceStreamKlineData>("{\"e\":\"kline\",\"E\":1700000000123,\"s\":\"BTCUSDT\",\"k\":{\"t\":1699999980000,\"T\":1699999999999}}", settings);
            Call(adapterPC, "CacheCandle", "BTCUSDT", 1, partialKl);
            var snapPC = SnapshotSubs(mgrPC);
            Check("spot partial kline no fake 0/false/1m",
                (string)snapPC["BINANCE_CANDLE//BTCUSDT/OPEN/1"] == "<?>" &&
                (string)snapPC["BINANCE_CANDLE//BTCUSDT/FINAL/1"] == "<?>" &&
                (string)snapPC["BINANCE_CANDLE//BTCUSDT/INTERVAL/1"] == "<?>" &&
                snapPC["BINANCE_CANDLE//BTCUSDT/OPEN_TIME/1"] is DateTime);
            Check("spot DecodeCandle missing fields <?>",
                (string)Call(adapterPC, "DecodeCandle", partialKl, "OPEN") == "<?>" &&
                (string)Call(adapterPC, "DecodeCandle", partialKl, "INTERVAL") == "<?>");

            // Depth clear + decode unknown
            var ob = JsonConvert.DeserializeObject<BinanceStreamOrderBook>("{\"lastUpdateId\":123,\"bids\":[[\"60000.10\",\"1.25\"],[\"59999.50\",\"2.50\"]],\"asks\":[[\"60001.20\",\"0.75\"]]}", settings);
            ob.Symbol = "BTCUSDT";
            foreach (var f in new[] { "BID_DEPTH", "BID_DEPTH_SIZE", "ASK_DEPTH", "ASK_DEPTH_SIZE" })
                for (int d = 0; d < 10; d++) Sub(mgr, id++, "BINANCE_DEPTH", "BTCUSDT", f, d);
            Call(adapter, "CacheOrderBook", "BTCUSDT", ob);
            ob.Bids.Clear(); ob.Asks.Clear();
            Call(adapter, "CacheOrderBook", "BTCUSDT", ob);
            var snapD = SnapshotSubs(mgr);
            Check("spot depth cleared when empty book", (string)snapD["BINANCE_DEPTH//BTCUSDT/BID_DEPTH/0"] == "<?>" && (string)snapD["BINANCE_DEPTH//BTCUSDT/ASK_DEPTH/0"] == "<?>");
            Check("spot DecodeOrderBook unknown field <!>", (string)Call(adapter, "DecodeOrderBook", ob, "FOO", 0) == "<!>");

            adapter.UnsubscribeAllStreams();
            adapterP.UnsubscribeAllStreams();
            adapterPT.UnsubscribeAllStreams();
            adapterPC.UnsubscribeAllStreams();
        }

        static void TestCoinbaseHandlersAndErrors()
        {
            Console.WriteLine("=== Coinbase pt-BR/decimal/TIME/errors exact/generic ===");
            var wsSrv = new WsTestServer { SendTickersOnSubscribe = false };
            CoinbaseAdapter.EndpointOverrideForTests = wsSrv.Url;
            var mgr = new SubscriptionManager();
            var adapter = new CoinbaseAdapter(mgr);
            string[] fields = { "BID","BID_SIZE","ASK","ASK_SIZE","LAST","LAST_SIZE","SIDE","OPEN","HIGH","LOW","VOL","VOL_30D","TRADE_ID","TIME","SYMBOL" };
            int id = 1;
            foreach (var f in fields) Sub(mgr, id++, "COINBASE", "BTC-USD", f);
            var oldCulture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = new CultureInfo("pt-BR");
            string ticker = "{\"type\":\"ticker\",\"product_id\":\"BTC-USD\",\"price\":\"60968.10\",\"open_24h\":\"59000.00\",\"volume_24h\":\"12345.678\",\"low_24h\":\"58000.00\",\"high_24h\":\"61000.00\",\"volume_30d\":\"1550000000000\",\"best_bid\":\"60968.00\",\"best_bid_size\":\"0.00001234\",\"best_ask\":\"60968.20\",\"best_ask_size\":\"0.75\",\"side\":\"buy\",\"time\":\"2026-12-16T12:00:00.123456Z\",\"trade_id\":123456789,\"last_size\":\"0.01\"}";
            Call(adapter, "OnMessage", null, new WebSocketMessageEventArgs(JObject.Parse(ticker)));
            var snap = SnapshotSubs(mgr);
            Check("coinbase pt-BR decimal invariant", (decimal)snap["COINBASE//BTC-USD/LAST"] == 60968.10m &&
                (decimal)snap["COINBASE//BTC-USD/BID_SIZE"] == 0.00001234m &&
                (decimal)snap["COINBASE//BTC-USD/VOL_30D"] == 1550000000000m);
            var dt = (DateTime)snap["COINBASE//BTC-USD/TIME"];
            Check("coinbase TIME local", dt.Kind == DateTimeKind.Local);
            var invalidEv = new WebSocketMessageEventArgs(JObject.Parse("{\"type\":\"ticker\",\"product_id\":\"BTC-USD\",\"price\":\"abc\",\"best_bid\":\"1.5\"}"));
            Call(adapter, "OnMessage", null, invalidEv);
            var snapInvalid = SnapshotSubs(mgr);
            Check("coinbase invalid numeric skipped",
                (decimal)snapInvalid["COINBASE//BTC-USD/LAST"] == 60968.10m && (decimal)snapInvalid["COINBASE//BTC-USD/BID"] == 1.5m);
            Thread.CurrentThread.CurrentCulture = oldCulture;
            adapter.Stop();

            // Exact product error matching: CBETH-USD must not invalidate ETH-USD.
            var mgrE = new SubscriptionManager();
            var adapterE = new CoinbaseAdapter(mgrE);
            Sub(mgrE, 1, "COINBASE", "ETH-USD", "BID");
            Sub(mgrE, 2, "COINBASE", "CBETH-USD", "BID");
            adapterE.Subscribe("COINBASE", "ETH-USD", "BID");
            adapterE.Subscribe("COINBASE", "CBETH-USD", "BID");
            Call(adapterE, "OnMessage", null, new WebSocketMessageEventArgs(JObject.Parse("{\"type\":\"error\",\"message\":\"Failed to subscribe\",\"reason\":\"CBETH-USD is not a valid product\"}")));
            var snapE = SnapshotSubs(mgrE);
            Check("coinbase error exact product token only",
                (string)snapE["COINBASE//ETH-USD/BID"] == "<?>" && (string)snapE["COINBASE//CBETH-USD/BID"] == "ERROR: subscribe failed",
                "ETH=" + snapE["COINBASE//ETH-USD/BID"] + " CBETH=" + snapE["COINBASE//CBETH-USD/BID"]);
            adapterE.Stop();

            // Generic error without product_id/reason applies to pending subscribe product.
            var mgrG = new SubscriptionManager();
            var adapterG = new CoinbaseAdapter(mgrG);
            Sub(mgrG, 1, "COINBASE", "BTC-USD", "BID");
            adapterG.Subscribe("COINBASE", "BTC-USD", "BID");
            Call(adapterG, "OnMessage", null, new WebSocketMessageEventArgs(JObject.Parse("{\"type\":\"error\",\"message\":\"Failed to subscribe\",\"reason\":\"\"}")));
            Check("coinbase generic subscribe error invalidates pending", (string)PathValue(mgrG, "COINBASE//BTC-USD/BID") == "ERROR: subscribe failed",
                PathValue(mgrG, "COINBASE//BTC-USD/BID") + "");
            adapterG.Stop();

            // CTS/retry cleanup stress: subscribe/unsubscribe several products rapidly, no leftover CTS/tasks.
            var mgrS = new SubscriptionManager();
            var adapterS = new CoinbaseAdapter(mgrS);
            for (int i = 0; i < 30; i++)
            {
                string product = "TEST" + i + "-USD";
                Sub(mgrS, i + 1, "COINBASE", product, "BID");
                adapterS.Subscribe("COINBASE", product, "BID");
                adapterS.Unsubscribe("COINBASE", product, "BID", -1);
            }
            adapterS.Stop();
            Check("coinbase stress subscribe/unsubscribe clears state",
                ((System.Collections.IDictionary)Field(adapterS, "_productCts")).Count == 0 &&
                ((System.Collections.IDictionary)Field(adapterS, "_retryTasks")).Count == 0 &&
                ((System.Collections.IDictionary)Field(adapterS, "_productPaths")).Count == 0);
            CoinbaseAdapter.EndpointOverrideForTests = null;
            wsSrv.Dispose();
        }
    }
}
