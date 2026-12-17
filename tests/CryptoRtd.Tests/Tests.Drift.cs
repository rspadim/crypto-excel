using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Binance.Net;
using CryptoRtd;
using CryptoRtdXll;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static void TestDriftPeriodicAndError()
        {
            Console.WriteLine("=== DRIFT periodic refresh + error not cached forever ===");
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            int requests = 0;
            int[] flags = new int[2]; // [0]=fail, [1]=stop
            var server = Task.Run(() =>
            {
                while (Volatile.Read(ref flags[1]) == 0)
                {
                    try
                    {
                        using (var client = listener.AcceptTcpClient())
                        using (var stream = client.GetStream())
                        {
                            var sb = new StringBuilder();
                            var buf = new byte[1];
                            while (!sb.ToString().EndsWith("\r\n\r\n"))
                            {
                                int n = stream.Read(buf, 0, 1);
                                if (n <= 0) break;
                                sb.Append((char)buf[0]);
                            }
                            Interlocked.Increment(ref requests);
                            string body;
                            string status;
                            if (Volatile.Read(ref flags[0]) != 0)
                            {
                                status = "500 Internal Server Error";
                                body = "{\"code\":-1000,\"msg\":\"test failure\"}";
                            }
                            else
                            {
                                status = "200 OK";
                                long ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1500;
                                body = "{\"serverTime\":" + ms.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
                            }
                            var bodyBytes = Encoding.UTF8.GetBytes(body);
                            string headers = "HTTP/1.1 " + status + "\r\nContent-Type: application/json\r\nContent-Length: " +
                                bodyBytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                                "\r\nConnection: close\r\n\r\n";
                            var hb = Encoding.ASCII.GetBytes(headers);
                            try { stream.Write(hb, 0, hb.Length); stream.Write(bodyBytes, 0, bodyBytes.Length); stream.Flush(); } catch { }
                        }
                    }
                    catch
                    {
                        if (Volatile.Read(ref flags[1]) != 0) break;
                        Thread.Sleep(20);
                    }
                }
            });

            var mgr = new SubscriptionManager();
            var adapter = new BinanceAdapter(mgr);
            BinanceClient.SetDefaultOptions(new BinanceClientOptions { BaseAddress = "http://127.0.0.1:" + port });
            BinanceAdapter.DriftRefreshMs = 150;
            BinanceAdapter.DriftRetryMs = 100;
            SymbolValidation.CheckOverrideForTests = (k, s) => false;
            try
            {
                Sub(mgr, 1, "BINANCE", "BTCUSDT", "DRIFT");
                var first = adapter.Subscribe("BINANCE", "BTCUSDT", "DRIFT", -1);
                Check("drift subscribe returns <?> immediately", (string)first == "<?>", first + "");
                bool gotValue = WaitUntil(() => PathValue(mgr, "BINANCE//BTCUSDT/DRIFT") is decimal, 3000);
                Check("drift first value decimal seconds", gotValue && (decimal)PathValue(mgr, "BINANCE//BTCUSDT/DRIFT") > 1m,
                    "value=" + PathValue(mgr, "BINANCE//BTCUSDT/DRIFT"));

                int before = Volatile.Read(ref requests);
                bool periodic = WaitUntil(() => Volatile.Read(ref requests) >= before + 2, 3000);
                Check("drift refreshes periodically (not one-shot)", periodic && PathValue(mgr, "BINANCE//BTCUSDT/DRIFT") is decimal,
                    "requests=" + Volatile.Read(ref requests) + " value=" + PathValue(mgr, "BINANCE//BTCUSDT/DRIFT"));

                Volatile.Write(ref flags[0], 1);
                bool errored = WaitUntil(() => object.Equals(PathValue(mgr, "BINANCE//BTCUSDT/DRIFT"), "ERROR: drift request failed"), 3000);
                Check("drift error published to cell", errored, "value=" + PathValue(mgr, "BINANCE//BTCUSDT/DRIFT"));

                Volatile.Write(ref flags[0], 0);
                int errReq = Volatile.Read(ref requests);
                bool recovered = WaitUntil(() => PathValue(mgr, "BINANCE//BTCUSDT/DRIFT") is decimal && Volatile.Read(ref requests) > errReq, 3000);
                Check("drift error not cached permanently; recovers on retry", recovered,
                    "value=" + PathValue(mgr, "BINANCE//BTCUSDT/DRIFT") + " req=" + Volatile.Read(ref requests));
            }
            finally
            {
                adapter.UnsubscribeAllStreams();
                Volatile.Write(ref flags[1], 1);
                try { listener.Stop(); } catch { }
                try { server.Wait(500); } catch { }
                BinanceAdapter.DriftRefreshMs = 30000;
                BinanceAdapter.DriftRetryMs = 5000;
                BinanceClient.SetDefaultOptions(new BinanceClientOptions());
                SymbolValidation.CheckOverrideForTests = null;
            }
        }
    }
}
