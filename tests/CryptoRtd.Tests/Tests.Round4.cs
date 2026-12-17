using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.WebSockets;
using System.Reflection;
using System.Threading;
using Binance.Net.Objects;
using CryptoRtd;
using CryptoRtdXll;
using ExcelDna.Integration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static void TestClockIsolatedRefresh()
        {
            Console.WriteLine("=== CLOCK isolated ~1Hz refresh ===");
            int oldInterval = CryptoRtdXllServer.ClockRefreshMs;
            CryptoRtdXllServer.ClockRefreshMs = 60;
            try
            {
                object server = MakeServer();
                object topic = MakeTopic(server, 501);
                string initial = ConnectCore(server, topic, "CLOCK");
                object mgr = Field(server, "_subMgr");
                var timer = typeof(CryptoRtdXllServer).GetMethod("TimerElapsed", BindingFlags.NonPublic | BindingFlags.Instance);
                Check("clock isolated initial value/routes",
                    !initial.StartsWith("ERROR") && ((IDictionary)Field(server, "_routes")).Count == 1 &&
                    object.Equals(PathValue(mgr, "CLOCK"), "<?>"),
                    "initial=" + initial + " value=" + PathValue(mgr, "CLOCK"));

                timer.Invoke(server, new object[] { null });
                object v1 = PathValue(mgr, "CLOCK");
                Check("clock isolated first timer tick publishes DateTime",
                    v1 is DateTime && !(bool)Prop(mgr, "IsDirty"), "v1=" + v1);

                timer.Invoke(server, new object[] { null });
                object v1b = PathValue(mgr, "CLOCK");
                Check("clock isolated throttled within interval", object.Equals(v1, v1b),
                    "v1=" + v1 + " v1b=" + v1b);

                Thread.Sleep(80);
                timer.Invoke(server, new object[] { null });
                object v2 = PathValue(mgr, "CLOCK");
                Check("clock isolated refreshes without other streams/dirty",
                    v2 is DateTime && ((DateTime)v2) > (DateTime)v1 && !(bool)Prop(mgr, "IsDirty"),
                    "v1=" + v1 + " v2=" + v2);

                Thread.Sleep(80);
                timer.Invoke(server, new object[] { null });
                object v3 = PathValue(mgr, "CLOCK");
                Check("clock isolated refreshes repeatedly (~1Hz logic)",
                    v3 is DateTime && ((DateTime)v3) > (DateTime)v2, "v2=" + v2 + " v3=" + v3);

                // Timer single-flight busy flag is respected.
                var busyField = typeof(CryptoRtdXllServer).GetField("_timerBusy", BindingFlags.NonPublic | BindingFlags.Instance);
                busyField.SetValue(server, 1);
                Thread.Sleep(80);
                timer.Invoke(server, new object[] { null });
                Check("clock isolated respects timer busy", object.Equals(PathValue(mgr, "CLOCK"), v3));
                busyField.SetValue(server, 0);

                // Stop flag is respected.
                var stoppingField = typeof(CryptoRtdXllServer).GetField("_stopping", BindingFlags.NonPublic | BindingFlags.Instance);
                stoppingField.SetValue(server, true);
                Thread.Sleep(80);
                timer.Invoke(server, new object[] { null });
                Check("clock isolated respects stop", object.Equals(PathValue(mgr, "CLOCK"), v3));
                stoppingField.SetValue(server, false);

                Check("clock extra args still rejected",
                    ConnectCore(server, MakeTopic(server, 502), "CLOCK", "x").StartsWith("ERROR: Expected"));
            }
            finally
            {
                CryptoRtdXllServer.ClockRefreshMs = oldInterval;
            }
        }

        static object CreateFuturesBookState(object adapter, string key, string symbol, out Func<JObject, bool> handler)
        {
            var stateType = typeof(BinanceFuturesAdapter).GetNestedType("SocketState", BindingFlags.NonPublic);
            object state = Activator.CreateInstance(stateType, true);
            stateType.GetField("Key").SetValue(state, key);
            string path = SubscriptionManager.FormatPath("BINANCE_FUTURES", string.Empty, symbol, "BID");
            handler = msg => (bool)Call(adapter, "HandleBookTicker", "BINANCE_FUTURES", symbol, msg);
            stateType.GetField("Handler").SetValue(state, handler);
            var paths = (HashSet<string>)stateType.GetField("Paths").GetValue(state);
            paths.Add(path);
            ((IDictionary)Field(adapter, "_socketStates"))[key] = state;
            ((IDictionary)Field(adapter, "_pathRefs"))[path] = 1;
            ((IDictionary)Field(adapter, "_pathToSocket"))[path] = key;
            return state;
        }

        static void TestFuturesErrorCloseUnknownFrames()
        {
            Console.WriteLine("=== futures error/close/unknown frames + WebSocket remote close ===");
            var mgr = new SubscriptionManager();
            var adapter = new BinanceFuturesAdapter(mgr);
            Func<JObject, bool> handler;

            // Valid bookTicker frame still updates normally.
            object stateOk = CreateFuturesBookState(adapter, "usdm:book:BTCUSDT", "BTCUSDT", out handler);
            string pathOk = "BINANCE_FUTURES//BTCUSDT/BID";
            Sub(mgr, 1, "BINANCE_FUTURES", "BTCUSDT", "BID");
            Call(adapter, "HandleSocketMessage", stateOk, handler,
                JObject.Parse("{\"e\":\"bookTicker\",\"s\":\"BTCUSDT\",\"b\":\"60000.1\",\"B\":\"1\",\"a\":\"60000.2\",\"A\":\"1\"}"));
            Check("futures valid frame still updates", (decimal)PathValue(mgr, pathOk) == 60000.1m &&
                ((IDictionary)Field(adapter, "_socketStates")).Count == 1, "value=" + PathValue(mgr, pathOk));

            // Error frame publishes ERROR: subscribe failed and clears state/paths.
            object stateErr = CreateFuturesBookState(adapter, "usdm:book:ETHUSDT", "ETHUSDT", out handler);
            string pathErr = "BINANCE_FUTURES//ETHUSDT/BID";
            Sub(mgr, 2, "BINANCE_FUTURES", "ETHUSDT", "BID");
            Call(adapter, "HandleSocketMessage", stateErr, handler,
                JObject.Parse("{\"e\":\"error\",\"code\":-1121,\"msg\":\"Invalid symbol.\"}"));
            Check("futures error frame publishes short ERROR and clears state",
                object.Equals(PathValue(mgr, pathErr), "ERROR: subscribe failed") &&
                !((IDictionary)Field(adapter, "_socketStates")).Contains("usdm:book:ETHUSDT") &&
                !((IDictionary)Field(adapter, "_pathRefs")).Contains(pathErr) &&
                !((IDictionary)Field(adapter, "_pathToSocket")).Contains(pathErr),
                "value=" + PathValue(mgr, pathErr));
            // Repeated/late frame after state removal is a no-op (no loop/spam).
            Call(adapter, "HandleSocketMessage", stateErr, handler,
                JObject.Parse("{\"e\":\"error\",\"code\":-1121,\"msg\":\"Invalid symbol.\"}"));
            Check("futures duplicate error frame after cleanup is no-op",
                object.Equals(PathValue(mgr, pathErr), "ERROR: subscribe failed") &&
                !((IDictionary)Field(adapter, "_socketStates")).Contains("usdm:book:ETHUSDT"));

            // Unknown event frame (invalid stream) also fails clearly and clears state.
            object stateUnknown = CreateFuturesBookState(adapter, "usdm:book:SOLUSDT", "SOLUSDT", out handler);
            string pathUnknown = "BINANCE_FUTURES//SOLUSDT/BID";
            Sub(mgr, 3, "BINANCE_FUTURES", "SOLUSDT", "BID");
            Call(adapter, "HandleSocketMessage", stateUnknown, handler, JObject.Parse("{\"e\":\"unknownEvent\",\"x\":1}"));
            Check("futures unknown frame publishes short ERROR and clears state",
                object.Equals(PathValue(mgr, pathUnknown), "ERROR: subscribe failed") &&
                !((IDictionary)Field(adapter, "_socketStates")).Contains("usdm:book:SOLUSDT") &&
                !((IDictionary)Field(adapter, "_pathRefs")).Contains(pathUnknown),
                "value=" + PathValue(mgr, pathUnknown));

            // Non-object payload fails clearly too.
            object stateBad = CreateFuturesBookState(adapter, "usdm:book:ADAUSDT", "ADAUSDT", out handler);
            string pathBad = "BINANCE_FUTURES//ADAUSDT/BID";
            Sub(mgr, 4, "BINANCE_FUTURES", "ADAUSDT", "BID");
            Call(adapter, "HandleSocketMessage", stateBad, handler, (JObject)null);
            Check("futures non-object frame publishes short ERROR and clears state",
                object.Equals(PathValue(mgr, pathBad), "ERROR: subscribe failed") &&
                !((IDictionary)Field(adapter, "_socketStates")).Contains("usdm:book:ADAUSDT"));

            // Remote close frame handler publishes short ERROR and clears state.
            object stateClosed = CreateFuturesBookState(adapter, "usdm:book:XRPUSDT", "XRPUSDT", out handler);
            string pathClosed = "BINANCE_FUTURES//XRPUSDT/BID";
            Sub(mgr, 5, "BINANCE_FUTURES", "XRPUSDT", "BID");
            Call(adapter, "HandleRemoteClosed", stateClosed,
                new WebSocketClosedEventArgs(WebSocketCloseStatus.PolicyViolation, "invalid stream"));
            Check("futures remote close publishes short ERROR and clears state",
                object.Equals(PathValue(mgr, pathClosed), "ERROR: subscribe failed") &&
                !((IDictionary)Field(adapter, "_socketStates")).Contains("usdm:book:XRPUSDT") &&
                !((IDictionary)Field(adapter, "_pathRefs")).Contains(pathClosed),
                "value=" + PathValue(mgr, pathClosed));

            // WebSocketClientBase fires RemoteClosed on an actual close frame (local RFC6455 server).
            using (var server = new WsTestServer { CloseOnConnect = true })
            {
                var client = new RawWebSocketClient(new Uri(server.Url));
                var closed = new ManualResetEventSlim(false);
                WebSocketCloseStatus? status = null;
                string description = null;
                client.RemoteClosed += (s, e) =>
                {
                    status = e.Status;
                    description = e.Description;
                    closed.Set();
                };
                try
                {
                    client.Start();
                    bool fired = closed.Wait(3000);
                    Check("WebSocket RemoteClosed event fires on server close frame",
                        fired && status.HasValue && description != null && description.Contains("policy"),
                        "fired=" + fired + " status=" + status + " desc=" + description);
                }
                finally
                {
                    try { client.ClosePermanently(); } catch { }
                }
            }
            adapter.Stop();
        }

        static void TestLegacy24HPartialPayload()
        {
            Console.WriteLine("=== legacy BINANCE_24H partial payload/alignment ===");
            var mgr = new SubscriptionManager();
            var adapter = new BinanceAdapter(mgr);
            string[] fields = { "SYMBOL","FIRST_ID","LAST_ID","QUOTE_VOL","VOL","ASK","ASK_SIZE","BID","BID_SIZE","LOW","HIGH","LAST","PRICE","LAST_SIZE","OPEN","OPEN_TIME","CLOSE","CLOSE_TIME","VWAP","PRICE%","PRICE_CHANGE","TRADES","SPREAD" };
            int id = 1;
            foreach (var f in fields) Sub(mgr, id++, "BINANCE_24H", "BTCUSDT", f);
            var settings = new JsonSerializerSettings { DateTimeZoneHandling = DateTimeZoneHandling.Utc };
            var partial = JsonConvert.DeserializeObject<Binance24HPrice>(
                "{\"symbol\":\"BTCUSDT\",\"lastPrice\":\"60000.5\",\"priceChangePercent\":\"2.5\"}", settings);
            Call(adapter, "Cache24H", "BTCUSDT", partial);
            var snapP = SnapshotSubs(mgr);
            Func<string, string> snapDesc = key => snapP[key] == null ? "null" : snapP[key].GetType().Name + ":" + snapP[key];
            Check("legacy 24H partial publishes only present fields (no fake 0/1970)",
                object.Equals(snapP["BINANCE_24H//BTCUSDT/SYMBOL"], "BTCUSDT") &&
                snapP["BINANCE_24H//BTCUSDT/LAST"] is decimal && (decimal)snapP["BINANCE_24H//BTCUSDT/LAST"] == 60000.5m &&
                snapP["BINANCE_24H//BTCUSDT/PRICE"] is decimal && (decimal)snapP["BINANCE_24H//BTCUSDT/PRICE"] == 60000.5m &&
                snapP["BINANCE_24H//BTCUSDT/PRICE%"] is decimal && (decimal)snapP["BINANCE_24H//BTCUSDT/PRICE%"] == 0.025m &&
                object.Equals(snapP["BINANCE_24H//BTCUSDT/BID"], "<?>") &&
                object.Equals(snapP["BINANCE_24H//BTCUSDT/SPREAD"], "<?>") &&
                object.Equals(snapP["BINANCE_24H//BTCUSDT/OPEN"], "<?>") &&
                object.Equals(snapP["BINANCE_24H//BTCUSDT/OPEN_TIME"], "<?>") &&
                object.Equals(snapP["BINANCE_24H//BTCUSDT/CLOSE_TIME"], "<?>") &&
                object.Equals(snapP["BINANCE_24H//BTCUSDT/TRADES"], "<?>"),
                "sym=" + snapDesc("BINANCE_24H//BTCUSDT/SYMBOL") + " last=" + snapDesc("BINANCE_24H//BTCUSDT/LAST") +
                " price=" + snapDesc("BINANCE_24H//BTCUSDT/PRICE") + " pct=" + snapDesc("BINANCE_24H//BTCUSDT/PRICE%") +
                " bid=" + snapDesc("BINANCE_24H//BTCUSDT/BID") + " spread=" + snapDesc("BINANCE_24H//BTCUSDT/SPREAD") +
                " open=" + snapDesc("BINANCE_24H//BTCUSDT/OPEN") + " openTime=" + snapDesc("BINANCE_24H//BTCUSDT/OPEN_TIME") +
                " closeTime=" + snapDesc("BINANCE_24H//BTCUSDT/CLOSE_TIME") + " trades=" + snapDesc("BINANCE_24H//BTCUSDT/TRADES"));
            Check("legacy 24H partial Decode24H missing returns <?>",
                (string)Call(adapter, "Decode24H", partial, "BID") == "<?>" &&
                (string)Call(adapter, "Decode24H", partial, "OPEN_TIME") == "<?>" &&
                (decimal)Call(adapter, "Decode24H", partial, "LAST") == 60000.5m);

            // Full payload: cache and decode align for every 24H field.
            string fullJson = "{\"symbol\":\"BTCUSDT\",\"priceChange\":\"2.5\",\"priceChangePercent\":\"2.5\",\"weightedAvgPrice\":\"59950\",\"prevClosePrice\":\"59000\",\"lastPrice\":\"60000.5\",\"lastQty\":\"0.1\",\"bidPrice\":\"60000.1\",\"bidQty\":\"1.2\",\"askPrice\":\"60001.2\",\"askQty\":\"0.8\",\"openPrice\":\"59000\",\"highPrice\":\"61000\",\"lowPrice\":\"58000\",\"volume\":\"1234.5\",\"quoteVolume\":\"74000000\",\"openTime\":1699913600000,\"closeTime\":1699999999000,\"firstId\":10,\"lastId\":20,\"count\":30}";
            var full = JsonConvert.DeserializeObject<Binance24HPrice>(fullJson, settings);
            Call(adapter, "Cache24H", "BTCUSDT", full);
            var snapF = SnapshotSubs(mgr);
            bool aligned = true;
            string mismatch = "";
            foreach (var f in fields)
            {
                object decoded = Call(adapter, "Decode24H", full, f);
                object cached = snapF["BINANCE_24H//BTCUSDT/" + f];
                if (!object.Equals(cached, decoded))
                {
                    aligned = false;
                    mismatch = f + " cached=" + cached + " decoded=" + decoded;
                    break;
                }
            }
            Check("legacy 24H full payload cache/decode aligned",
                aligned && (decimal)snapF["BINANCE_24H//BTCUSDT/SPREAD"] == 1.1m &&
                (decimal)snapF["BINANCE_24H//BTCUSDT/PRICE%"] == 0.025m &&
                snapF["BINANCE_24H//BTCUSDT/OPEN_TIME"] is DateTime &&
                ((DateTime)snapF["BINANCE_24H//BTCUSDT/OPEN_TIME"]).Kind == DateTimeKind.Local,
                mismatch);
            adapter.UnsubscribeAllStreams();
        }

        static void TestUdfCacheTtlPruneAndTimeout()
        {
            Console.WriteLine("=== UDF cache TTL/LRU prune + bounded wait deadline/timeout ===");
            string initialCfg = InitialConfigPath();
            int oldTtl = CryptoFunctions.CacheIdleTtlMs;
            int oldMax = CryptoFunctions.MaxCacheEntries;
            int oldWait = CryptoFunctions.WaitTimeoutOverrideMsForTests;
            string cfgDir = NewTempDir("udf-r4-cfg");
            string cfgPath = cfgDir + "\\config.json";
            try
            {
                WriteConfig(cfgPath, ConfigJson(cfgDir + "\\logs", "Info", null, null, 100));
                ApplyRtdLogConfig(cfgPath);
                SetAdapterConfig(cfgPath);
                var fakeNow = new DateTime(2026, 2, 1, 10, 0, 0, DateTimeKind.Utc);
                CryptoFunctions.UtcNowForTests = () => fakeNow;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = 0;
                var table = BuildFakeTable(5);
                int calls = 0;
                CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
                {
                    Interlocked.Increment(ref calls);
                    return new CryptoFunctions.HistoryResult { Table = table };
                };

                // Idle TTL expires old entries and allows prune without unbounded growth.
                CryptoFunctions.ResetCacheForTests();
                CryptoFunctions.CacheIdleTtlMs = 1000;
                CryptoFunctions.MaxCacheEntries = 256;
                var t1 = CallHistoryVolatile("BTCUSDT", 10);
                var t2 = CallHistoryVolatile("BTCUSDT", 10);
                Check("udf cache TTL baseline fetch+cache", t1 is object[,] && t2 is object[,] && calls == 1 && CryptoFunctions.CacheCount == 1,
                    "calls=" + calls + " cache=" + CryptoFunctions.CacheCount);
                fakeNow = fakeNow.AddSeconds(2);
                CallHistoryVolatile("ETHUSDT", 10);
                Check("udf cache expired idle entry pruned on next access",
                    calls == 2 && CryptoFunctions.CacheCount == 1, "calls=" + calls + " cache=" + CryptoFunctions.CacheCount);
                CallHistoryVolatile("BTCUSDT", 10);
                Check("udf expired key refetches after prune", calls == 3 && CryptoFunctions.CacheCount == 2,
                    "calls=" + calls + " cache=" + CryptoFunctions.CacheCount);

                // LRU cap holds cache bounded and evicts the least recently used entry.
                CryptoFunctions.ResetCacheForTests();
                CryptoFunctions.CacheIdleTtlMs = 3600000;
                CryptoFunctions.MaxCacheEntries = 3;
                calls = 0;
                fakeNow = new DateTime(2026, 2, 1, 11, 0, 0, DateTimeKind.Utc);
                for (int i = 0; i < 5; i++)
                {
                    fakeNow = fakeNow.AddSeconds(1);
                    CallHistoryVolatile("SYM" + i + "USDT", 10);
                }
                Check("udf cache LRU cap bounds entries", calls == 5 && CryptoFunctions.CacheCount == 3,
                    "calls=" + calls + " cache=" + CryptoFunctions.CacheCount);
                // SYM3 and SYM4 are the most recent; touching SYM2 then adding SYM5 must keep it and evict SYM3.
                int callsBefore = calls;
                CallHistoryVolatile("SYM2USDT", 10); // cached (within cooldown)
                fakeNow = fakeNow.AddSeconds(1);
                CallHistoryVolatile("SYM5USDT", 10); // new fetch; evicts LRU (SYM3)
                Check("udf cache LRU evicts oldest and keeps touched entry",
                    calls == callsBefore + 1 && CryptoFunctions.CacheCount == 3 &&
                    object.Equals(CallHistoryVolatile("SYM2USDT", 10) is object[,], true) && calls == callsBefore + 1,
                    "calls=" + calls + " cache=" + CryptoFunctions.CacheCount);
                CallHistoryVolatile("SYM3USDT", 10);
                Check("udf cache LRU evicted key refetches", calls == callsBefore + 2 && CryptoFunctions.CacheCount == 3,
                    "calls=" + calls + " cache=" + CryptoFunctions.CacheCount);

                // Bounded wait deadline: slow fetch returns #N/A promptly and second waiter doesn't block;
                // background completion still populates cache (single-flight, no duplicate request).
                CryptoFunctions.ResetCacheForTests();
                CryptoFunctions.MaxCacheEntries = 256;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = 120;
                calls = 0;
                fakeNow = new DateTime(2026, 2, 1, 12, 0, 0, DateTimeKind.Utc);
                var gate = new ManualResetEventSlim(false);
                CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
                {
                    Interlocked.Increment(ref calls);
                    gate.Wait(2000);
                    return new CryptoFunctions.HistoryResult { Table = table };
                };
                var sw = Stopwatch.StartNew();
                var timedOut = CallHistoryVolatile("SLOWUSDT", 10);
                sw.Stop();
                long firstMs = sw.ElapsedMilliseconds;
                var sw2 = Stopwatch.StartNew();
                var timedOut2 = CallHistoryVolatile("SLOWUSDT", 10);
                sw2.Stop();
                Check("udf wait deadline timeout returns #N/A without blocking 20s",
                    object.Equals(timedOut, ExcelError.ExcelErrorNA) && firstMs < 700 && calls == 1 &&
                    object.Equals(timedOut2, ExcelError.ExcelErrorNA) && sw2.ElapsedMilliseconds < 200,
                    "firstMs=" + firstMs + " secondMs=" + sw2.ElapsedMilliseconds + " calls=" + calls);
                gate.Set();
                Thread.Sleep(100);
                var afterBg = CallHistoryVolatile("SLOWUSDT", 10);
                Check("udf timed-out fetch completes in background and fills cache single-flight",
                    afterBg is object[,] && calls == 1 && CryptoFunctions.CacheCount == 1,
                    "calls=" + calls + " cache=" + CryptoFunctions.CacheCount + " type=" + (afterBg == null ? "null" : afterBg.GetType().Name));
            }
            finally
            {
                CryptoFunctions.FetchOverrideForTests = null;
                CryptoFunctions.UtcNowForTests = null;
                CryptoFunctions.ResetCacheForTests();
                CryptoFunctions.CacheIdleTtlMs = oldTtl;
                CryptoFunctions.MaxCacheEntries = oldMax;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = oldWait;
                ApplyRtdLogConfig(initialCfg);
                SetAdapterConfig(initialCfg);
            }
        }
    }
}
