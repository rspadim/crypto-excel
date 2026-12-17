using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Binance.Net;
using CryptoRtd;
using CryptoRtdXll;
using ExcelDna.Integration;
using Newtonsoft.Json.Linq;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static void TestSymbolValidationAsyncSingleFlightAndConcurrency()
        {
            Console.WriteLine("=== SymbolValidation async/single-flight/connection-limit/cache ===");
            try
            {
                SymbolValidation.CheckOverrideForTests = null;
                SymbolValidation.BaseUrlOverrideForTests = null;
                SymbolValidation.UtcNowForTests = null;
                SymbolValidation.ResetCacheForTests();

                // Force static initialization (connection limit raised) and verify single-flight.
                int overrideCalls = 0;
                var gate = new ManualResetEventSlim(false);
                SymbolValidation.CheckOverrideForTests = (kind, symbol) =>
                {
                    Interlocked.Increment(ref overrideCalls);
                    gate.Wait(2000);
                    return false;
                };
                var sameTasks = Enumerable.Range(0, 20).Select(_ => SymbolValidation.CheckAsync("spot", "BTCUSDT")).ToArray();
                Thread.Sleep(80);
                gate.Set();
                bool allDone = Task.WhenAll(sameTasks).Wait(3000);
                bool allFalse = allDone && sameTasks.All(t => t.Result == false);
                var cachedResult = SymbolValidation.CheckAsync("spot", "BTCUSDT").Result;
                Check("symbol validation single-flight + cache (override)",
                    allFalse && overrideCalls == 1 && cachedResult == false &&
                    ServicePointManager.DefaultConnectionLimit >= 64,
                    "calls=" + overrideCalls + " limit=" + ServicePointManager.DefaultConnectionLimit);

                SymbolValidation.CheckOverrideForTests = null;
                SymbolValidation.ResetCacheForTests();
                using (var server = new HttpTestServer { DelayMs = 300, StatusCode = 200, Body = "{}" })
                {
                    SymbolValidation.BaseUrlOverrideForTests = server.BaseUrl;
                    var fakeNow = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);
                    SymbolValidation.UtcNowForTests = () => fakeNow;

                    var sw = Stopwatch.StartNew();
                    var manyTasks = Enumerable.Range(0, 12)
                        .Select(i => SymbolValidation.CheckAsync("spot", "SYM" + i + "USDT")).ToArray();
                    bool manyDone = Task.WhenAll(manyTasks).Wait(15000);
                    sw.Stop();
                    Check("symbol validation parallel HTTP not serialized by 2 conn/host",
                        manyDone && manyTasks.All(t => t.Result == false) && server.Requests == 12 &&
                        server.MaxActive >= 3 && sw.ElapsedMilliseconds < 8000,
                        "done=" + manyDone + " req=" + server.Requests + " maxActive=" + server.MaxActive + " ms=" + sw.ElapsedMilliseconds);

                    // Same symbol from many cells: only one HTTP request/validation.
                    int before = server.Requests;
                    server.DelayMs = 150;
                    var ethTasks = Enumerable.Range(0, 10).Select(_ => SymbolValidation.CheckAsync("spot", "ETHUSDT")).ToArray();
                    bool ethDone = Task.WhenAll(ethTasks).Wait(3000);
                    Check("symbol validation HTTP single-flight per symbol",
                        ethDone && ethTasks.All(t => t.Result == false) && server.Requests == before + 1,
                        "before=" + before + " after=" + server.Requests);

                    // Definitive invalid cached 10 min; TTL expiry refetches.
                    server.DelayMs = 0;
                    server.StatusCode = 400;
                    server.Body = "{\"code\":-1121,\"msg\":\"Invalid symbol.\"}";
                    int beforeInvalid = server.Requests;
                    var invalid = SymbolValidation.CheckAsync("spot", "BADUSDT").Result;
                    var invalidCached = SymbolValidation.CheckAsync("spot", "BADUSDT").Result;
                    Check("symbol validation HTTP invalid cached",
                        invalid == true && invalidCached == true && server.Requests == beforeInvalid + 1,
                        "val=" + invalid + " req=" + server.Requests);
                    fakeNow = fakeNow.AddMinutes(11);
                    var expired = SymbolValidation.CheckAsync("spot", "BADUSDT").Result;
                    Check("symbol validation definitive cache TTL expires/refetches",
                        expired == true && server.Requests == beforeInvalid + 2,
                        "req=" + server.Requests);

                    // Unknown (500) cached briefly (15 s), then retried.
                    server.StatusCode = 500;
                    server.Body = "server error";
                    int beforeUnknown = server.Requests;
                    var unknown = SymbolValidation.CheckAsync("spot", "ERRUSDT").Result;
                    var unknownCached = SymbolValidation.CheckAsync("spot", "ERRUSDT").Result;
                    Check("symbol validation unknown cached short",
                        unknown == null && unknownCached == null && server.Requests == beforeUnknown + 1,
                        "req=" + server.Requests);
                    fakeNow = fakeNow.AddSeconds(16);
                    server.StatusCode = 200;
                    server.Body = "{}";
                    var recovered = SymbolValidation.CheckAsync("spot", "ERRUSDT").Result;
                    Check("symbol validation unknown retried after short TTL",
                        recovered == false && server.Requests == beforeUnknown + 2,
                        "val=" + recovered + " req=" + server.Requests);
                }
            }
            finally
            {
                SymbolValidation.CheckOverrideForTests = null;
                SymbolValidation.BaseUrlOverrideForTests = null;
                SymbolValidation.UtcNowForTests = null;
                SymbolValidation.ResetCacheForTests();
            }
        }

        static void TestUdfGlobalFetchLimitsAndCompaction()
        {
            Console.WriteLine("=== UDF global fetch limits/backpressure/batch budget/compact cache ===");
            string initialCfg = InitialConfigPath();
            int oldTtl = CryptoFunctions.CacheIdleTtlMs;
            int oldMax = CryptoFunctions.MaxCacheEntries;
            int oldMaxBytes = CryptoFunctions.MaxCacheBytes;
            int oldMaxConc = CryptoFunctions.MaxConcurrentFetches;
            int oldMaxPending = CryptoFunctions.MaxPendingFetches;
            int oldWait = CryptoFunctions.WaitTimeoutOverrideMsForTests;
            string cfgDir = NewTempDir("udf-load-cfg");
            string cfgPath = cfgDir + "\\config.json";
            try
            {
                WriteConfig(cfgPath, ConfigJson(cfgDir + "\\logs", "Info", null, null, 2));
                ApplyRtdLogConfig(cfgPath);
                SetAdapterConfig(cfgPath);
                var fakeNow = new DateTime(2026, 4, 1, 10, 0, 0, DateTimeKind.Utc);
                CryptoFunctions.UtcNowForTests = () => fakeNow;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = 5000;
                CryptoFunctions.CacheIdleTtlMs = 3600000;
                CryptoFunctions.MaxCacheEntries = 128;
                CryptoFunctions.MaxCacheBytes = 16 * 1024 * 1024;
                var table = BuildFakeTable(5);

                // 1) Global fetch concurrency gate.
                CryptoFunctions.MaxConcurrentFetches = 2;
                CryptoFunctions.MaxPendingFetches = 64;
                CryptoFunctions.ResetCacheForTests();
                int active = 0, maxActive = 0, calls = 0;
                CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
                {
                    Interlocked.Increment(ref calls);
                    int a = Interlocked.Increment(ref active);
                    while (true)
                    {
                        int prev = Volatile.Read(ref maxActive);
                        if (a <= prev || Interlocked.CompareExchange(ref maxActive, a, prev) == prev) break;
                    }
                    Thread.Sleep(40);
                    Interlocked.Decrement(ref active);
                    return new CryptoFunctions.HistoryResult { Table = table };
                };
                int okParallel = 0;
                Parallel.For(0, 8, i =>
                {
                    var r = CallHistoryVolatile("LIM" + i + "USDT", 10);
                    if (r is object[,]) Interlocked.Increment(ref okParallel);
                });
                Check("udf global fetch concurrency bounded/parallel safe",
                    calls == 8 && okParallel == 8 && maxActive <= 2 && maxActive == 2,
                    "calls=" + calls + " ok=" + okParallel + " maxActive=" + maxActive);

                // 2) Pending backpressure returns #N/A without starting more requests.
                CryptoFunctions.MaxConcurrentFetches = 1;
                CryptoFunctions.MaxPendingFetches = 2;
                CryptoFunctions.ResetCacheForTests();
                calls = 0;
                int busyErrors = 0, busyOk = 0;
                CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
                {
                    Interlocked.Increment(ref calls);
                    Thread.Sleep(250);
                    return new CryptoFunctions.HistoryResult { Table = table };
                };
                Parallel.For(0, 6, i =>
                {
                    var r = CallHistoryVolatile("BP" + i + "USDT", 10);
                    if (r is object[,]) Interlocked.Increment(ref busyOk);
                    else if (object.Equals(r, ExcelError.ExcelErrorNA)) Interlocked.Increment(ref busyErrors);
                });
                WaitUntil(() => calls == 2 && Volatile.Read(ref active) == 0, 2000);
                Check("udf pending fetch backpressure returns #N/A (bounded requests)",
                    busyErrors >= 4 && calls <= 2 && busyOk + busyErrors == 6,
                    "calls=" + calls + " ok=" + busyOk + " na=" + busyErrors);

                // 3) Batch blocking budget bounds total calculation wait; background fills cache.
                CryptoFunctions.MaxConcurrentFetches = 1;
                CryptoFunctions.MaxPendingFetches = 64;
                CryptoFunctions.ResetCacheForTests();
                calls = 0;
                CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
                {
                    Interlocked.Increment(ref calls);
                    Thread.Sleep(300);
                    return new CryptoFunctions.HistoryResult { Table = table };
                };
                var sw = Stopwatch.StartNew();
                int batchNa = 0;
                for (int i = 0; i < 8; i++)
                {
                    var r = CallHistoryVolatile("BAT" + i + "USDT", 10);
                    if (object.Equals(r, ExcelError.ExcelErrorNA)) batchNa++;
                }
                sw.Stop();
                bool backgroundDone = WaitUntil(() => calls == 8, 4000);
                Check("udf batch blocking budget bounds 30+ distinct keys latency",
                    sw.ElapsedMilliseconds < 2200 && batchNa >= 3 && backgroundDone,
                    "ms=" + sw.ElapsedMilliseconds + " na=" + batchNa + " calls=" + calls);

                // 4) Compact cache + byte cap eviction.
                CryptoFunctions.MaxConcurrentFetches = 4;
                CryptoFunctions.MaxCacheEntries = 128;
                CryptoFunctions.MaxCacheBytes = 2500;
                CryptoFunctions.ResetCacheForTests();
                calls = 0;
                CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
                {
                    Interlocked.Increment(ref calls);
                    return new CryptoFunctions.HistoryResult { Table = table };
                };
                for (int i = 0; i < 6; i++)
                {
                    fakeNow = fakeNow.AddSeconds(1);
                    CallHistoryVolatile("BYTE" + i + "USDT", 10);
                }
                long bytes = CryptoFunctions.CacheBytes;
                Check("udf cache compact + byte cap eviction bounded",
                    calls == 6 && CryptoFunctions.CacheCount <= 3 && bytes <= 2500 && bytes > 0 &&
                    CryptoFunctions.CacheCount < 6,
                    "count=" + CryptoFunctions.CacheCount + " bytes=" + bytes);

                // 5) RtdLog.Shutdown and ServerTerminate clear UDF cache.
                CryptoFunctions.MaxCacheBytes = 16 * 1024 * 1024;
                int beforeClear = CryptoFunctions.CacheCount;
                ApplyRtdLogConfig(cfgPath); // calls RtdLog.Shutdown -> ClearCache
                bool shutdownCleared = CryptoFunctions.CacheCount == 0;
                CryptoFunctions.FetchOverrideForTests = (inst, lim) => new CryptoFunctions.HistoryResult { Table = table };
                CallHistoryVolatile("SRVUSDT", 10);
                bool populated = CryptoFunctions.CacheCount > 0;
                object srv = MakeServer();
                typeof(CryptoRtdXllServer).GetMethod("ServerTerminate", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(srv, null);
                Check("udf cache cleared on RtdLog.Shutdown and ServerTerminate",
                    beforeClear > 0 && shutdownCleared && populated && CryptoFunctions.CacheCount == 0,
                    "before=" + beforeClear + " shutdown=" + shutdownCleared + " populated=" + populated + " after=" + CryptoFunctions.CacheCount);
            }
            finally
            {
                CryptoFunctions.FetchOverrideForTests = null;
                CryptoFunctions.UtcNowForTests = null;
                CryptoFunctions.ResetCacheForTests();
                CryptoFunctions.CacheIdleTtlMs = oldTtl;
                CryptoFunctions.MaxCacheEntries = oldMax;
                CryptoFunctions.MaxCacheBytes = oldMaxBytes;
                CryptoFunctions.MaxConcurrentFetches = oldMaxConc;
                CryptoFunctions.MaxPendingFetches = oldMaxPending;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = oldWait;
                ApplyRtdLogConfig(initialCfg);
                SetAdapterConfig(initialCfg);
            }
        }

        static void TestStreamLimitsAndCircuit()
        {
            Console.WriteLine("=== stream limits + circuit breaker fail-fast ===");
            int oldSpotMax = BinanceAdapter.MaxActiveStreams;
            int oldFutMax = BinanceFuturesAdapter.MaxActiveStreams;
            int oldFutTimeout = BinanceFuturesAdapter.ConnectWatchdogMs;
            int oldFutThreshold = BinanceFuturesAdapter.CircuitBreakerThreshold;
            int oldFutOpen = BinanceFuturesAdapter.CircuitBreakerOpenMs;
            var gate = new ManualResetEventSlim(false);
            try
            {
                SymbolValidation.ResetCacheForTests();
                SymbolValidation.CheckOverrideForTests = (kind, symbol) =>
                {
                    gate.Wait(2000);
                    return false;
                };

                // Spot stream limit (1): first state pending validation, second is rejected cleanly.
                BinanceAdapter.MaxActiveStreams = 1;
                var mgr = new SubscriptionManager();
                var adapter = new BinanceAdapter(mgr);
                var fac = new FakeSocketFactory();
                ((BinanceSocketClient)Field(adapter, "socketClient")).SocketFactory = fac;
                Sub(mgr, 1, "BINANCE", "BTCUSDT", "BID");
                string r1 = (string)adapter.Subscribe("BINANCE", "BTCUSDT", "BID", -1);
                Sub(mgr, 2, "BINANCE", "ETHUSDT", "BID");
                string r2 = (string)adapter.Subscribe("BINANCE", "ETHUSDT", "BID", -1);
                Check("spot stream limit returns clear ERROR and limits states",
                    object.Equals(r1, "<?>") && object.Equals(r2, "ERROR: stream limit reached") &&
                    ((IDictionary)Field(adapter, "_states")).Count == 1,
                    "r1=" + r1 + " r2=" + r2 + " states=" + ((IDictionary)Field(adapter, "_states")).Count);
                gate.Set();
                bool active = WaitUntil(() => fac.Created.Count == 1 &&
                    ((IDictionary)Field(adapter, "_states")).Values.Cast<object>().Any(s => (bool)Field(s, "Active")), 3000);
                Check("spot limit first stream still activates", active && fac.Created.Count == 1,
                    "active=" + active + " sockets=" + fac.Created.Count);
                adapter.UnsubscribeAllStreams();

                // Futures stream limit (1): second distinct socket rejected without refs/state growth.
                gate.Reset();
                SymbolValidation.ResetCacheForTests();
                SymbolValidation.CheckOverrideForTests = (kind, symbol) => { gate.Wait(2000); return false; };
                BinanceFuturesAdapter.MaxActiveStreams = 1;
                var mgrF = new SubscriptionManager();
                var adapterF = new BinanceFuturesAdapter(mgrF);
                Sub(mgrF, 1, "BINANCE_FUTURES", "BTCUSDT", "BID");
                string f1 = (string)adapterF.Subscribe("BINANCE_FUTURES", "BTCUSDT", "BID", -1);
                Sub(mgrF, 2, "BINANCE_FUTURES", "ETHUSDT", "BID");
                string f2 = (string)adapterF.Subscribe("BINANCE_FUTURES", "ETHUSDT", "BID", -1);
                Check("futures stream limit returns clear ERROR and limits states",
                    object.Equals(f1, "<?>") && object.Equals(f2, "ERROR: stream limit reached") &&
                    ((IDictionary)Field(adapterF, "_socketStates")).Count == 1 &&
                    ((IDictionary)Field(adapterF, "_pathRefs")).Count == 1,
                    "f1=" + f1 + " f2=" + f2 + " states=" + ((IDictionary)Field(adapterF, "_socketStates")).Count);
                adapterF.Stop();
                gate.Set();

                // Futures circuit breaker: once open, new stream fails fast with ERROR and no socket.
                SymbolValidation.ResetCacheForTests();
                SymbolValidation.CheckOverrideForTests = (kind, symbol) => false;
                BinanceFuturesAdapter.CircuitBreakerThreshold = 2;
                BinanceFuturesAdapter.CircuitBreakerOpenMs = 5000;
                CallStatic(typeof(BinanceFuturesAdapter), "RecordConnectFailure");
                CallStatic(typeof(BinanceFuturesAdapter), "RecordConnectFailure");
                BinanceFuturesAdapter.MaxActiveStreams = 64;
                var mgrC = new SubscriptionManager();
                var adapterC = new BinanceFuturesAdapter(mgrC);
                Sub(mgrC, 1, "BINANCE_FUTURES", "CIRCUITUSDT", "BID");
                adapterC.Subscribe("BINANCE_FUTURES", "CIRCUITUSDT", "BID", -1);
                bool circuitErr = WaitUntil(() => object.Equals(PathValue(mgrC, "BINANCE_FUTURES//CIRCUITUSDT/BID"), "ERROR: subscribe failed"), 3000);
                Check("futures circuit breaker fails fast with ERROR without socket",
                    circuitErr && ((IDictionary)Field(adapterC, "_socketStates")).Count == 0 &&
                    ((IDictionary)Field(adapterC, "_pathRefs")).Count == 0 &&
                    ((IDictionary)Field(adapterC, "_sockets")).Count == 0,
                    "value=" + PathValue(mgrC, "BINANCE_FUTURES//CIRCUITUSDT/BID"));
                adapterC.Stop();
            }
            finally
            {
                gate.Set();
                CallStatic(typeof(BinanceFuturesAdapter), "RecordConnectSuccess");
                SymbolValidation.CheckOverrideForTests = null;
                SymbolValidation.ResetCacheForTests();
                BinanceAdapter.MaxActiveStreams = oldSpotMax;
                BinanceFuturesAdapter.MaxActiveStreams = oldFutMax;
                BinanceFuturesAdapter.ConnectWatchdogMs = oldFutTimeout;
                BinanceFuturesAdapter.CircuitBreakerThreshold = oldFutThreshold;
                BinanceFuturesAdapter.CircuitBreakerOpenMs = oldFutOpen;
                LogThrottle.ResetForTests();
            }
        }


        static void TestFuturesBookDepthAndRawThrottle()
        {
            Console.WriteLine("=== futures depth5@500ms top-of-book + Raw message coalescing + version ===");
            var ver = typeof(CryptoFunctions).Assembly.GetName().Version;
            Check("assembly version is 1.2.1.0", ver == new Version(1, 2, 1, 0), "version=" + ver);

            var mgr = new SubscriptionManager();
            var adapter = new BinanceFuturesAdapter(mgr);
            int id = 1;
            foreach (string f in new[] { "SYMBOL", "BID", "ASK", "BID_SIZE", "ASK_SIZE", "SPREAD" })
                Sub(mgr, id++, "BINANCE_FUTURES", "BTCUSDT", f);
            var msg = JObject.Parse("{\"e\":\"depthUpdate\",\"s\":\"BTCUSDT\",\"b\":[[\"60000.1\",\"2.5\"],[\"59999\",\"1\"]],\"a\":[[\"60000.2\",\"1.5\"],[\"60001\",\"3\"]]}");
            bool handled = (bool)Call(adapter, "HandleBookDepth", "BINANCE_FUTURES", "BTCUSDT", msg);
            var snap = SnapshotSubs(mgr);
            Check("futures depth5 top-of-book publishes BID/ASK/sizes/SPREAD",
                handled && (decimal)snap["BINANCE_FUTURES//BTCUSDT/BID"] == 60000.1m &&
                (decimal)snap["BINANCE_FUTURES//BTCUSDT/ASK"] == 60000.2m &&
                (decimal)snap["BINANCE_FUTURES//BTCUSDT/BID_SIZE"] == 2.5m &&
                (decimal)snap["BINANCE_FUTURES//BTCUSDT/ASK_SIZE"] == 1.5m &&
                (decimal)snap["BINANCE_FUTURES//BTCUSDT/SPREAD"] == 0.1m &&
                (string)snap["BINANCE_FUTURES//BTCUSDT/SYMBOL"] == "BTCUSDT",
                "bid=" + snap["BINANCE_FUTURES//BTCUSDT/BID"] + " ask=" + snap["BINANCE_FUTURES//BTCUSDT/ASK"]);
            Call(adapter, "HandleBookDepth", "BINANCE_FUTURES", "BTCUSDT",
                JObject.Parse("{\"e\":\"depthUpdate\",\"s\":\"BTCUSDT\",\"b\":[],\"a\":[]}"));
            var snapEmpty = SnapshotSubs(mgr);
            Check("futures depth5 empty book clears top-of-book fields",
                (string)snapEmpty["BINANCE_FUTURES//BTCUSDT/BID"] == "<?>" &&
                (string)snapEmpty["BINANCE_FUTURES//BTCUSDT/SPREAD"] == "<?>");

            // Subscription URL uses depth5@500ms (not unthrottled bookTicker).
            var gate = new ManualResetEventSlim(false);
            SymbolValidation.ResetCacheForTests();
            SymbolValidation.CheckOverrideForTests = (k, s) => { gate.Wait(2000); return true; };
            try
            {
                var mgrU = new SubscriptionManager();
                var adapterU = new BinanceFuturesAdapter(mgrU);
                Sub(mgrU, 1, "BINANCE_FUTURES", "BTCUSDT", "BID");
                adapterU.Subscribe("BINANCE_FUTURES", "BTCUSDT", "BID", -1);
                Thread.Sleep(60);
                var states = (IDictionary)Field(adapterU, "_socketStates");
                string url = states.Count > 0 ? (string)Field(states.Values.Cast<object>().First(), "Url") : "";
                Check("futures book field subscribes to depth5@500ms",
                    url.Contains("@depth5@500ms") && !url.Contains("bookTicker"), "url=" + url);
                gate.Set();
                WaitUntil(() => object.Equals(PathValue(mgrU, "BINANCE_FUTURES//BTCUSDT/BID"), "ERROR: subscribe failed"), 2000);
                adapterU.Stop();
            }
            finally
            {
                gate.Set();
                SymbolValidation.CheckOverrideForTests = null;
                SymbolValidation.ResetCacheForTests();
            }

            using (var server = new WsTestServer { BurstCountOnConnect = 80 })
            {
                var client = new RawWebSocketClient(new Uri(server.Url));
                client.MessageThrottleMs = 100;
                int events = 0;
                client.MessageReceived += (s, e) => Interlocked.Increment(ref events);
                try
                {
                    client.Start();
                    bool any = WaitUntil(() => Volatile.Read(ref events) >= 1, 2000);
                    Thread.Sleep(500);
                    int count = Volatile.Read(ref events);
                    Check("raw websocket coalesces 80-message burst (latest delivered)",
                        any && count >= 1 && count <= 12,
                        "events=" + count);
                }
                finally
                {
                    try { client.ClosePermanently(); } catch { }
                }
            }
            adapter.Stop();
        }


        static void TestStreamShutdownWithPendingConnect()
        {
            Console.WriteLine("=== spot shutdown bounded with pending WebSocket connect ===");
            var gate = new ManualResetEventSlim(false);
            FakeSocket.Gate = gate;
            try
            {
                SymbolValidation.ResetCacheForTests();
                SymbolValidation.CheckOverrideForTests = (k, s) => false;
                var mgr = new SubscriptionManager();
                var adapter = new BinanceAdapter(mgr);
                var fac = new FakeSocketFactory();
                ((BinanceSocketClient)Field(adapter, "socketClient")).SocketFactory = fac;
                Sub(mgr, 1, "BINANCE", "BTCUSDT", "BID");
                adapter.Subscribe("BINANCE", "BTCUSDT", "BID", -1);
                bool created = WaitUntil(() => fac.Created.Count >= 1, 3000);
                var sw = Stopwatch.StartNew();
                adapter.UnsubscribeAllStreams();
                sw.Stop();
                Check("spot UnsubscribeAllStreams bounded with pending connect",
                    created && sw.ElapsedMilliseconds < 1500,
                    "created=" + fac.Created.Count + " ms=" + sw.ElapsedMilliseconds);
                gate.Set();
                bool disposed = WaitUntil(() => fac.Created.Count >= 1 && fac.Created[0].Disposed, 3000);
                Check("vendor in-flight connect cleaned after dispose", disposed,
                    "disposed=" + (fac.Created.Count > 0 && fac.Created[0].Disposed));
            }
            finally
            {
                gate.Set();
                FakeSocket.Gate = null;
                SymbolValidation.CheckOverrideForTests = null;
                SymbolValidation.ResetCacheForTests();
            }
        }



        static object GetUdfCacheEntry(string key)
        {
            var fld = typeof(CryptoFunctions).GetField("Cache", BindingFlags.NonPublic | BindingFlags.Static);
            var dict = (IDictionary)fld.GetValue(null);
            return dict.Contains(key) ? dict[key] : null;
        }

        static void TestUdfBackpressureDoesNotPoisonCache()
        {
            Console.WriteLine("=== UDF global backpressure busy key retry/TTL cleanup (no poison) ===");
            string initialCfg = InitialConfigPath();
            int oldMax = CryptoFunctions.MaxCacheEntries;
            int oldBytes = CryptoFunctions.MaxCacheBytes;
            int oldConc = CryptoFunctions.MaxConcurrentFetches;
            int oldPending = CryptoFunctions.MaxPendingFetches;
            int oldTtl = CryptoFunctions.CacheIdleTtlMs;
            int oldWait = CryptoFunctions.WaitTimeoutOverrideMsForTests;
            string cfgDir = NewTempDir("udf-poison-cfg");
            string cfgPath = cfgDir + "\\config.json";
            var gates = new List<ManualResetEventSlim>();
            var tasks = new List<Task>();
            try
            {
                WriteConfig(cfgPath, ConfigJson(cfgDir + "\\logs", "Info", null, null, 2));
                ApplyRtdLogConfig(cfgPath);
                SetAdapterConfig(cfgPath);
                var fakeNow = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
                CryptoFunctions.UtcNowForTests = () => fakeNow;
                CryptoFunctions.CacheIdleTtlMs = 3600000;
                CryptoFunctions.MaxCacheEntries = 32;
                CryptoFunctions.MaxCacheBytes = 16 * 1024 * 1024;
                CryptoFunctions.MaxConcurrentFetches = 1;
                CryptoFunctions.MaxPendingFetches = 1;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = 5000;
                CryptoFunctions.ResetCacheForTests();
                var table = BuildFakeTable(5);
                var gate1 = new ManualResetEventSlim(false); gates.Add(gate1);
                var gate2 = new ManualResetEventSlim(false); gates.Add(gate2);
                int holdCalls = 0, busyCalls = 0, hold2Calls = 0;
                CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
                {
                    if (inst == "HOLDUSDT")
                    {
                        Interlocked.Increment(ref holdCalls);
                        gate1.Wait(4000);
                        return new CryptoFunctions.HistoryResult { Table = table };
                    }
                    if (inst == "HOLD2USDT")
                    {
                        Interlocked.Increment(ref hold2Calls);
                        gate2.Wait(4000);
                        return new CryptoFunctions.HistoryResult { Table = table };
                    }
                    Interlocked.Increment(ref busyCalls);
                    return new CryptoFunctions.HistoryResult { Table = table };
                };

                var holdTask = Task.Run(() => CallHistoryVolatile("HOLDUSDT", 10));
                tasks.Add(holdTask);
                bool holdStarted = WaitUntil(() => Volatile.Read(ref holdCalls) == 1, 3000);
                var busy1 = CallHistoryVolatile("BUSYUSDT", 10);
                bool busyCleared = WaitUntil(() =>
                {
                    var e = GetUdfCacheEntry("BUSYUSDT|10");
                    return e != null && Field(e, "InFlight") == null;
                }, 3000);
                Check("udf backpressure busy returns #N/A and clears InFlight",
                    holdStarted && object.Equals(busy1, ExcelError.ExcelErrorNA) && busyCleared,
                    "hold=" + holdStarted + " busy=" + busy1 + " cleared=" + busyCleared);

                gate1.Set();
                bool holdDone = holdTask.Wait(5000);
                Check("udf held fetch completes", holdDone && holdTask.Result is object[,], "done=" + holdDone);
                fakeNow = fakeNow.AddSeconds(10);
                Thread.Sleep(300);
                int beforeRetry = Volatile.Read(ref busyCalls);
                var retry = CallHistoryVolatile("BUSYUSDT", 10);
                Check("udf busy key retries after error TTL and recovers",
                    retry is object[,] && Volatile.Read(ref busyCalls) == beforeRetry + 1,
                    "calls=" + Volatile.Read(ref busyCalls) + " type=" + (retry == null ? "null" : retry.GetType().Name));

                var hold2Task = Task.Run(() => CallHistoryVolatile("HOLD2USDT", 10));
                tasks.Add(hold2Task);
                bool hold2Started = WaitUntil(() => Volatile.Read(ref hold2Calls) == 1, 3000);
                var busy2 = CallHistoryVolatile("BUSY2USDT", 10);
                bool busy2Cleared = WaitUntil(() =>
                {
                    var e = GetUdfCacheEntry("BUSY2USDT|10");
                    return e != null && Field(e, "InFlight") == null;
                }, 3000);
                gate2.Set();
                bool hold2Done = hold2Task.Wait(5000);
                fakeNow = fakeNow.AddHours(2);
                var other = CallHistoryVolatile("OTHERUSDT", 10);
                bool pruned = GetUdfCacheEntry("BUSY2USDT|10") == null;
                Check("udf busy key is pruned by idle TTL/LRU cleanup",
                    hold2Started && object.Equals(busy2, ExcelError.ExcelErrorNA) && busy2Cleared &&
                    hold2Done && other is object[,] && pruned,
                    "hold2=" + hold2Started + " busy2=" + busy2 + " cleared=" + busy2Cleared +
                    " hold2Done=" + hold2Done + " other=" + (other == null ? "null" : other.GetType().Name) + " pruned=" + pruned);
            }
            finally
            {
                foreach (var g in gates) { try { g.Set(); } catch { } }
                foreach (var t in tasks) { try { t.Wait(1000); } catch { } }
                CryptoFunctions.FetchOverrideForTests = null;
                CryptoFunctions.UtcNowForTests = null;
                CryptoFunctions.ResetCacheForTests();
                CryptoFunctions.MaxCacheEntries = oldMax;
                CryptoFunctions.MaxCacheBytes = oldBytes;
                CryptoFunctions.MaxConcurrentFetches = oldConc;
                CryptoFunctions.MaxPendingFetches = oldPending;
                CryptoFunctions.CacheIdleTtlMs = oldTtl;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = oldWait;
                ApplyRtdLogConfig(initialCfg);
                SetAdapterConfig(initialCfg);
            }
        }

        static void TestNLogRotationSmoke()
        {
            Console.WriteLine("=== NLog external config rotation smoke ===");
            string initialCfg = InitialConfigPath();
            string root = NewTempDir("nlog-rotation");
            string logDir = Path.Combine(root, "logs");
            Directory.CreateDirectory(logDir);
            string xml = Path.Combine(root, "NLog.rotation.xml");
            File.WriteAllText(xml,
                "<nlog xmlns=\"http://www.nlog-project.org/schemas/NLog.xsd\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                "<targets><target name=\"f\" xsi:type=\"File\" fileName=\"${var:logDir}/rot.log\" archiveFileName=\"${var:logDir}/archive/rot.{#}.log\" " +
                "archiveAboveSize=\"2048\" maxArchiveFiles=\"5\" keepFileOpen=\"false\" concurrentWrites=\"true\" " +
                "layout=\"${longdate}|${level:uppercase=true}|${message}\" /></targets>" +
                "<rules><logger name=\"*\" minlevel=\"Trace\" writeTo=\"f\" /></rules></nlog>");
            string cfg = Path.Combine(root, "config.json");
            WriteConfig(cfg, ConfigJson(logDir, "Info", null, xml));
            try
            {
                ApplyRtdLogConfig(cfg);
                string line = new string('x', 400);
                for (int i = 0; i < 40; i++)
                    RtdLog.For("Rotation").Info("rotate-{0}-{1}", i, line);
                RtdLog.Shutdown();
                string current = Path.Combine(logDir, "rot.log");
                string archiveDir = Path.Combine(logDir, "archive");
                var archives = Directory.Exists(archiveDir) ? Directory.GetFiles(archiveDir, "*.log") : new string[0];
                Check("nlog external rotation creates current + archive files",
                    File.Exists(current) && new FileInfo(current).Length > 0 && archives.Length >= 1,
                    "current=" + (File.Exists(current) ? new FileInfo(current).Length : -1) + " archives=" + archives.Length);
            }
            finally
            {
                try { RtdLog.Shutdown(); } catch { }
                ApplyRtdLogConfig(initialCfg);
                SetAdapterConfig(initialCfg);
            }
        }

        static void TestWebSocketConnectTimeoutAndPendingDisconnect()
        {
            Console.WriteLine("=== WebSocket connect timeout + pending disconnect bounded ===");
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            int accepts = 0;
            var clients = new List<TcpClient>();
            var stop = new ManualResetEventSlim(false);
            var acceptTask = Task.Run(() =>
            {
                while (!stop.IsSet)
                {
                    try
                    {
                        var c = listener.AcceptTcpClient();
                        Interlocked.Increment(ref accepts);
                        lock (clients) clients.Add(c);
                    }
                    catch { break; }
                }
            });
            int oldTimeout = WebSocketClientBase.ConnectTimeoutMs;
            int oldJoin = WebSocketClientBase.DisconnectJoinTimeoutMs;
            var client = new RawWebSocketClient(new Uri("ws://127.0.0.1:" + port + "/"));
            try
            {
                WebSocketClientBase.ConnectTimeoutMs = 150;
                WebSocketClientBase.DisconnectJoinTimeoutMs = 200;
                client.Start();
                bool accepted = WaitUntil(() => Volatile.Read(ref accepts) >= 1, 2000);
                Thread.Sleep(350);
                var sw = Stopwatch.StartNew();
                client.Disconnect();
                sw.Stop();
                Check("ws connect timeout + pending Disconnect bounded",
                    accepted && sw.ElapsedMilliseconds < 1000 && !client.IsRunning,
                    "accepted=" + accepted + " disconnectMs=" + sw.ElapsedMilliseconds + " running=" + client.IsRunning);
            }
            finally
            {
                try { client.ClosePermanently(); } catch { }
                WebSocketClientBase.ConnectTimeoutMs = oldTimeout;
                WebSocketClientBase.DisconnectJoinTimeoutMs = oldJoin;
                stop.Set();
                try { listener.Stop(); } catch { }
                try { acceptTask.Wait(500); } catch { }
                lock (clients)
                {
                    foreach (var c in clients) { try { c.Close(); } catch { } }
                }
            }
        }

        static void TestCoinbaseLazyAndAttempts()
        {
            Console.WriteLine("=== Coinbase lazy start (no eager socket) ===");
            object server = MakeServer();
            var start = typeof(CryptoRtdXllServer).GetMethod("ServerStart", BindingFlags.NonPublic | BindingFlags.Instance);
            var terminate = typeof(CryptoRtdXllServer).GetMethod("ServerTerminate", BindingFlags.NonPublic | BindingFlags.Instance);
            bool started = false;
            try
            {
                object res = start.Invoke(server, null);
                started = res is bool && (bool)res;
                object cb = Field(server, "_coinbaseAdapter");
                bool eager = cb != null && ((bool)Field(cb, "_started") ||
                    (bool)Prop(Field(cb, "_socket"), "IsRunning"));
                Check("server start does not eagerly start Coinbase socket",
                    started && cb != null && !eager,
                    "started=" + started + " cb=" + (cb != null) + " eager=" + eager);
            }
            finally
            {
                if (started) { try { terminate.Invoke(server, null); } catch { } }
            }

            using (var ws = new WsTestServer())
            {
                CoinbaseAdapter.EndpointOverrideForTests = ws.Url;
                CoinbaseAdapter.BeforeIdleDisconnectForTests = null;
                var mgr = new SubscriptionManager();
                var adapter = new CoinbaseAdapter(mgr);
                try
                {
                    Sub(mgr, 1, "COINBASE", "LAZY-USD", "BID");
                    adapter.Subscribe("COINBASE", "LAZY-USD", "BID");
                    bool got = WaitUntil(() => PathValue(mgr, "COINBASE//LAZY-USD/BID") is decimal && ws.Connections >= 1, 5000);
                    Check("coinbase first subscribe lazily connects and receives value",
                        got && (bool)Prop(Field(adapter, "_socket"), "IsRunning"),
                        "got=" + got + " conns=" + ws.Connections);
                }
                finally
                {
                    adapter.Stop();
                    CoinbaseAdapter.EndpointOverrideForTests = null;
                }
            }

            // First-value logging must ignore ERROR strings but mark real values.
            var mgrE = new SubscriptionManager();
            Sub(mgrE, 1, "TESTERR", "X", "Y");
            mgrE.Set("TESTERR//X/Y", "ERROR: subscribe failed");
            var dict = (IDictionary)Field(mgrE, "_subByPath");
            var list = (IEnumerable)dict["TESTERR//X/Y"];
            object first = null;
            foreach (var s in list) { first = s; break; }
            bool errNotReal = first != null && !(bool)Prop(first, "ReceivedValue");
            mgrE.Set("TESTERR//X/Y", 12.5m);
            bool validReal = first != null && (bool)Prop(first, "ReceivedValue");
            Check("first value log ignores ERROR strings and marks real value later", errNotReal && validReal,
                "errNotReal=" + errNotReal + " validReal=" + validReal);
        }
    }
}
