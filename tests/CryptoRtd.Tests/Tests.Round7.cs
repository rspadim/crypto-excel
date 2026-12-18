using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Binance.Net;
using Binance.Net.Objects;
using CryptoExchange.Net.Interfaces;
using CryptoExchange.Net.Logging;
using CryptoRtd;
using CryptoRtdXll;
using Newtonsoft.Json.Linq;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static string TickerJson(string symbol, decimal bid, decimal ask, decimal last)
        {
            string b = bid.ToString(CultureInfo.InvariantCulture);
            string a = ask.ToString(CultureInfo.InvariantCulture);
            string c = last.ToString(CultureInfo.InvariantCulture);
            return "{\"e\":\"24hrTicker\",\"E\":1700000000000,\"s\":\"" + symbol + "\",\"p\":\"1\",\"P\":\"1\",\"w\":\"100\",\"x\":\"90\",\"c\":\"" + c + "\",\"Q\":\"1\",\"b\":\"" + b + "\",\"B\":\"1\",\"a\":\"" + a + "\",\"A\":\"1\",\"o\":\"95\",\"h\":\"110\",\"l\":\"80\",\"v\":\"10\",\"q\":\"1000\",\"F\":1,\"L\":2,\"n\":2,\"O\":1700000000000,\"C\":1700000001000}";
        }

        static int VendorSocketCount(BinanceSocketClient client)
        {
            var fld = typeof(BinanceSocketClient).GetField("sockets", BindingFlags.NonPublic | BindingFlags.Instance);
            var list = fld != null ? fld.GetValue(client) as ICollection : null;
            return list != null ? list.Count : -1;
        }

        static BinanceSocketClientOptions GetDefaultBinanceSocketOptions()
        {
            var fld = typeof(BinanceSocketClient).GetField("defaultOptions", BindingFlags.NonPublic | BindingFlags.Static);
            return fld != null ? fld.GetValue(null) as BinanceSocketClientOptions : null;
        }

        static void TestVendorReconnectLoopAndShutdown()
        {
            Console.WriteLine("=== vendor BinanceSocketClient reconnect loop/backoff/terminal/shutdown ===");

            // 1) Recovery after two failed attempts, then new socket publishes again.
            var fac = new FakeSocketFactory();
            fac.ConnectOutcomes.AddRange(new[] { true, false, false, true });
            var client = new BinanceSocketClient(new BinanceSocketClientOptions
            {
                ReconnectTryInterval = TimeSpan.FromMilliseconds(40),
                MaxReconnectAttempts = 4
            });
            client.SocketFactory = fac;
            int messages = 0, closed = 0, terminalErrors = 0, rawErrors = 0;
            try
            {
                var res = client.SubscribeToSymbolTicker("BTCUSDT", d => Interlocked.Increment(ref messages));
                bool subscribed = res != null && res.Success && res.Data != null;
                if (subscribed)
                {
                    res.Data.Closed += () => Interlocked.Increment(ref closed);
                    res.Data.Error += ex =>
                    {
                        if (ex is BinanceStreamException) Interlocked.Increment(ref terminalErrors);
                        else Interlocked.Increment(ref rawErrors);
                    };
                }
                fac.Created[0].EmitMessage(TickerJson("BTCUSDT", 99m, 101m, 100m));
                bool firstMessage = Volatile.Read(ref messages) == 1;
                var sw = Stopwatch.StartNew();
                fac.Created[0].Close();
                bool reconnected = WaitUntil(() => fac.Created.Count == 4 && fac.Created[3].Connects == 1, 5000);
                sw.Stop();
                Thread.Sleep(120);
                fac.Created[3].EmitMessage(TickerJson("BTCUSDT", 109m, 111m, 110m));
                bool secondMessage = Volatile.Read(ref messages) == 2;
                bool backoff = sw.ElapsedMilliseconds >= 150;
                bool oldDisposed = fac.Created[0].Disposed && fac.Created[1].Disposed && fac.Created[2].Disposed;
                Check("vendor reconnect recovers after failures and publishes on fresh socket",
                    subscribed && firstMessage && reconnected && secondMessage && backoff && oldDisposed &&
                    Volatile.Read(ref closed) == 0 && Volatile.Read(ref terminalErrors) == 0 &&
                    VendorSocketCount(client) == 1 && fac.Created.Count == 4,
                    "sub=" + subscribed + " msg=" + messages + " created=" + fac.Created.Count +
                    " ms=" + sw.ElapsedMilliseconds + " oldDisposed=" + oldDisposed +
                    " closed=" + closed + " terminal=" + terminalErrors + " raw=" + rawErrors +
                    " sockets=" + VendorSocketCount(client));
            }
            finally
            {
                try { client.Dispose(); } catch { }
            }
            Check("vendor reconnect dispose cleans current socket without retry",
                fac.Created.Count == 4 && fac.Created[3].Disposed && VendorSocketCount(client) == 0,
                "created=" + fac.Created.Count + " currentDisposed=" + (fac.Created.Count > 3 && fac.Created[3].Disposed) +
                " sockets=" + VendorSocketCount(client));

            // 2) Repeated failures exhaust bounded retries, remove orphan and notify error+closed.
            var fac2 = new FakeSocketFactory();
            fac2.ConnectOutcomes.AddRange(new[] { true, false, false, false });
            var client2 = new BinanceSocketClient(new BinanceSocketClientOptions
            {
                ReconnectTryInterval = TimeSpan.FromMilliseconds(30),
                MaxReconnectAttempts = 3
            });
            client2.SocketFactory = fac2;
            int closed2 = 0, terminal2 = 0;
            try
            {
                var res2 = client2.SubscribeToSymbolTicker("ETHUSDT", d => { });
                bool ok2 = res2 != null && res2.Success && res2.Data != null;
                if (ok2)
                {
                    res2.Data.Closed += () => Interlocked.Increment(ref closed2);
                    res2.Data.Error += ex => { if (ex is BinanceStreamException) Interlocked.Increment(ref terminal2); };
                }
                fac2.Created[0].Close();
                bool terminal = WaitUntil(() => Volatile.Read(ref closed2) == 1, 5000);
                Thread.Sleep(300);
                bool noMoreRetries = fac2.Created.Count == 4;
                bool orphansRemoved = VendorSocketCount(client2) == 0;
                bool failedDisposed = fac2.Created.Skip(1).All(s => s.Disposed) && fac2.Created[0].Disposed;
                Check("vendor reconnect repeated failure bounded, removes orphan, emits error+closed",
                    ok2 && terminal && noMoreRetries && orphansRemoved && failedDisposed &&
                    Volatile.Read(ref terminal2) == 1 && Volatile.Read(ref closed2) == 1,
                    "ok=" + ok2 + " created=" + fac2.Created.Count + " sockets=" + VendorSocketCount(client2) +
                    " closed=" + closed2 + " terminal=" + terminal2 + " disposed=" + failedDisposed);
            }
            finally
            {
                try { client2.Dispose(); } catch { }
            }

            // 3) Dispose during reconnect cancels pending wait and creates no further sockets.
            var fac3 = new FakeSocketFactory();
            fac3.ConnectOutcomes.AddRange(new[] { true, false, false, false, false });
            var client3 = new BinanceSocketClient(new BinanceSocketClientOptions
            {
                ReconnectTryInterval = TimeSpan.FromMilliseconds(150),
                MaxReconnectAttempts = 4
            });
            client3.SocketFactory = fac3;
            try
            {
                var res3 = client3.SubscribeToSymbolTicker("BNBUSDT", d => { });
                bool ok3 = res3 != null && res3.Success;
                fac3.Created[0].Close();
                bool firstRetry = WaitUntil(() => fac3.Created.Count == 2 && fac3.Created[1].Connects == 1, 3000);
                client3.Dispose();
                int countAfterDispose = fac3.Created.Count;
                Thread.Sleep(500);
                Check("vendor dispose during reconnect stops without post-stop retries",
                    ok3 && firstRetry && fac3.Created.Count == countAfterDispose && VendorSocketCount(client3) == 0 &&
                    fac3.Created.All(s => s.Disposed),
                    "ok=" + ok3 + " firstRetry=" + firstRetry + " created=" + fac3.Created.Count +
                    " atDispose=" + countAfterDispose + " sockets=" + VendorSocketCount(client3));
            }
            finally
            {
                try { client3.Dispose(); } catch { }
            }
        }

        static void TestVendorWsServerReconnect()
        {
            Console.WriteLine("=== vendor BinanceSocketClient reconnect against local WebSocket server ===");
            using (var srv = new WsTestServer())
            {
                srv.OnConnectMessage = TickerJson("BTCUSDT", 99m, 101m, 100m);
                var client = new BinanceSocketClient(new BinanceSocketClientOptions
                {
                    BaseSocketAddress = srv.Url,
                    BaseSocketCombinedAddress = srv.Url,
                    ReconnectTryInterval = TimeSpan.FromMilliseconds(120),
                    MaxReconnectAttempts = 4
                });
                int messages = 0, closed = 0, terminal = 0;
                try
                {
                    var res = client.SubscribeToSymbolTickerAsync("BTCUSDT", d => Interlocked.Increment(ref messages)).Result;
                    bool ok = res != null && res.Success && res.Data != null;
                    if (ok)
                    {
                        res.Data.Closed += () => Interlocked.Increment(ref closed);
                        res.Data.Error += ex => { if (ex is BinanceStreamException) Interlocked.Increment(ref terminal); };
                    }
                    bool first = WaitUntil(() => Volatile.Read(ref messages) >= 1, 4000);
                    srv.RejectNextConnections = 1;
                    int dropped = srv.DropAllClients();
                    bool recovered = WaitUntil(() => Volatile.Read(ref messages) >= 2, 7000);
                    Thread.Sleep(150);
                    int connsBeforeDispose = srv.Connections;
                    int closedBeforeDispose = Volatile.Read(ref closed);
                    int terminalBeforeDispose = Volatile.Read(ref terminal);
                    client.Dispose();
                    Thread.Sleep(300);
                    Check("vendor local server drop + failed reconnect recovers and publishes",
                        ok && first && dropped >= 1 && recovered && srv.Connections >= connsBeforeDispose &&
                        closedBeforeDispose == 0 && terminalBeforeDispose == 0 &&
                        srv.Connections >= 3,
                        "ok=" + ok + " first=" + first + " dropped=" + dropped + " recovered=" + recovered +
                        " msgs=" + messages + " conns=" + srv.Connections + " closed=" + closedBeforeDispose +
                        " terminal=" + terminalBeforeDispose + " rawClosedAfterDispose=" + closed);
                    Check("vendor local server does not reconnect after dispose",
                        srv.Connections == connsBeforeDispose && VendorSocketCount(client) == 0,
                        "conns=" + srv.Connections + " atDispose=" + connsBeforeDispose +
                        " sockets=" + VendorSocketCount(client));
                }
                finally
                {
                    try { client.Dispose(); } catch { }
                }
            }
        }

        static void TestSpotAdapterReconnectAndTerminalErrors()
        {
            Console.WriteLine("=== spot adapter reconnect/watchdog/protocol errors/cells ===");
            var savedDefaultOptions = GetDefaultBinanceSocketOptions();
            int oldReconnectAttempts = BinanceAdapter.SocketReconnectMaxAttempts;
            int oldReconnectMs = BinanceAdapter.SocketReconnectIntervalMs;
            int oldWatchdog = BinanceAdapter.FirstValueWatchdogMs;
            int oldValidationAttempts = BinanceAdapter.ValidationAttempts;
            int oldValidationDelay = BinanceAdapter.ValidationRetryDelayMs;
            try
            {
                BinanceAdapter.SocketReconnectMaxAttempts = 3;
                BinanceAdapter.SocketReconnectIntervalMs = 30;
                BinanceAdapter.FirstValueWatchdogMs = 5000;
                BinanceAdapter.ValidationAttempts = 1;
                BinanceAdapter.ValidationRetryDelayMs = 20;
                SymbolValidation.ResetCacheForTests();
                SymbolValidation.CheckOverrideForTests = (k, s) => false;

                // 1) Reconnect after one failure publishes new value in the same cell.
                var mgr = new SubscriptionManager();
                var adapter = new BinanceAdapter(mgr);
                var fac = new FakeSocketFactory();
                fac.ConnectOutcomes.AddRange(new[] { true, false, true });
                ((BinanceSocketClient)Field(adapter, "socketClient")).SocketFactory = fac;
                Sub(mgr, 1, "BINANCE", "BTCUSDT", "BID");
                adapter.Subscribe("BINANCE", "BTCUSDT", "BID", -1);
                bool active = WaitUntil(() => fac.Created.Count == 1 &&
                    ((IDictionary)Field(adapter, "_states")).Values.Cast<object>().Any(s => (bool)Field(s, "Active")), 3000);
                fac.Created[0].EmitMessage(TickerJson("BTCUSDT", 99m, 101m, 100m));
                bool firstValue = WaitUntil(() => object.Equals(PathValue(mgr, "BINANCE//BTCUSDT/BID"), 99m), 2000);
                fac.Created[0].Close();
                bool reconnected = WaitUntil(() => fac.Created.Count == 3 && fac.Created[2].Connects == 1, 4000);
                fac.Created[2].EmitMessage(TickerJson("BTCUSDT", 199m, 201m, 200m));
                bool secondValue = WaitUntil(() => object.Equals(PathValue(mgr, "BINANCE//BTCUSDT/BID"), 199m), 2000);
                Check("spot adapter reconnect recovers and publishes new value without ERROR",
                    active && firstValue && reconnected && secondValue &&
                    ((IDictionary)Field(adapter, "_states")).Count == 1 &&
                    ((IDictionary)Field(adapter, "_pathRefs")).Count == 1,
                    "active=" + active + " first=" + firstValue + " reconnected=" + reconnected +
                    " second=" + secondValue + " value=" + PathValue(mgr, "BINANCE//BTCUSDT/BID"));
                adapter.UnsubscribeAllStreams();

                // 2) Exhausted reconnect publishes short ERROR and cleans state/refs/socket.
                var mgr2 = new SubscriptionManager();
                var adapter2 = new BinanceAdapter(mgr2);
                var fac2 = new FakeSocketFactory();
                fac2.ConnectOutcomes.AddRange(new[] { true, false, false, false });
                ((BinanceSocketClient)Field(adapter2, "socketClient")).SocketFactory = fac2;
                Sub(mgr2, 1, "BINANCE", "ETHUSDT", "BID");
                adapter2.Subscribe("BINANCE", "ETHUSDT", "BID", -1);
                bool active2 = WaitUntil(() => fac2.Created.Count == 1 &&
                    ((IDictionary)Field(adapter2, "_states")).Values.Cast<object>().Any(s => (bool)Field(s, "Active")), 3000);
                fac2.Created[0].EmitMessage(TickerJson("ETHUSDT", 19m, 21m, 20m));
                WaitUntil(() => object.Equals(PathValue(mgr2, "BINANCE//ETHUSDT/BID"), 19m), 2000);
                fac2.Created[0].Close();
                bool errorCell = WaitUntil(() => object.Equals(PathValue(mgr2, "BINANCE//ETHUSDT/BID"), "ERROR: subscribe failed"), 5000);
                bool cleaned = WaitUntil(() =>
                    ((IDictionary)Field(adapter2, "_states")).Count == 0 &&
                    ((IDictionary)Field(adapter2, "_pathRefs")).Count == 0 &&
                    ((IDictionary)Field(adapter2, "_pathToStream")).Count == 0 &&
                    VendorSocketCount((BinanceSocketClient)Field(adapter2, "socketClient")) == 0, 2000);
                Check("spot adapter reconnect exhaustion publishes ERROR and removes orphan state",
                    active2 && errorCell && cleaned && fac2.Created.Count == 4,
                    "active=" + active2 + " cell=" + PathValue(mgr2, "BINANCE//ETHUSDT/BID") +
                    " cleaned=" + cleaned + " created=" + fac2.Created.Count);
                adapter2.UnsubscribeAllStreams();

                // 3) Protocol/deserialization errors become terminal cell ERROR.
                foreach (var payload in new[]
                {
                    "not-json",
                    "{\"code\":-1121,\"msg\":\"Invalid symbol\"}"
                })
                {
                    var mgrP = new SubscriptionManager();
                    var adapterP = new BinanceAdapter(mgrP);
                    var facP = new FakeSocketFactory();
                    ((BinanceSocketClient)Field(adapterP, "socketClient")).SocketFactory = facP;
                    Sub(mgrP, 1, "BINANCE", "BTCUSDT", "BID");
                    adapterP.Subscribe("BINANCE", "BTCUSDT", "BID", -1);
                    bool activeP = WaitUntil(() => facP.Created.Count == 1 &&
                        ((IDictionary)Field(adapterP, "_states")).Values.Cast<object>().Any(s => (bool)Field(s, "Active")), 3000);
                    facP.Created[0].EmitMessage(payload);
                    bool errP = WaitUntil(() => object.Equals(PathValue(mgrP, "BINANCE//BTCUSDT/BID"), "ERROR: subscribe failed"), 3000);
                    Check("spot adapter protocol error frame/deserialization fails cell (" + (payload == "not-json" ? "bad-json" : "error-frame") + ")",
                        activeP && errP && ((IDictionary)Field(adapterP, "_states")).Count == 0,
                        "active=" + activeP + " cell=" + PathValue(mgrP, "BINANCE//BTCUSDT/BID"));
                    adapterP.UnsubscribeAllStreams();
                }

                // 4) Validated symbol accepted by WS but sending no data triggers watchdog ERROR.
                BinanceAdapter.FirstValueWatchdogMs = 250;
                var mgrW = new SubscriptionManager();
                var adapterW = new BinanceAdapter(mgrW);
                var facW = new FakeSocketFactory();
                ((BinanceSocketClient)Field(adapterW, "socketClient")).SocketFactory = facW;
                Sub(mgrW, 1, "BINANCE", "SILENTUSDT", "BID");
                adapterW.Subscribe("BINANCE", "SILENTUSDT", "BID", -1);
                bool activeW = WaitUntil(() => facW.Created.Count == 1 &&
                    ((IDictionary)Field(adapterW, "_states")).Values.Cast<object>().Any(s => (bool)Field(s, "Active")), 3000);
                bool watchdogError = WaitUntil(() => object.Equals(PathValue(mgrW, "BINANCE//SILENTUSDT/BID"), "ERROR: subscribe failed"), 3000);
                Check("spot adapter first-value watchdog resolves silent stream to ERROR",
                    activeW && watchdogError && ((IDictionary)Field(adapterW, "_states")).Count == 0,
                    "active=" + activeW + " cell=" + PathValue(mgrW, "BINANCE//SILENTUSDT/BID"));
                adapterW.UnsubscribeAllStreams();
            }
            finally
            {
                SymbolValidation.CheckOverrideForTests = null;
                SymbolValidation.ResetCacheForTests();
                BinanceAdapter.SocketReconnectMaxAttempts = oldReconnectAttempts;
                BinanceAdapter.SocketReconnectIntervalMs = oldReconnectMs;
                BinanceAdapter.FirstValueWatchdogMs = oldWatchdog;
                BinanceAdapter.ValidationAttempts = oldValidationAttempts;
                BinanceAdapter.ValidationRetryDelayMs = oldValidationDelay;
                if (savedDefaultOptions != null)
                    BinanceSocketClient.SetDefaultOptions(savedDefaultOptions);
            }
        }

        static void TestFuturesFirstValueWatchdog()
        {
            Console.WriteLine("=== futures first-value watchdog resolves silent stream to ERROR ===");
            int oldWatchdog = BinanceFuturesAdapter.FirstValueWatchdogMs;
            int oldConnect = BinanceFuturesAdapter.ConnectWatchdogMs;
            int oldAttempts = BinanceFuturesAdapter.ValidationAttempts;
            int oldDelay = BinanceFuturesAdapter.ValidationRetryDelayMs;
            var oldFactory = BinanceFuturesAdapter.RawClientFactoryForTests;
            try
            {
                BinanceFuturesAdapter.FirstValueWatchdogMs = 300;
                BinanceFuturesAdapter.ConnectWatchdogMs = 1500;
                BinanceFuturesAdapter.ValidationAttempts = 1;
                BinanceFuturesAdapter.ValidationRetryDelayMs = 20;
                SymbolValidation.ResetCacheForTests();
                SymbolValidation.CheckOverrideForTests = (k, s) => false;
                using (var srv = new WsTestServer())
                {
                    // Accepts the connection but never sends a frame.
                    BinanceFuturesAdapter.RawClientFactoryForTests = uri => new RawWebSocketClient(new Uri(srv.Url));
                    var mgr = new SubscriptionManager();
                    var adapter = new BinanceFuturesAdapter(mgr);
                    Sub(mgr, 1, "BINANCE_FUTURES", "SILENTFUT", "BID");
                    adapter.Subscribe("BINANCE_FUTURES", "SILENTFUT", "BID", -1);
                    bool err = WaitUntil(() => object.Equals(PathValue(mgr, "BINANCE_FUTURES//SILENTFUT/BID"), "ERROR: subscribe failed"), 5000);
                    Check("futures first-value watchdog resolves silent stream to ERROR",
                        err && ((IDictionary)Field(adapter, "_socketStates")).Count == 0 &&
                        ((IDictionary)Field(adapter, "_pathRefs")).Count == 0 &&
                        ((IDictionary)Field(adapter, "_sockets")).Count == 0,
                        "err=" + err + " cell=" + PathValue(mgr, "BINANCE_FUTURES//SILENTFUT/BID") +
                        " sockets=" + ((IDictionary)Field(adapter, "_sockets")).Count);
                    adapter.Stop();
                }
            }
            finally
            {
                BinanceFuturesAdapter.RawClientFactoryForTests = oldFactory;
                BinanceFuturesAdapter.FirstValueWatchdogMs = oldWatchdog;
                BinanceFuturesAdapter.ConnectWatchdogMs = oldConnect;
                BinanceFuturesAdapter.ValidationAttempts = oldAttempts;
                BinanceFuturesAdapter.ValidationRetryDelayMs = oldDelay;
                SymbolValidation.CheckOverrideForTests = null;
                SymbolValidation.ResetCacheForTests();
            }
        }

        static void TestSymbolValidationCacheTimeoutAndRetries()
        {
            Console.WriteLine("=== SymbolValidation timeout/retry/cache limit/LRU/TTL/clear ===");
            int oldMaxCache = SymbolValidation.MaxCacheEntries;
            int oldTimeout = SymbolValidation.QueryTimeoutMs;
            int oldSpotAttempts = BinanceAdapter.ValidationAttempts;
            int oldSpotDelay = BinanceAdapter.ValidationRetryDelayMs;
            int oldFutAttempts = BinanceFuturesAdapter.ValidationAttempts;
            int oldFutDelay = BinanceFuturesAdapter.ValidationRetryDelayMs;
            int oldFutWatchdog = BinanceFuturesAdapter.FirstValueWatchdogMs;
            string initialCfg = InitialConfigPath();
            string cfgDir = NewTempDir("sv-r7-cfg");
            string cfgPath = cfgDir + "\\config.json";
            try
            {
                WriteConfig(cfgPath, ConfigJson(cfgDir + "\\logs", "Info", null, null, 2));
                ApplyRtdLogConfig(cfgPath);
                SetAdapterConfig(cfgPath);

                // Cache limit/LRU + TTL prune + ClearCache.
                SymbolValidation.ResetCacheForTests();
                SymbolValidation.CheckOverrideForTests = null;
                SymbolValidation.BaseUrlOverrideForTests = null;
                SymbolValidation.UtcNowForTests = null;
                var fakeNow = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
                SymbolValidation.UtcNowForTests = () => fakeNow;
                SymbolValidation.MaxCacheEntries = 4;
                int calls = 0;
                SymbolValidation.CheckOverrideForTests = (k, s) => { Interlocked.Increment(ref calls); return false; };
                for (int i = 0; i < 10; i++)
                {
                    var v = SymbolValidation.CheckAsync("spot", "SYM" + i + "USDT").Result;
                    if (v != false) throw new Exception("expected valid cache seed");
                    fakeNow = fakeNow.AddSeconds(1);
                }
                int afterFill = SymbolValidation.CacheCountForTests;
                int callsBeforeHit = calls;
                var hit = SymbolValidation.CheckAsync("spot", "SYM9USDT").Result;
                bool lruHit = hit == false && calls == callsBeforeHit;
                fakeNow = fakeNow.AddSeconds(1);
                var added = SymbolValidation.CheckAsync("spot", "SYM10USDT").Result;
                bool stillHadNine = SymbolValidation.CheckAsync("spot", "SYM9USDT").Result == false && calls == callsBeforeHit + 1;
                int callsBeforeEvicted = calls;
                var evicted = SymbolValidation.CheckAsync("spot", "SYM6USDT").Result;
                bool lruEvicted = evicted == false && calls == callsBeforeEvicted + 1;
                Check("symbol validation cache max/LRU bounded",
                    afterFill == 4 && lruHit && added == false && stillHadNine && lruEvicted &&
                    SymbolValidation.CacheCountForTests <= 4,
                    "afterFill=" + afterFill + " hit=" + lruHit + " still9=" + stillHadNine +
                    " evicted=" + lruEvicted + " count=" + SymbolValidation.CacheCountForTests + " calls=" + calls);

                fakeNow = fakeNow.AddMinutes(11);
                int callsBeforePrune = calls;
                var fresh = SymbolValidation.CheckAsync("spot", "PRUNEUSDT").Result;
                bool pruned = fresh == false && calls == callsBeforePrune + 1 && SymbolValidation.CacheCountForTests == 1;
                Check("symbol validation expired entries pruned on access",
                    pruned, "count=" + SymbolValidation.CacheCountForTests + " calls=" + calls);
                SymbolValidation.ClearCache();
                bool cleared = SymbolValidation.CacheCountForTests == 0;
                int callsBeforeClear = calls;
                var afterClear = SymbolValidation.CheckAsync("spot", "PRUNEUSDT").Result;
                Check("symbol validation ClearCache invalidates cached values",
                    cleared && afterClear == false && calls == callsBeforeClear + 1,
                    "cleared=" + cleared + " count=" + SymbolValidation.CacheCountForTests + " calls=" + calls);

                // RtdLog.Shutdown and ServerTerminate clear the cache.
                SymbolValidation.CheckOverrideForTests = (k, s) => { Interlocked.Increment(ref calls); return false; };
                var seeded = SymbolValidation.CheckAsync("spot", "CLEARUSDT").Result;
                bool populated = seeded == false && SymbolValidation.CacheCountForTests > 0;
                ApplyRtdLogConfig(cfgPath);
                bool shutdownCleared = SymbolValidation.CacheCountForTests == 0;
                var seeded2 = SymbolValidation.CheckAsync("spot", "CLEAR2USDT").Result;
                bool populated2 = seeded2 == false && SymbolValidation.CacheCountForTests > 0;
                object srv = MakeServer();
                var ignoredTerminate = typeof(CryptoRtdXllServer).GetMethod("ServerTerminate", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(srv, null);
                Check("symbol validation cache cleared on Shutdown and ServerTerminate",
                    populated && shutdownCleared && populated2 && SymbolValidation.CacheCountForTests == 0,
                    "pop=" + populated + " shutdown=" + shutdownCleared + " pop2=" + populated2 +
                    " after=" + SymbolValidation.CacheCountForTests);
                ApplyRtdLogConfig(cfgPath);
                SetAdapterConfig(cfgPath);

                // Simulated timeout/unknown in spot retries validation then errors without WS.
                SymbolValidation.ResetCacheForTests();
                SymbolValidation.UtcNowForTests = null;
                int spotCalls = 0;
                SymbolValidation.CheckOverrideForTests = (k, s) => { Interlocked.Increment(ref spotCalls); return null; };
                BinanceAdapter.ValidationAttempts = 2;
                BinanceAdapter.ValidationRetryDelayMs = 30;
                var mgrS = new SubscriptionManager();
                var adapterS = new BinanceAdapter(mgrS);
                var facS = new FakeSocketFactory();
                ((BinanceSocketClient)Field(adapterS, "socketClient")).SocketFactory = facS;
                Sub(mgrS, 1, "BINANCE", "NOSUCH11USDT", "BID");
                adapterS.Subscribe("BINANCE", "NOSUCH11USDT", "BID", -1);
                bool spotErr = WaitUntil(() => object.Equals(PathValue(mgrS, "BINANCE//NOSUCH11USDT/BID"), "ERROR: subscribe failed"), 3000);
                Check("spot validation timeout retries then ERROR without opening WS",
                    spotErr && spotCalls == 2 && facS.Created.Count == 0 &&
                    ((IDictionary)Field(adapterS, "_states")).Count == 0 &&
                    ((IDictionary)Field(adapterS, "_pathRefs")).Count == 0,
                    "err=" + spotErr + " calls=" + spotCalls + " ws=" + facS.Created.Count +
                    " cell=" + PathValue(mgrS, "BINANCE//NOSUCH11USDT/BID"));
                adapterS.UnsubscribeAllStreams();

                // Transient validation timeout recovers on retry and activates stream.
                int recoverCalls = 0;
                SymbolValidation.ResetCacheForTests();
                SymbolValidation.CheckOverrideForTests = (k, s) =>
                {
                    int n = Interlocked.Increment(ref recoverCalls);
                    return n == 1 ? (bool?)null : false;
                };
                var mgrR = new SubscriptionManager();
                var adapterR = new BinanceAdapter(mgrR);
                var facR = new FakeSocketFactory();
                ((BinanceSocketClient)Field(adapterR, "socketClient")).SocketFactory = facR;
                Sub(mgrR, 1, "BINANCE", "RECOVERUSDT", "BID");
                adapterR.Subscribe("BINANCE", "RECOVERUSDT", "BID", -1);
                bool recovered = WaitUntil(() => facR.Created.Count == 1 &&
                    ((IDictionary)Field(adapterR, "_states")).Values.Cast<object>().Any(s => (bool)Field(s, "Active")), 3000);
                Check("spot validation transient timeout retries and opens stream",
                    recovered && recoverCalls == 2 && !object.Equals(PathValue(mgrR, "BINANCE//RECOVERUSDT/BID"), "ERROR: subscribe failed"),
                    "recovered=" + recovered + " calls=" + recoverCalls + " ws=" + facR.Created.Count +
                    " cell=" + PathValue(mgrR, "BINANCE//RECOVERUSDT/BID"));
                adapterR.UnsubscribeAllStreams();

                // Futures validation timeout retries then ERROR without creating socket state.
                int futCalls = 0;
                SymbolValidation.ResetCacheForTests();
                SymbolValidation.CheckOverrideForTests = (k, s) => { Interlocked.Increment(ref futCalls); return null; };
                BinanceFuturesAdapter.ValidationAttempts = 2;
                BinanceFuturesAdapter.ValidationRetryDelayMs = 25;
                var mgrF = new SubscriptionManager();
                var adapterF = new BinanceFuturesAdapter(mgrF);
                Sub(mgrF, 1, "BINANCE_FUTURES", "NOSUCHFUT", "BID");
                adapterF.Subscribe("BINANCE_FUTURES", "NOSUCHFUT", "BID", -1);
                bool futErr = WaitUntil(() => object.Equals(PathValue(mgrF, "BINANCE_FUTURES//NOSUCHFUT/BID"), "ERROR: subscribe failed"), 3000);
                Check("futures validation timeout retries then ERROR without opening socket",
                    futErr && futCalls == 2 &&
                    ((IDictionary)Field(adapterF, "_socketStates")).Count == 0 &&
                    ((IDictionary)Field(adapterF, "_pathRefs")).Count == 0 &&
                    ((IDictionary)Field(adapterF, "_sockets")).Count == 0,
                    "err=" + futErr + " calls=" + futCalls + " cell=" + PathValue(mgrF, "BINANCE_FUTURES//NOSUCHFUT/BID"));
                adapterF.Stop();

                // Actual HTTP timeout returns unknown (not valid), and revalidateUnknown retries immediately.
                SymbolValidation.CheckOverrideForTests = null;
                SymbolValidation.ResetCacheForTests();
                SymbolValidation.QueryTimeoutMs = 250;
                using (var server = new HttpTestServer { DelayMs = 2000, StatusCode = 200, Body = "{}" })
                {
                    SymbolValidation.BaseUrlOverrideForTests = server.BaseUrl;
                    var sw = Stopwatch.StartNew();
                    var timedOut = SymbolValidation.CheckAsync("spot", "TIMEOUTUSDT").Result;
                    sw.Stop();
                    bool wasTimeout = timedOut == null && sw.ElapsedMilliseconds < 1800;
                    server.DelayMs = 0;
                    var retryVal = SymbolValidation.CheckAsync("spot", "TIMEOUTUSDT", true).Result;
                    Check("symbol validation HTTP timeout returns null and revalidateUnknown retries",
                        wasTimeout && retryVal == false && server.Requests >= 2,
                        "timeout=" + wasTimeout + " ms=" + sw.ElapsedMilliseconds + " retry=" + retryVal +
                        " requests=" + server.Requests);
                }
            }
            finally
            {
                SymbolValidation.CheckOverrideForTests = null;
                SymbolValidation.BaseUrlOverrideForTests = null;
                SymbolValidation.UtcNowForTests = null;
                SymbolValidation.MaxCacheEntries = oldMaxCache;
                SymbolValidation.QueryTimeoutMs = oldTimeout;
                SymbolValidation.ResetCacheForTests();
                BinanceAdapter.ValidationAttempts = oldSpotAttempts;
                BinanceAdapter.ValidationRetryDelayMs = oldSpotDelay;
                BinanceFuturesAdapter.ValidationAttempts = oldFutAttempts;
                BinanceFuturesAdapter.ValidationRetryDelayMs = oldFutDelay;
                BinanceFuturesAdapter.FirstValueWatchdogMs = oldFutWatchdog;
                ApplyRtdLogConfig(initialCfg);
                SetAdapterConfig(initialCfg);
            }
        }
    }
}
