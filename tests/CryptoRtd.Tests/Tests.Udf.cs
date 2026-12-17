using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CryptoRtdXll;
using ExcelDna.Integration;
using Newtonsoft.Json.Linq;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static readonly string SampleTradesJson =
            "[" +
            "{\"id\":7042801897,\"price\":\"44917.45000000\",\"qty\":\"0.03274000\",\"time\":1765940000123,\"isBestMatch\":true,\"isBuyerMaker\":false}," +
            "{\"id\":7042801898,\"price\":\"44917.44000000\",\"qty\":\"0.01750000\",\"time\":1765940001456,\"isBestMatch\":false,\"isBuyerMaker\":true}" +
            "]";

        static object[,] BuildFakeTable(int tradeCount)
        {
            var arr = new JArray();
            long baseTime = 1765940000000;
            for (int i = 0; i < tradeCount; i++)
            {
                arr.Add(new JObject
                {
                    ["id"] = 7000000000L + i,
                    ["price"] = (45000m + i * 0.01m).ToString(CultureInfo.InvariantCulture),
                    ["qty"] = "0.12345678",
                    ["time"] = baseTime + i * 1000,
                    ["isBestMatch"] = (i % 2) == 0,
                    ["isBuyerMaker"] = (i % 3) == 0
                });
            }
            return (object[,])CallStatic(typeof(CryptoFunctions), "BuildTable", "BTCUSDT", arr);
        }

        static object CallHistory(string instrument, object limit = null)
        {
            return CryptoFunctions.CRYPTORTD_HISTORY(instrument, limit);
        }

        static object CallHistoryVolatile(string instrument, object limit = null)
        {
            return CryptoFunctions.CRYPTORTD_HISTORY_VOLATILE(instrument, limit);
        }

        static void TestUdfAttributesAndTable()
        {
            Console.WriteLine("=== UDF history attributes/table/validation ===");
            var type = typeof(CryptoFunctions);
            var mNon = type.GetMethod("CRYPTORTD_HISTORY", BindingFlags.Public | BindingFlags.Static);
            var mVol = type.GetMethod("CRYPTORTD_HISTORY_VOLATILE", BindingFlags.Public | BindingFlags.Static);
            Check("udf methods exist", mNon != null && mVol != null);
            if (mNon == null || mVol == null) return;

            var aNon = (ExcelFunctionAttribute)mNon.GetCustomAttributes(typeof(ExcelFunctionAttribute), false).Single();
            var aVol = (ExcelFunctionAttribute)mVol.GetCustomAttributes(typeof(ExcelFunctionAttribute), false).Single();
            Check("udf CRYPTORTD_HISTORY non-volatile metadata",
                aNon.Name == "CRYPTORTD_HISTORY" && !aNon.IsVolatile && aNon.Category == "CryptoRtd",
                "name=" + aNon.Name + " volatile=" + aNon.IsVolatile + " category=" + aNon.Category);
            Check("udf CRYPTORTD_HISTORY_VOLATILE volatile metadata",
                aVol.Name == "CRYPTORTD_HISTORY_VOLATILE" && aVol.IsVolatile && aVol.Category == "CryptoRtd",
                "name=" + aVol.Name + " volatile=" + aVol.IsVolatile + " category=" + aVol.Category);

            // BuildTable parsing/types/7 columns/pt-BR
            var oldCulture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = new CultureInfo("pt-BR");
            var jarr = JArray.Parse(SampleTradesJson);
            var table = (object[,])CallStatic(typeof(CryptoFunctions), "BuildTable", "BTCUSDT", jarr);
            Check("udf table dimensions header+rows", table.GetLength(0) == 3 && table.GetLength(1) == 7,
                "rows=" + table.GetLength(0) + " cols=" + table.GetLength(1));
            Check("udf table header columns",
                (string)table[0, 0] == "SYMBOL" && (string)table[0, 1] == "TRADE_ID" && (string)table[0, 2] == "PRICE" &&
                (string)table[0, 3] == "QUANTITY" && (string)table[0, 4] == "TRADE_TIME" &&
                (string)table[0, 5] == "IS_BEST_MATCH" && (string)table[0, 6] == "BUYER_IS_MAKER");
            Check("udf table row types pt-BR",
                table[1, 0] is string && (string)table[1, 0] == "BTCUSDT" &&
                table[1, 1] is long && (long)table[1, 1] == 7042801897L &&
                table[1, 2] is decimal && (decimal)table[1, 2] == 44917.45m &&
                table[1, 3] is decimal && (decimal)table[1, 3] == 0.03274m &&
                table[1, 4] is DateTime && ((DateTime)table[1, 4]).Kind == DateTimeKind.Local &&
                table[1, 5] is bool && (bool)table[1, 5] &&
                table[1, 6] is bool && !(bool)table[1, 6],
                "types=" + table[1, 1].GetType().Name + "/" + table[1, 2].GetType().Name + "/" + table[1, 4].GetType().Name);

            // Matrix with 100 trades exceeds 255 chars but dimensions stay complete.
            var big = BuildFakeTable(100);
            long totalChars = 0;
            for (int i = 0; i < big.GetLength(0); i++)
                for (int j = 0; j < big.GetLength(1); j++)
                    totalChars += Convert.ToString(big[i, j], CultureInfo.InvariantCulture).Length;
            Check("udf matrix complete >255 chars", big.GetLength(0) == 101 && big.GetLength(1) == 7 && totalChars > 255,
                "rows=" + big.GetLength(0) + " chars=" + totalChars);
            Thread.CurrentThread.CurrentCulture = oldCulture;
        }

        static void TestUdfContentionAndCache()
        {
            Console.WriteLine("=== UDF history cache/cooldown/single-flight/errors ===");
            string cfgDir = NewTempDir("udf-cfg");
            string cfgPath = cfgDir + "\\config.json";
            WriteConfig(cfgPath, new JObject
            {
                ["log"] = new JObject { ["directory"] = cfgDir + "\\logs" },
                ["historyRefreshSec"] = 7
            }.ToString());
            ApplyRtdLogConfig(cfgPath);
            SetAdapterConfig(cfgPath);
            Check("udf config historyRefreshSec=7 loaded", CryptoConfig.Current.HistoryRefreshSec == 7, "value=" + CryptoConfig.Current.HistoryRefreshSec);

            var fakeNow = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            CryptoFunctions.UtcNowForTests = () => fakeNow;
            int fakeCalls = 0;
            int lastLimit = -1;
            string lastInstrument = null;
            var bigTable = BuildFakeTable(20);
            Func<string, int, CryptoFunctions.HistoryResult> successFetch = (inst, lim) =>
            {
                Interlocked.Increment(ref fakeCalls);
                lastInstrument = inst;
                lastLimit = lim;
                return new CryptoFunctions.HistoryResult { Table = bigTable };
            };

            // Invalid args never reach fetch/network.
            CryptoFunctions.ResetCacheForTests();
            CryptoFunctions.FetchOverrideForTests = successFetch;
            fakeCalls = 0;
            object[] invalidInstruments = { null, "", "   ", "BTC/USDT", "BTC..USDT", "BTC-USDT", "BTC USD", "BTC\nUSDT", new string('A', 31) };
            bool allInvalid = true;
            foreach (var inv in invalidInstruments)
            {
                var r = CallHistoryVolatile((string)inv, 10);
                if (!object.Equals(r, ExcelError.ExcelErrorValue)) allInvalid = false;
            }
            object[] invalidLimits = { 0, -1, 501, 1000, 5.5, "10", true, double.NaN, double.PositiveInfinity };
            foreach (var lim in invalidLimits)
            {
                var r = CallHistoryVolatile("BTCUSDT", lim);
                if (!object.Equals(r, ExcelError.ExcelErrorValue)) allInvalid = false;
            }
            Check("udf invalid args return ExcelErrorValue", allInvalid);
            Check("udf invalid args do not fetch", CryptoFunctions.RequestCount == 0 && fakeCalls == 0,
                "req=" + CryptoFunctions.RequestCount + " fake=" + fakeCalls);

            // Trim/lowercase + default limits (null, ExcelMissing) recorded.
            CryptoFunctions.ResetCacheForTests();
            fakeCalls = 0;
            var rTrim = CallHistoryVolatile(" btcusdt ", null);
            Check("udf instrument trim/uppercase + null limit default 100", rTrim is object[,] && lastInstrument == "BTCUSDT" && lastLimit == 100,
                "inst=" + lastInstrument + " limit=" + lastLimit + " type=" + (rTrim == null ? "null" : rTrim.GetType().Name));
            CryptoFunctions.ResetCacheForTests();
            fakeCalls = 0;
            var rMissing = CallHistoryVolatile("BTCUSDT", ExcelMissing.Value);
            Check("udf ExcelMissing limit default 100", rMissing is object[,] && lastLimit == 100, "limit=" + lastLimit);
            CryptoFunctions.ResetCacheForTests();
            fakeCalls = 0;
            var rEmpty = CallHistoryVolatile("BTCUSDT", ExcelEmpty.Value);
            Check("udf ExcelEmpty limit default 100", rEmpty is object[,] && lastLimit == 100, "limit=" + lastLimit);

            // Concurrent same key + N sequential calls within cooldown => <= 1 real fetch.
            CryptoFunctions.ResetCacheForTests();
            fakeCalls = 0;
            fakeNow = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            Func<string, int, CryptoFunctions.HistoryResult> slowFetch = (inst, lim) =>
            {
                Interlocked.Increment(ref fakeCalls);
                Thread.Sleep(80);
                return new CryptoFunctions.HistoryResult { Table = bigTable };
            };
            CryptoFunctions.FetchOverrideForTests = slowFetch;
            int validMatrices = 0;
            Parallel.For(0, 20, i =>
            {
                var r = CallHistoryVolatile("BTCUSDT", 10);
                if (r is object[,] && ((object[,])r).GetLength(0) == 21) Interlocked.Increment(ref validMatrices);
            });
            Check("udf volatile concurrent same key single-flight", CryptoFunctions.RequestCount == 1 && fakeCalls == 1 && validMatrices == 20,
                "req=" + CryptoFunctions.RequestCount + " fake=" + fakeCalls + " ok=" + validMatrices);

            for (int i = 0; i < 100; i++)
            {
                var r = CallHistoryVolatile("BTCUSDT", 10);
                if (!(r is object[,])) Check("udf volatile cached return " + i, false);
            }
            Check("udf volatile 100 sequential recalculations within cooldown <=1 fetch", CryptoFunctions.RequestCount == 1 && fakeCalls == 1,
                "req=" + CryptoFunctions.RequestCount + " fake=" + fakeCalls);

            fakeNow = fakeNow.AddSeconds(6);
            CallHistoryVolatile("BTCUSDT", 10);
            Check("udf volatile still cached before cooldown expires", CryptoFunctions.RequestCount == 1, "req=" + CryptoFunctions.RequestCount);
            fakeNow = fakeNow.AddSeconds(2); // total 8s > 7s
            CallHistoryVolatile("BTCUSDT", 10);
            Check("udf volatile refetches after cooldown", CryptoFunctions.RequestCount == 2 && fakeCalls == 2,
                "req=" + CryptoFunctions.RequestCount + " fake=" + fakeCalls);

            // Non-volatile: shares state but allows explicit refresh after micro-cache; no long cooldown.
            CryptoFunctions.FetchOverrideForTests = successFetch;
            CryptoFunctions.ResetCacheForTests();
            fakeCalls = 0;
            fakeNow = new DateTime(2026, 1, 1, 13, 0, 0, DateTimeKind.Utc);
            var n1 = CallHistory("BTCUSDT", 10);
            var n2 = CallHistory("BTCUSDT", 10); // same instant => micro-cache/single-flight
            Check("udf nonvolatile first fetch + immediate burst cache", n1 is object[,] && n2 is object[,] && CryptoFunctions.RequestCount == 1,
                "req=" + CryptoFunctions.RequestCount);
            fakeNow = fakeNow.AddSeconds(2); // > 1.5s micro-cache, < 7s cooldown
            var n3 = CallHistory("BTCUSDT", 10);
            Check("udf nonvolatile allows explicit refresh after micro-cache", n3 is object[,] && CryptoFunctions.RequestCount == 2,
                "req=" + CryptoFunctions.RequestCount);
            var n4 = CallHistory("BTCUSDT", 10);
            Check("udf nonvolatile immediate repeat uses short cache", n4 is object[,] && CryptoFunctions.RequestCount == 2,
                "req=" + CryptoFunctions.RequestCount);

            // Non-volatile updates when arguments change (different key) and volatile uses that fresh cache.
            var otherKey = CallHistory("ETHUSDT", 5);
            Check("udf nonvolatile different key fetches separately", otherKey is object[,] && CryptoFunctions.RequestCount == 3,
                "req=" + CryptoFunctions.RequestCount);
            var volOther = CallHistoryVolatile("ETHUSDT", 5);
            Check("udf volatile shares fresh cache from other UDF", volOther is object[,] && CryptoFunctions.RequestCount == 3,
                "req=" + CryptoFunctions.RequestCount);

            // Multiple keys concurrent: one fetch per key.
            CryptoFunctions.ResetCacheForTests();
            fakeCalls = 0;
            int fakeDone = 0;
            Func<string, int, CryptoFunctions.HistoryResult> slowFetch2 = (inst, lim) =>
            {
                Interlocked.Increment(ref fakeCalls);
                Thread.Sleep(50);
                Interlocked.Increment(ref fakeDone);
                return new CryptoFunctions.HistoryResult { Table = bigTable };
            };
            CryptoFunctions.FetchOverrideForTests = slowFetch2;
            Parallel.For(0, 40, i =>
            {
                string inst = (i % 2 == 0) ? "BTCUSDT" : "ETHUSDT";
                int lim = (i % 4 < 2) ? 5 : 10;
                CallHistoryVolatile(inst, lim);
            });
            WaitUntil(() => Volatile.Read(ref fakeCalls) >= 4 && Volatile.Read(ref fakeDone) >= 4, 5000);
            Check("udf volatile multiple keys single-flight per key",
                CryptoFunctions.RequestCount == 4 && fakeCalls == 4 && fakeDone == 4,
                "req=" + CryptoFunctions.RequestCount + " fake=" + fakeCalls + " done=" + fakeDone);

            // Error cached short period, then retry and recover.
            CryptoFunctions.ResetCacheForTests();
            fakeCalls = 0;
            fakeNow = new DateTime(2026, 1, 1, 14, 0, 0, DateTimeKind.Utc);
            bool fail = true;
            CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
            {
                Interlocked.Increment(ref fakeCalls);
                if (fail) return new CryptoFunctions.HistoryResult { Error = "boom" };
                return new CryptoFunctions.HistoryResult { Table = bigTable };
            };
            var e1 = CallHistoryVolatile("BTCUSDT", 10);
            var e2 = CallHistoryVolatile("BTCUSDT", 10);
            Check("udf error cached short", object.Equals(e1, ExcelError.ExcelErrorNA) && object.Equals(e2, ExcelError.ExcelErrorNA) &&
                CryptoFunctions.RequestCount == 1 && fakeCalls == 1, "req=" + CryptoFunctions.RequestCount);
            fakeNow = fakeNow.AddSeconds(3); // < 7s error cache
            CallHistoryVolatile("BTCUSDT", 10);
            Check("udf error still cached before TTL", CryptoFunctions.RequestCount == 1, "req=" + CryptoFunctions.RequestCount);
            fakeNow = fakeNow.AddSeconds(5); // > TTL
            fail = false;
            var recovered = CallHistoryVolatile("BTCUSDT", 10);
            Check("udf error retries after TTL and recovers", recovered is object[,] && CryptoFunctions.RequestCount == 2 && fakeCalls == 2,
                "req=" + CryptoFunctions.RequestCount + " type=" + (recovered == null ? "null" : recovered.GetType().Name));

            // Rate limit backoff.
            CryptoFunctions.ResetCacheForTests();
            fakeCalls = 0;
            fakeNow = new DateTime(2026, 1, 1, 15, 0, 0, DateTimeKind.Utc);
            CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
            {
                Interlocked.Increment(ref fakeCalls);
                return new CryptoFunctions.HistoryResult { Error = "rate", RateLimited = true, RetryAfterSec = 30 };
            };
            var rl1 = CallHistoryVolatile("BTCUSDT", 10);
            fakeNow = fakeNow.AddSeconds(10);
            var rl2 = CallHistoryVolatile("BTCUSDT", 10);
            Check("udf rate limit backoff respected", object.Equals(rl1, ExcelError.ExcelErrorNA) && object.Equals(rl2, ExcelError.ExcelErrorNA) &&
                fakeCalls == 1, "fake=" + fakeCalls);
            fakeNow = fakeNow.AddSeconds(25);
            CallHistoryVolatile("BTCUSDT", 10);
            Check("udf rate limit retries after backoff", fakeCalls == 2, "fake=" + fakeCalls);

            // Cleanup seams and restore main config.
            CryptoFunctions.FetchOverrideForTests = null;
            CryptoFunctions.UtcNowForTests = null;
            CryptoFunctions.ResetCacheForTests();
            ApplyRtdLogConfig(InitialConfigPath());
            SetAdapterConfig(InitialConfigPath());
        }
    }
}
