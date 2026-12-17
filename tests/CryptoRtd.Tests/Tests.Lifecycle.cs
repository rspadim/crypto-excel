using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Binance.Net;
using Binance.Net.Objects;
using CryptoExchange.Net.Implementation;
using CryptoExchange.Net.Logging;
using CryptoRtd;
using CryptoRtdXll;
using ExcelDna.Integration;
using ExcelDna.Integration.Rtd;
using Newtonsoft.Json.Linq;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static object MakeServer()
        {
            return Activator.CreateInstance(typeof(CryptoRtdXllServer), true);
        }

        static object MakeTopic(object server, int id)
        {
            var topicType = typeof(ExcelRtdServer).GetNestedType("Topic", BindingFlags.Public | BindingFlags.NonPublic);
            var ctor = topicType.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null,
                new[] { typeof(ExcelRtdServer), typeof(int) }, null);
            return ctor.Invoke(new object[] { server, id });
        }

        static string ConnectCore(object server, object topic, params string[] args)
        {
            var connect = typeof(CryptoRtdXllServer).GetMethod("ConnectDataCore", BindingFlags.NonPublic | BindingFlags.Instance);
            object result;
            try
            {
                result = connect.Invoke(server, new object[] { topic, new List<string>(args), true });
            }
            catch (TargetInvocationException tie)
            {
                return "THREW:" + tie.InnerException.GetType().Name;
            }
            return result as string ?? result + "";
        }

        static void TestServerValidationAndReuse()
        {
            Console.WriteLine("=== server validation / RtdFields / UDF history contract / TopicId reuse ===");
            object server = MakeServer();
            object t0 = MakeTopic(server, 1);
            Check("server missing topic", ConnectCore(server, t0).Contains("missing topic"));
            Check("server unsupported origin short/sanitized",
                ConnectCore(server, MakeTopic(server, 2), "FOO\nBAR" + new string('x', 200)).StartsWith("ERROR: Unsupported origin") &&
                !ConnectCore(server, MakeTopic(server, 3), "FOO\nBAR").Contains("\n"));
            Check("server invalid symbol slash", ConnectCore(server, MakeTopic(server, 4), "BINANCE", "BTC/USDT", "BID").Contains("Invalid instrument"));
            Check("server invalid symbol dots/hyphens", ConnectCore(server, MakeTopic(server, 5), "BINANCE", "BTC..USDT", "BID").Contains("Invalid instrument") &&
                ConnectCore(server, MakeTopic(server, 6), "BINANCE", "BTC-USDT", "BID").Contains("Invalid instrument"));
            Check("server real unicode/PERP symbols accepted lexically",
                !ConnectCore(server, MakeTopic(server, 7), "BINANCE", "币安人生USDT", "BID").Contains("Invalid instrument") &&
                !ConnectCore(server, MakeTopic(server, 8), "BINANCE", "BTCUSD_PERP", "BID").Contains("Invalid instrument") &&
                ConnectCore(server, MakeTopic(server, 9), "BINANCE", "BTCUSD__PERP", "BID").Contains("Invalid instrument"));
            Check("server CLOCK rejects extra args", ConnectCore(server, MakeTopic(server, 10), "CLOCK", "x").StartsWith("ERROR: Expected"));
            string clockRes = ConnectCore(server, MakeTopic(server, 10), "CLOCK");
            Check("server CLOCK valid routes/sub", !clockRes.StartsWith("ERROR") && ((IDictionary)Field(server, "_routes")).Count == 1);
            Check("server extra arg on ticker rejected", ConnectCore(server, MakeTopic(server, 11), "BINANCE", "BTCUSDT", "BID", "0").StartsWith("ERROR: Expected"));
            Check("server candle validation", ConnectCore(server, MakeTopic(server, 12), "BINANCE_CANDLE", "BTCUSDT", "-1", "CLOSE").Contains("Invalid interval") &&
                ConnectCore(server, MakeTopic(server, 13), "BINANCE_CANDLE", "BTCUSDT", "999", "CLOSE").Contains("Invalid interval") &&
                ConnectCore(server, MakeTopic(server, 14), "BINANCE_CANDLE", "BTCUSDT", "1m", "CLOSE").Contains("Invalid interval") &&
                ConnectCore(server, MakeTopic(server, 15), "BINANCE_CANDLE", "BTCUSDT", "OPEN", "CLOSE").Contains("Invalid interval"));
            Check("server depth validation", ConnectCore(server, MakeTopic(server, 16), "BINANCE_DEPTH", "BTCUSDT", "BID_DEPTH", "-1").Contains("Invalid depth") &&
                ConnectCore(server, MakeTopic(server, 17), "BINANCE_DEPTH", "BTCUSDT", "BID_DEPTH", "10").Contains("Invalid depth") &&
                ConnectCore(server, MakeTopic(server, 18), "BINANCE_DEPTH", "BTCUSDT", "SYMBOL", "0").Contains("Unsupported field"));
            Check("server fields/coinbase validation", ConnectCore(server, MakeTopic(server, 19), "BINANCE", "BTCUSDT", "FUNDING_RATE").Contains("Unsupported field") &&
                ConnectCore(server, MakeTopic(server, 20), "COINBASE", "BTCUSDT", "BID").Contains("Invalid instrument") &&
                ConnectCore(server, MakeTopic(server, 21), "COINBASE", "BTC-USD", "FUNDING_RATE").Contains("Unsupported field"));
            Check("server history UDF contract/limits",
                ConnectCore(server, MakeTopic(server, 22), "BINANCE_HISTORY", "BTCUSDT", "PRICE", "2").Contains("CRYPTORTD_HISTORY") &&
                ConnectCore(server, MakeTopic(server, 23), "BINANCE_HISTORY", "BTCUSDT", "-1").Contains("Invalid limit") &&
                ConnectCore(server, MakeTopic(server, 24), "BINANCE_HISTORY", "BTCUSDT", "PRICE", "0").Contains("Invalid limit") &&
                ConnectCore(server, MakeTopic(server, 25), "BINANCE_HISTORY", "BTCUSDT", "PRICE", "99999999999").Contains("Invalid limit") &&
                ConnectCore(server, MakeTopic(server, 26), "BINANCE_HISTORY", "BTCUSDT", "FOO", "1").Contains("Unsupported field"));
            // History limit 1 passes validation (adapter null => subscribe failed, not validation error).
            string histOk = ConnectCore(server, MakeTopic(server, 27), "BINANCE_HISTORY", "BTCUSDT", "PRICE", "1");
            Check("server history limit 1 passes validation", !histOk.Contains("Invalid") && !histOk.Contains("Unsupported") && !histOk.Contains("CRYPTORTD_HISTORY UDF"), histOk);

            // Reuse TopicId with invalid origin must clear previous route/subscriptions (CLOCK case).
            object reuseServer = MakeServer();
            object rt = MakeTopic(reuseServer, 777);
            ConnectCore(reuseServer, rt, "CLOCK");
            Check("reuse setup route/sub created", ((IDictionary)Field(reuseServer, "_routes")).Count == 1 && ((IDictionary)Field(reuseServer, "_topics")).Count == 1);
            ConnectCore(reuseServer, rt, "FOO");
            Check("reuse TopicId invalid args clears old route/sub/topic",
                ((IDictionary)Field(reuseServer, "_routes")).Count == 0 &&
                ((IDictionary)Field(reuseServer, "_topics")).Count == 0 &&
                ((IDictionary)Field(Field(reuseServer, "_subMgr"), "_subByTopicId")).Count == 0);

            // Reuse TopicId with real adapter: old adapter refcount/unsubscribe happens, new route active.
            var mgr = new SubscriptionManager();
            var adapter = new BinanceAdapter(mgr);
            var fac = new FakeSocketFactory();
            var sc = (BinanceSocketClient)Field(adapter, "socketClient");
            sc.SocketFactory = fac;
            SymbolValidation.CheckOverrideForTests = (k, s) => false;
            object srv = MakeServer();
            typeof(CryptoRtdXllServer).GetField("_binanceAdapter", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(srv, adapter);
            object topic777 = MakeTopic(srv, 777);
            Check("reuse topic spot first subscribe accepted", !ConnectCore(srv, topic777, "BINANCE", "BTCUSDT", "BID").StartsWith("ERROR"));
            WaitUntil(() => ((IDictionary)Field(adapter, "_states")).Count == 1 && ((IDictionary)Field(adapter, "_pathRefs")).Count == 1, 3000);
            var pr = (IDictionary)Field(adapter, "_pathRefs");
            var pts = (IDictionary)Field(adapter, "_pathToStream");
            Check("reuse topic first adapter path registered", pr.Count == 1 && pts.Count == 1, "refs=" + pr.Count + " paths=" + pts.Count);
            Check("reuse topic second subscribe accepted", !ConnectCore(srv, topic777, "BINANCE", "ETHUSDT", "BID").StartsWith("ERROR"));
            WaitUntil(() => ((IDictionary)Field(adapter, "_states")).Values.Cast<object>().Any(st => Field(st, "Instrument").ToString() == "ETHUSDT"), 3000);
            pr = (IDictionary)Field(adapter, "_pathRefs");
            pts = (IDictionary)Field(adapter, "_pathToStream");
            var subMgrPaths = (IDictionary)Field(Field(srv, "_subMgr"), "_subByPath");
            Check("reuse topic releases old adapter route and keeps only new",
                pr.Count == 1 && pr.Contains("BINANCE//ETHUSDT/BID") && pts.Count == 1 && pts.Contains("BINANCE//ETHUSDT/BID") &&
                subMgrPaths.Contains("BINANCE//ETHUSDT/BID") && !subMgrPaths.Contains("BINANCE//BTCUSDT/BID"),
                "refsKeys=" + string.Join(",", pr.Keys.Cast<object>().Select(o => o.ToString())));
            Check("reuse topic invalid args clears new route/adapter",
                ConnectCore(srv, topic777, "FOO").StartsWith("ERROR") &&
                ((IDictionary)Field(adapter, "_pathRefs")).Count == 0 && ((IDictionary)Field(adapter, "_pathToStream")).Count == 0 &&
                ((IDictionary)Field(srv, "_routes")).Count == 0 && ((IDictionary)Field(Field(srv, "_subMgr"), "_subByTopicId")).Count == 0);
            adapter.UnsubscribeAllStreams();
            SymbolValidation.CheckOverrideForTests = null;

            var fields = RtdFields.ALL_FIELDS;
            Check("RtdFields ALL_FIELDS includes TIME/Coinbase aliases",
                fields.Contains("TIME") && fields.Contains("LAST_PRICE") && fields.Contains("LAST_SIDE") &&
                fields.Contains("TAKE_BUY_VOL") && fields.Contains("MARK_PRICE") && !fields.Contains("BUYER_ORDER_ID"));
        }

        static void RunSpotDedupCase(string name, string origin, string field1, string field2, int? num)
        {
            var mgr = new SubscriptionManager();
            var adapter = new BinanceAdapter(mgr);
            var fac = new FakeSocketFactory();
            ((BinanceSocketClient)Field(adapter, "socketClient")).SocketFactory = fac;
            SymbolValidation.CheckOverrideForTests = (k, s) => false;
            Sub(mgr, 1, origin, "BTCUSDT", field1, num);
            adapter.Subscribe(origin, "BTCUSDT", field1, num ?? -1);
            bool active = WaitUntil(() =>
            {
                var states = (IDictionary)Field(adapter, "_states");
                return fac.Created.Count == 1 && states.Values.Cast<object>().Any(st => (bool)Field(st, "Active"));
            }, 3000);
            int createdBefore = fac.Created.Count;
            Sub(mgr, 2, origin, "BTCUSDT", field2, num);
            adapter.Subscribe(origin, "BTCUSDT", field2, num ?? -1);
            Thread.Sleep(200);
            Check("spot dedup " + name + " second cell before first data reuses socket",
                active && fac.Created.Count == createdBefore && createdBefore == 1,
                "active=" + active + " before=" + createdBefore + " after=" + fac.Created.Count);
            adapter.Unsubscribe(origin, "BTCUSDT", field1, num ?? -1);
            adapter.Unsubscribe(origin, "BTCUSDT", field2, num ?? -1);
            bool disposed = WaitUntil(() => fac.Created.Count == 1 && fac.Created[0].Disposed, 3000);
            var refs = (IDictionary)Field(adapter, "_pathRefs");
            var statesAfter = (IDictionary)Field(adapter, "_states");
            Check("spot dedup " + name + " last disconnect closes single socket and refcounts",
                disposed && fac.Created.Count == 1 && refs.Count == 0 && statesAfter.Count == 0,
                "created=" + fac.Created.Count + " disposed=" + (fac.Created.Count > 0 && fac.Created[0].Disposed) + " refs=" + refs.Count + " states=" + statesAfter.Count);
            adapter.UnsubscribeAllStreams();
            SymbolValidation.CheckOverrideForTests = null;
        }

        static void TestSpotDedupAndNonexistentSymbol()
        {
            Console.WriteLine("=== spot F1 dedup + nonexistent symbol (spot/futures) ===");
            RunSpotDedupCase("tick", "BINANCE", "BID", "ASK", null);
            RunSpotDedupCase("depth", "BINANCE_DEPTH", "BID_DEPTH", "ASK_DEPTH", 0);
            RunSpotDedupCase("trade", "BINANCE_TRADE", "PRICE", "QUANTITY", null);
            RunSpotDedupCase("candle", "BINANCE_CANDLE", "CLOSE", "OPEN", 0);

            // Spot nonexistent symbol: validation seam says invalid; no socket created, path gets ERROR.
            var mgrS = new SubscriptionManager();
            var adapterS = new BinanceAdapter(mgrS);
            var facS = new FakeSocketFactory();
            ((BinanceSocketClient)Field(adapterS, "socketClient")).SocketFactory = facS;
            SymbolValidation.CheckOverrideForTests = (kind, sym) => sym == "NOSUCHUSDT" ? (bool?)true : false;
            Sub(mgrS, 1, "BINANCE", "NOSUCHUSDT", "BID");
            adapterS.Subscribe("BINANCE", "NOSUCHUSDT", "BID", -1);
            bool spotErr = WaitUntil(() => object.Equals(PathValue(mgrS, "BINANCE//NOSUCHUSDT/BID"), "ERROR: subscribe failed"), 3000);
            Check("spot nonexistent symbol error without socket",
                spotErr && facS.Created.Count == 0 && ((IDictionary)Field(adapterS, "_states")).Count == 0 &&
                ((IDictionary)Field(adapterS, "_pathRefs")).Count == 0 && ((IDictionary)Field(adapterS, "_pathToStream")).Count == 0,
                "err=" + PathValue(mgrS, "BINANCE//NOSUCHUSDT/BID") + " created=" + facS.Created.Count);
            adapterS.UnsubscribeAllStreams();

            // Futures nonexistent symbol: validation seam invalid; no RawWebSocketClient/socket state, path gets ERROR.
            var mgrF = new SubscriptionManager();
            var adapterF = new BinanceFuturesAdapter(mgrF);
            SymbolValidation.CheckOverrideForTests = (kind, sym) => true;
            Sub(mgrF, 1, "BINANCE_FUTURES", "NOSUCHUSDT", "BID");
            adapterF.Subscribe("BINANCE_FUTURES", "NOSUCHUSDT", "BID", -1);
            bool futErr = WaitUntil(() => object.Equals(PathValue(mgrF, "BINANCE_FUTURES//NOSUCHUSDT/BID"), "ERROR: subscribe failed"), 3000);
            Check("futures nonexistent symbol error without socket",
                futErr && ((IDictionary)Field(adapterF, "_socketStates")).Count == 0 &&
                ((IDictionary)Field(adapterF, "_pathRefs")).Count == 0 && ((IDictionary)Field(adapterF, "_pathToSocket")).Count == 0,
                "err=" + PathValue(mgrF, "BINANCE_FUTURES//NOSUCHUSDT/BID"));
            adapterF.Stop();
            SymbolValidation.CheckOverrideForTests = null;
        }

        static void TestHistoryScalarDecode()
        {
            Console.WriteLine("=== BINANCE_HISTORY compact scalar decode ===");
            var arr = new[]
            {
                new BinanceRecentTrade
                {
                    Id = 123456789L,
                    Price = 44917.45m,
                    Quantity = 0.03274m,
                    Time = new DateTime(2026, 12, 17, 3, 0, 0, DateTimeKind.Utc),
                    IsBestMatch = true,
                    IsBuyerMaker = true
                }
            };
            var decode = typeof(BinanceAdapter).GetMethod("DecodeHistoricTradeField", BindingFlags.NonPublic | BindingFlags.Static);
            object Dec(string field) => decode.Invoke(null, new object[] { "BTCUSDT", arr, field });
            Check("history scalar fields types",
                (string)Dec("SYMBOL") == "BTCUSDT" &&
                (long)Dec("TRADE_ID") == 123456789L &&
                (decimal)Dec("PRICE") == 44917.45m &&
                (decimal)Dec("QUANTITY") == 0.03274m &&
                Dec("TRADE_TIME") is DateTime && ((DateTime)Dec("TRADE_TIME")).Kind == DateTimeKind.Local &&
                (bool)Dec("IS_BEST_MATCH") && (bool)Dec("BUYER_IS_MAKER"));
            Check("history unsupported field returns <!>", (string)Dec("FOO") == "<!>" && (string)Dec("TRADES") == "<!>");
            Check("history empty array returns <?>",
                (string)decode.Invoke(null, new object[] { "BTCUSDT", new BinanceRecentTrade[0], "PRICE" }) == "<?>");
        }

        static void TestBaseSocketDisposeNonBlocking()
        {
            Console.WriteLine("=== BaseSocket Connect in flight + Dispose non-blocking ===");
            var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var acceptTask = Task.Run(() =>
            {
                try
                {
                    using (var c = listener.AcceptTcpClient())
                    {
                        Thread.Sleep(3000);
                    }
                }
                catch { }
            });
            BaseSocket bs = null;
            try
            {
                bs = new BaseSocket(new CryptoExchange.Net.Logging.Log(), "ws://127.0.0.1:" + port + "/");
                var connectTask = bs.Connect();
                Thread.Sleep(400);
                var sw = Stopwatch.StartNew();
                bs.Dispose();
                sw.Stop();
                bool connectDone = connectTask.Wait(1500);
                bool result = connectDone && connectTask.Result;
                Check("BaseSocket Dispose non-blocking with Connect pending", sw.ElapsedMilliseconds < 1000 && connectDone && !result,
                    "disposeMs=" + sw.ElapsedMilliseconds + " connectDone=" + connectDone + " result=" + result);
            }
            finally
            {
                try { bs?.Dispose(); } catch { }
                try { listener.Stop(); } catch { }
                try { acceptTask.Wait(200); } catch { }
            }
        }

        static void TestWebSocketAndVendorDispose()
        {
            Console.WriteLine("=== WebSocket Start/Disconnect/restart + vendor Dispose ===");
            var client = new RawWebSocketClient(new Uri("ws://127.0.0.1:1/"));
            var sw = Stopwatch.StartNew();
            client.Start();
            sw.Stop();
            Check("ws Start nonblocking", sw.ElapsedMilliseconds < 500, "ms=" + sw.ElapsedMilliseconds);
            Thread.Sleep(200);
            sw.Restart();
            client.Disconnect();
            sw.Stop();
            Check("ws Disconnect quick", sw.ElapsedMilliseconds < 2500, "ms=" + sw.ElapsedMilliseconds);
            sw.Restart();
            client.Start();
            sw.Stop();
            Check("ws restart after Disconnect quick", sw.ElapsedMilliseconds < 500, "ms=" + sw.ElapsedMilliseconds);
            Thread.Sleep(150);
            client.Disconnect();
            int events = 0;
            client.MessageReceived += (s, e) => Interlocked.Increment(ref events);
            Call(client, "OnMessage", "{}");
            Check("ws callbacks ignored after disconnect", events == 0, "events=" + events);

            // Vendor BinanceSocketClient.Dispose: no reconnect + late socket closed
            FakeSocket.Gate = null;
            var f1 = new FakeSocketFactory();
            var sc = new BinanceSocketClient(new BinanceSocketClientOptions { ReconnectTryInterval = TimeSpan.FromMilliseconds(100) });
            sc.SocketFactory = f1;
            var sub = sc.SubscribeToSymbolTicker("BTCUSDT", d => { });
            sc.Dispose();
            Thread.Sleep(500);
            Check("vendor dispose no reconnect after close/dispose",
                sub.Success && f1.Created.Count == 1 && f1.Created[0].Connects == 1 && f1.Created[0].Disposed,
                "created=" + f1.Created.Count + " connects=" + (f1.Created.Count > 0 ? f1.Created[0].Connects : -1));
            try { f1.Created[0].Close(); } catch { } // trigger OnClose after Dispose
            Thread.Sleep(400);
            Check("vendor dispose no reconnect on late OnClose",
                f1.Created.Count == 1 && f1.Created[0].Connects == 1 && f1.Created[0].Disposed,
                "connects=" + f1.Created[0].Connects + " created=" + f1.Created.Count);

            FakeSocket.Gate = new ManualResetEventSlim(false);
            var f2 = new FakeSocketFactory();
            var sc2 = new BinanceSocketClient(new BinanceSocketClientOptions());
            sc2.SocketFactory = f2;
            var bg = Task.Run(() => sc2.SubscribeToSymbolTicker("ETHUSDT", d => { }));
            Thread.Sleep(200);
            sc2.Dispose();
            FakeSocket.Gate.Set();
            bool done = bg.Wait(3000);
            bool success = done && bg.Result.Success;
            Check("vendor dispose rejects in-flight connect",
                done && !success && f2.Created.Count == 1 && f2.Created[0].Disposed,
                "done=" + done + " success=" + success + " disposed=" + (f2.Created.Count > 0 && f2.Created[0].Disposed));
            FakeSocket.Gate = null;
        }
    }
}
