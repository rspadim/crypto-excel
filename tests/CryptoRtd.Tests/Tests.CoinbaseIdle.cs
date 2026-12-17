using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading;
using CryptoRtdXll;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static void TestCoinbaseIdleDisconnectReconnectStress()
        {
            Console.WriteLine("=== Coinbase idle-disconnect + reconnect repeated (deterministic hook + stress) ===");
            using (var server = new WsTestServer())
            {
                CoinbaseAdapter.EndpointOverrideForTests = server.Url;
                CoinbaseAdapter.BeforeIdleDisconnectForTests = null;
                var mgr = new SubscriptionManager();
                var adapter = new CoinbaseAdapter(mgr);
                try
                {
                    adapter.Start();
                    var socket = Field(adapter, "_socket");

                    // 1) Deterministic race window: a new Subscribe arrives after the idle
                    //    disconnect claimed the socket. It must wait for the disconnect and then
                    //    restart the socket and send the subscribe (not end up dead).
                    Sub(mgr, 1, "COINBASE", "RACE-A-USD", "BID");
                    adapter.Subscribe("COINBASE", "RACE-A-USD", "BID");
                    bool aReady = WaitUntil(() => PathValue(mgr, "COINBASE//RACE-A-USD/BID") is decimal, 5000);
                    int connBefore = server.Connections;
                    bool hookFired = false;
                    CoinbaseAdapter.BeforeIdleDisconnectForTests = () =>
                    {
                        hookFired = true;
                        Sub(mgr, 2, "COINBASE", "RACE-B-USD", "BID");
                        adapter.Subscribe("COINBASE", "RACE-B-USD", "BID");
                    };
                    adapter.Unsubscribe("COINBASE", "RACE-A-USD", "BID", -1);
                    bool bReady = WaitUntil(() => hookFired && PathValue(mgr, "COINBASE//RACE-B-USD/BID") is decimal, 5000);
                    int connAfter = server.Connections;
                    Check("coinbase subscribe during idle-disconnect claims reconnect",
                        aReady && bReady && hookFired && connAfter > connBefore && (bool)Prop(socket, "IsRunning"),
                        "a=" + aReady + " b=" + bReady + " hook=" + hookFired + " conns=" + connBefore + "->" + connAfter +
                        " value=" + PathValue(mgr, "COINBASE//RACE-B-USD/BID"));

                    CoinbaseAdapter.BeforeIdleDisconnectForTests = null;
                    adapter.Unsubscribe("COINBASE", "RACE-B-USD", "BID", -1);
                    bool idleAfterRace = WaitUntil(() => !(bool)Prop(socket, "IsRunning") &&
                        ((ICollection)Field(adapter, "_idleTasks")).Count == 0, 5000);
                    Check("coinbase race cleanup returns to idle", idleAfterRace,
                        "running=" + Prop(socket, "IsRunning") + " conns=" + server.Connections);

                    // 2) Repeated idle-disconnect + reconnect cycles: each cycle must disconnect
                    //    when idle and reconnect/subscribe fresh on the next product.
                    int cycles = 6;
                    int ok = 0;
                    for (int i = 0; i < cycles; i++)
                    {
                        string product = "CYCLE-" + i + "-USD";
                        Sub(mgr, 200 + i, "COINBASE", product, "BID");
                        adapter.Subscribe("COINBASE", product, "BID");
                        bool got = WaitUntil(() => PathValue(mgr, "COINBASE//" + product + "/BID") is decimal &&
                            (bool)Prop(socket, "IsRunning"), 5000);
                        adapter.Unsubscribe("COINBASE", product, "BID", -1);
                        bool idle = WaitUntil(() => !(bool)Prop(socket, "IsRunning") &&
                            ((ICollection)Field(adapter, "_idleTasks")).Count == 0, 5000);
                        if (got && idle) ok++;
                    }
                    Check("coinbase repeated idle-disconnect+reconnect cycles",
                        ok == cycles && server.Connections >= cycles + 2,
                        "ok=" + ok + "/" + cycles + " conns=" + server.Connections +
                        " subMsgs=" + server.Subscribes + " disc=" + server.Disconnects);
                    RtdLog.Flush();
                    string logText = ReadLog(Path.Combine(_baseDir, "main-logs"));
                    var sentLines = logText.Split(new[] { (char)13, (char)10 }, StringSplitOptions.RemoveEmptyEntries)
                        .Where(l => l.Contains("SubscribeTickers sent") && (l.Contains("RACE-") || l.Contains("CYCLE-")))
                        .ToList();
                    Check("coinbase reconnect attempt=1 (no extra retries after idle)",
                        sentLines.Count >= cycles + 1 && sentLines.All(l => l.Contains("attempt=1")),
                        "sent=" + sentLines.Count + " lines=" + string.Join(" | ", sentLines.Take(3)));
                }
                finally
                {
                    CoinbaseAdapter.BeforeIdleDisconnectForTests = null;
                    CoinbaseAdapter.EndpointOverrideForTests = null;
                    try { adapter.Stop(); } catch { }
                }
            }
        }
    }
}
