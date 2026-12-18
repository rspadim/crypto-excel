using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CryptoRtdXll;
using ExcelDna.Integration;
using Newtonsoft.Json.Linq;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static bool R9WellFormed(string text)
        {
            if (text == null) return true;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])) return false;
                    i++;
                }
                else if (char.IsLowSurrogate(c)) return false;
            }
            return true;
        }

        static bool R9HasForbiddenOneLineChars(string text)
        {
            if (text == null) return false;
            foreach (char c in text)
            {
                if (c == '\r' || c == '\n' || c == '\t' || c == '\u2028' || c == '\u2029' || c == '\u0085' || c == '\0')
                    return true;
                if (!char.IsSurrogate(c))
                {
                    var cat = CharUnicodeInfo.GetUnicodeCategory(c);
                    if (cat == UnicodeCategory.Control || cat == UnicodeCategory.LineSeparator ||
                        cat == UnicodeCategory.ParagraphSeparator || cat == UnicodeCategory.Format)
                        return true;
                }
            }
            return false;
        }

        static string R9CountLogLines(string dir, string marker)
        {
            string text = ReadLog(dir);
            return text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Count(l => l.Contains(marker)).ToString(CultureInfo.InvariantCulture);
        }

        static string R9FindMarkerLine(string dir, string marker)
        {
            string text = ReadLog(dir);
            return text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(l => l.Contains(marker)) ?? string.Empty;
        }

        static void TestUdfBuildTableInvariantAndMalformed()
        {
            Console.WriteLine("=== UDF BuildTable numeric tokens/invariant cultures + malformed rows ===");
            var oldCulture = Thread.CurrentThread.CurrentCulture;
            try
            {
                bool allCultures = true;
                string detail = "";
                foreach (string cultureName in new[] { "pt-BR", "en-US", "de-DE" })
                {
                    Thread.CurrentThread.CurrentCulture = new CultureInfo(cultureName);
                    var arr = JArray.Parse(
                        "[{\"id\":7042801897,\"price\":44917.45,\"qty\":0.03274,\"time\":1765940000123,\"isBestMatch\":true,\"isBuyerMaker\":false}," +
                        "{\"id\":7042801898,\"price\":1.5e-5,\"qty\":1e-8,\"time\":1765940001456,\"isBestMatch\":false,\"isBuyerMaker\":true}]");
                    var table = (object[,])CallStatic(typeof(CryptoFunctions), "BuildTable", "BTCUSDT", arr);
                    DateTime expectedTime = DateTimeOffset.FromUnixTimeMilliseconds(1765940000123L).LocalDateTime;
                    bool ok = table.GetLength(0) == 3 && table.GetLength(1) == 7 &&
                        (long)table[1, 1] == 7042801897L &&
                        (decimal)table[1, 2] == 44917.45m &&
                        (decimal)table[1, 3] == 0.03274m &&
                        (DateTime)table[1, 4] == expectedTime &&
                        (bool)table[1, 5] && !(bool)table[1, 6] &&
                        (long)table[2, 1] == 7042801898L &&
                        (decimal)table[2, 2] == 0.000015m &&
                        (decimal)table[2, 3] == 0.00000001m &&
                        (bool)table[2, 5] == false && (bool)table[2, 6];
                    if (!ok)
                    {
                        allCultures = false;
                        detail += cultureName + ": price=" + table[1, 2] + " qty=" + table[1, 3] + " sci=" + table[2, 2] + "/" + table[2, 3] + "; ";
                    }
                }
                Check("udf BuildTable numeric JSON tokens robust in pt-BR/en-US/de-DE", allCultures, detail);

                // String tokens keep working (contract from Binance JSON).
                Thread.CurrentThread.CurrentCulture = new CultureInfo("pt-BR");
                var strArr = JArray.Parse("[{\"id\":\"7042801897\",\"price\":\"44917.45\",\"qty\":\"0.03274\",\"time\":\"1765940000123\",\"isBestMatch\":\"true\",\"isBuyerMaker\":\"false\"}]");
                var strTable = (object[,])CallStatic(typeof(CryptoFunctions), "BuildTable", "BTCUSDT", strArr);
                Check("udf BuildTable string tokens pt-BR remain correct",
                    strTable.GetLength(0) == 2 && (decimal)strTable[1, 2] == 44917.45m && (decimal)strTable[1, 3] == 0.03274m &&
                    (long)strTable[1, 1] == 7042801897L && (bool)strTable[1, 5] && !(bool)strTable[1, 6],
                    "price=" + strTable[1, 2] + " qty=" + strTable[1, 3]);

                // Malformed/partial rows are skipped: never publish 0/false/1899/1970 rows.
                var badArr = JArray.Parse(
                    "[{\"id\":\"notid\",\"price\":\"abc\",\"qty\":null,\"time\":\"badtime\"}," +
                    "{\"id\":9,\"price\":\"2.5\",\"qty\":\"1\",\"time\":1700000000,\"isBestMatch\":true,\"isBuyerMaker\":false}," +
                    "{\"id\":10,\"price\":\"3.5\",\"qty\":\"1\",\"time\":1765940000123,\"isBestMatch\":true,\"isBuyerMaker\":false}," +
                    "{\"id\":11,\"price\":\"0\",\"qty\":\"1\",\"time\":1765940000123,\"isBestMatch\":true,\"isBuyerMaker\":false}," +
                    "{\"id\":12,\"price\":\"2.5\",\"qty\":\"0\",\"time\":1765940000123,\"isBestMatch\":true,\"isBuyerMaker\":false}," +
                    "{\"id\":13,\"price\":\"2.5\",\"qty\":\"1\",\"time\":1765940000123,\"isBestMatch\":\"maybe\",\"isBuyerMaker\":false}," +
                    "123,\"str\",null," +
                    "{\"id\":14,\"price\":\"2.5\",\"qty\":\"1\",\"time\":1765940000123,\"isBestMatch\":true,\"isBuyerMaker\":false}]");
                var badTable = (object[,])CallStatic(typeof(CryptoFunctions), "BuildTable", "BTCUSDT", badArr);
                Check("udf BuildTable skips malformed/partial rows (no fake 0/false/1970)",
                    badTable.GetLength(0) == 3 && badTable.GetLength(1) == 7 &&
                    (long)badTable[1, 1] == 10L && (decimal)badTable[1, 2] == 3.5m && (decimal)badTable[1, 3] == 1m &&
                    (long)badTable[2, 1] == 14L && (decimal)badTable[2, 2] == 2.5m && (decimal)badTable[2, 3] == 1m &&
                    (DateTime)badTable[2, 4] == DateTimeOffset.FromUnixTimeMilliseconds(1765940000123L).LocalDateTime &&
                    (bool)badTable[2, 5] && !(bool)badTable[2, 6],
                    "rows=" + badTable.GetLength(0) + " id1=" + badTable[1, 1] + " price1=" + badTable[1, 2] + " id2=" + badTable[2, 1] + " time2=" + badTable[2, 4]);

                var allBad = JArray.Parse("[{\"id\":9,\"price\":\"2.5\",\"qty\":\"1\",\"time\":1700000000,\"isBestMatch\":true,\"isBuyerMaker\":false},{\"id\":10,\"price\":\"x\",\"qty\":\"1\",\"time\":1765940000123,\"isBestMatch\":true,\"isBuyerMaker\":false}]");
                var empty = (object[,])CallStatic(typeof(CryptoFunctions), "BuildTable", "BTCUSDT", new JArray());
                var noValid = (object[,])CallStatic(typeof(CryptoFunctions), "BuildTable", "BTCUSDT", allBad);
                Check("udf BuildTable invalid/empty payload -> header-only 1x7",
                    empty.GetLength(0) == 1 && empty.GetLength(1) == 7 && noValid.GetLength(0) == 1 && noValid.GetLength(1) == 7 &&
                    (string)empty[0, 0] == "SYMBOL" && (string)noValid[0, 6] == "BUYER_IS_MAKER",
                    "emptyRows=" + empty.GetLength(0) + " invalidRows=" + noValid.GetLength(0));

                // CachedHistory.FromTable rejects coercion of malformed rows to zero/MinValue.
                var cachedType = typeof(CryptoFunctions).GetNestedType("CachedHistory", BindingFlags.NonPublic);
                var fromTable = cachedType.GetMethod("FromTable", BindingFlags.Public | BindingFlags.Static);
                var malformed = new object[2, 7];
                malformed[0, 0] = "SYMBOL"; malformed[1, 0] = "BTCUSDT"; malformed[1, 1] = 0L;
                malformed[1, 2] = 0m; malformed[1, 3] = 0m; malformed[1, 4] = DateTime.MinValue;
                malformed[1, 5] = false; malformed[1, 6] = false;
                var cachedBad = fromTable.Invoke(null, new object[] { malformed, "BTCUSDT" });
                var validTable = BuildFakeTable(2);
                var cachedValid = fromTable.Invoke(null, new object[] { validTable, "BTCUSDT" });
                var cachedHeader = fromTable.Invoke(null, new object[] { empty, "BTCUSDT" });
                bool headerOk = cachedHeader != null && (int)Field(cachedHeader, "RowCount") == 0 &&
                    ((object[,])Call(cachedHeader, "ToTable")).GetLength(0) == 1;
                Check("udf CachedHistory.FromTable rejects malformed zero/MinValue rows and keeps header-only",
                    cachedBad == null && cachedValid != null && (int)Field(cachedValid, "RowCount") == 2 && headerOk,
                    "bad=" + (cachedBad == null ? "null" : "accepted") + " validRows=" +
                    (cachedValid != null ? Field(cachedValid, "RowCount").ToString() : "null") + " header=" + headerOk);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = oldCulture;
            }
        }

        static void TestUdfLimitNumericTypesAndHeaderOnly()
        {
            Console.WriteLine("=== UDF limit numeric types/exact decimal + header-only cache/override ===");
            string initialCfg = InitialConfigPath();
            string cfgDir = NewTempDir("udf-r9-limits");
            string cfgPath = cfgDir + "\\config.json";
            int oldWait = CryptoFunctions.WaitTimeoutOverrideMsForTests;
            try
            {
                WriteConfig(cfgPath, ConfigJson(cfgDir + "\\logs", "Info", null, null, 3600));
                ApplyRtdLogConfig(cfgPath);
                SetAdapterConfig(cfgPath);
                var fakeNow = new DateTime(2026, 7, 1, 10, 0, 0, DateTimeKind.Utc);
                CryptoFunctions.UtcNowForTests = () => fakeNow;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = 4000;
                var table = BuildFakeTable(2);
                int calls = 0, last = -1;
                CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
                {
                    Interlocked.Increment(ref calls);
                    last = lim;
                    return new CryptoFunctions.HistoryResult { Table = table };
                };

                var validArgs = new (object Arg, int Expected)[]
                {
                    (1, 1), (500, 500), (10m, 10), (10.0m, 10), (10.0d, 10), (10.0f, 10),
                    ((short)10, 10), ((byte)10, 10), (10L, 10), (null, 100), (ExcelMissing.Value, 100), (ExcelEmpty.Value, 100)
                };
                bool validOk = true;
                string validDetail = "";
                foreach (var item in validArgs)
                {
                    CryptoFunctions.ResetCacheForTests();
                    calls = 0; last = -1;
                    var r = CallHistoryVolatile("BTCUSDT", item.Arg);
                    bool ok = r is object[,] && calls == 1 && last == item.Expected;
                    if (!ok)
                    {
                        validOk = false;
                        validDetail += "arg=" + (item.Arg ?? "<null>") + "->" + (r == null ? "null" : r.GetType().Name) +
                            " last=" + last + " calls=" + calls + "; ";
                    }
                }
                Check("udf limit valid integer/decimal/double/float/type-missing matrix", validOk, validDetail);

                object[] invalidArgs =
                {
                    10.0000000000000001m, 500.0000000000000000001m, 0, 501, -1, 5.5,
                    "10", " 10 ", true, double.NaN, double.PositiveInfinity, DateTime.UtcNow,
                    new object(), DBNull.Value, ExcelError.ExcelErrorNA, Type.Missing
                };
                bool invalidOk = true;
                string invalidDetail = "";
                foreach (var arg in invalidArgs)
                {
                    CryptoFunctions.ResetCacheForTests();
                    calls = 0; last = -1;
                    var r = CallHistoryVolatile("BTCUSDT", arg);
                    if (!object.Equals(r, ExcelError.ExcelErrorValue) || calls != 0)
                    {
                        invalidOk = false;
                        invalidDetail += "arg=" + (arg == null ? "<null>" : arg.ToString()) + " res=" + r + " calls=" + calls + "; ";
                    }
                }
                Check("udf limit fractional/invalid args return #VALUE! without fetch", invalidOk, invalidDetail);

                // Header-only result from network/override is a valid table and cache returns
                // independent copies (mutating one never corrupts the cached header).
                CryptoFunctions.ResetCacheForTests();
                calls = 0;
                var header = new object[1, 7];
                header[0, 0] = "SYMBOL"; header[0, 1] = "TRADE_ID"; header[0, 2] = "PRICE";
                header[0, 3] = "QUANTITY"; header[0, 4] = "TRADE_TIME"; header[0, 5] = "IS_BEST_MATCH"; header[0, 6] = "BUYER_IS_MAKER";
                CryptoFunctions.FetchOverrideForTests = (inst, lim) => { Interlocked.Increment(ref calls); return new CryptoFunctions.HistoryResult { Table = header }; };
                var h1 = CallHistoryVolatile("HEADUSDT", 5) as object[,];
                h1[0, 0] = "MUTATED";
                var h2 = CallHistoryVolatile("HEADUSDT", 5) as object[,];
                Check("udf header-only result cached and clone isolates mutation",
                    h1 != null && h1.GetLength(0) == 1 && h1.GetLength(1) == 7 &&
                    h2 != null && h2.GetLength(0) == 1 && (string)h2[0, 0] == "SYMBOL" && calls == 1,
                    "rows=" + (h1 == null ? -1 : h1.GetLength(0)) + " second=" + (h2 == null ? "null" : (string)h2[0, 0]) + " calls=" + calls);

                // FetchOverride returning malformed table must fail as #N/A, never cache zeros.
                CryptoFunctions.ResetCacheForTests();
                CryptoFunctions.FetchOverrideForTests = (inst, lim) => new CryptoFunctions.HistoryResult { Table = new object[2, 7] };
                var malformedResult = CallHistoryVolatile("BADTBLUSDT", 5);
                Check("udf malformed override table fails #N/A without zero cache",
                    object.Equals(malformedResult, ExcelError.ExcelErrorNA) && CryptoFunctions.CacheCount >= 0,
                    "res=" + malformedResult);
            }
            finally
            {
                CryptoFunctions.FetchOverrideForTests = null;
                CryptoFunctions.UtcNowForTests = null;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = oldWait;
                CryptoFunctions.ResetCacheForTests();
                ApplyRtdLogConfig(initialCfg);
                SetAdapterConfig(initialCfg);
            }
        }

        static void TestUdfHttpLoopback()
        {
            Console.WriteLine("=== UDF HTTP loopback: status/retry-after/invalid JSON/timeout/numeric tokens ===");
            string initialCfg = InitialConfigPath();
            string cfgDir = NewTempDir("udf-r9-http");
            string cfgPath = cfgDir + "\\config.json";
            int oldWait = CryptoFunctions.WaitTimeoutOverrideMsForTests;
            string oldEndpoint = CryptoFunctions.HistoryEndpointOverrideForTests;
            var oldCulture = Thread.CurrentThread.CurrentCulture;
            try
            {
                WriteConfig(cfgPath, ConfigJson(cfgDir + "\\logs", "Info", null, null, 10));
                ApplyRtdLogConfig(cfgPath);
                SetAdapterConfig(cfgPath);
                var fakeNow = new DateTime(2026, 7, 2, 10, 0, 0, DateTimeKind.Utc);
                CryptoFunctions.UtcNowForTests = () => fakeNow;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = 3500;
                CryptoFunctions.FetchOverrideForTests = null;
                using (var server = new HttpTestServer { StatusCode = 200, Body = "[]", DelayMs = 0 })
                {
                    CryptoFunctions.HistoryEndpointOverrideForTests = server.BaseUrl;

                    // Numeric JSON tokens under pt-BR through the real FetchOnce/HTTP path.
                    Thread.CurrentThread.CurrentCulture = new CultureInfo("pt-BR");
                    server.StatusCode = 200; server.Body =
                        "[{\"id\":7042801897,\"price\":44917.45,\"qty\":0.03274,\"time\":1765940000123,\"isBestMatch\":true,\"isBuyerMaker\":false}]";
                    CryptoFunctions.ResetCacheForTests();
                    var numTable = CallHistoryVolatile("BTCUSDT", 5) as object[,];
                    Check("udf HTTP 200 valid numeric JSON pt-BR parses table",
                        numTable != null && numTable.GetLength(0) == 2 && numTable.GetLength(1) == 7 &&
                        (decimal)numTable[1, 2] == 44917.45m && (decimal)numTable[1, 3] == 0.03274m &&
                        (long)numTable[1, 1] == 7042801897L && server.Requests == 1,
                        "rows=" + (numTable == null ? -1 : numTable.GetLength(0)) + " req=" + server.Requests);
                    Thread.CurrentThread.CurrentCulture = oldCulture;

                    // 200 [] -> header-only table.
                    CryptoFunctions.ResetCacheForTests(); fakeNow = fakeNow.AddMinutes(1);
                    server.StatusCode = 200; server.Body = "[]";
                    int before = server.Requests;
                    var emptyTable = CallHistoryVolatile("ETHUSDT", 5) as object[,];
                    Check("udf HTTP 200 empty array returns header-only",
                        emptyTable != null && emptyTable.GetLength(0) == 1 && emptyTable.GetLength(1) == 7 && server.Requests == before + 1,
                        "rows=" + (emptyTable == null ? -1 : emptyTable.GetLength(0)) + " req=" + server.Requests);

                    // 200 invalid JSON / object -> short #N/A, cached 2s for non-volatile, recovers.
                    CryptoFunctions.ResetCacheForTests(); fakeNow = fakeNow.AddMinutes(1);
                    server.StatusCode = 200; server.Body = "not json";
                    before = server.Requests;
                    var badJson = CallHistory("BADJSONUSDT", 5);
                    bool badCached = object.Equals(CallHistory("BADJSONUSDT", 5), ExcelError.ExcelErrorNA) && server.Requests == before + 1;
                    fakeNow = fakeNow.AddSeconds(3);
                    server.Body = "[]";
                    var badRecovered = CallHistory("BADJSONUSDT", 5) as object[,];
                    Check("udf HTTP invalid JSON -> #N/A cached short then recovers",
                        object.Equals(badJson, ExcelError.ExcelErrorNA) && badCached && badRecovered != null &&
                        badRecovered.GetLength(0) == 1 && server.Requests == before + 2,
                        "res=" + badJson + " req=" + server.Requests);

                    // 500 -> #N/A + retry after error TTL.
                    CryptoFunctions.ResetCacheForTests(); fakeNow = fakeNow.AddMinutes(1);
                    server.StatusCode = 500; server.Body = "server error";
                    before = server.Requests;
                    var err500 = CallHistory("ERR500USDT", 5);
                    fakeNow = fakeNow.AddSeconds(3);
                    server.StatusCode = 200; server.Body = "[]";
                    var rec500 = CallHistory("ERR500USDT", 5) as object[,];
                    Check("udf HTTP 500 -> #N/A cached short then recovers",
                        object.Equals(err500, ExcelError.ExcelErrorNA) && rec500 != null && server.Requests == before + 2,
                        "res=" + err500 + " req=" + server.Requests);

                    // 429 Retry-After: 2 -> backoff/error cache, then succeeds.
                    CryptoFunctions.ResetCacheForTests(); fakeNow = fakeNow.AddMinutes(1);
                    server.StatusCode = 429; server.Body = "rate limited"; server.RetryAfter = "2";
                    before = server.Requests;
                    var rl = CallHistory("RLUSDT", 5);
                    fakeNow = fakeNow.AddSeconds(1);
                    var rlWait = CallHistory("RLUSDT", 5);
                    bool noExtra = server.Requests == before + 1;
                    fakeNow = fakeNow.AddSeconds(2);
                    server.StatusCode = 200; server.RetryAfter = ""; server.Body = "[]";
                    var rlRec = CallHistory("RLUSDT", 5) as object[,];
                    Check("udf HTTP 429 Retry-After respected then recovers",
                        object.Equals(rl, ExcelError.ExcelErrorNA) && object.Equals(rlWait, ExcelError.ExcelErrorNA) &&
                        noExtra && rlRec != null && server.Requests == before + 2,
                        "rl=" + rl + " req=" + server.Requests + " rec=" + (rlRec != null));

                    // 503 without Retry-After -> default 30s backoff (no retry while backoff even after error TTL).
                    CryptoFunctions.ResetCacheForTests(); fakeNow = fakeNow.AddMinutes(1);
                    server.StatusCode = 503; server.Body = "unavailable"; server.RetryAfter = "0";
                    before = server.Requests;
                    var rl503 = CallHistory("RL503USDT", 5);
                    fakeNow = fakeNow.AddSeconds(5);
                    var rl503Backoff = CallHistory("RL503USDT", 5);
                    bool noBackoffRetry = server.Requests == before + 1;
                    fakeNow = fakeNow.AddSeconds(26);
                    server.StatusCode = 200; server.Body = "[]";
                    var rl503Rec = CallHistory("RL503USDT", 5) as object[,];
                    Check("udf HTTP 503 default 30s backoff blocks retry then recovers",
                        object.Equals(rl503, ExcelError.ExcelErrorNA) && object.Equals(rl503Backoff, ExcelError.ExcelErrorNA) &&
                        noBackoffRetry && rl503Rec != null && server.Requests == before + 2,
                        "res=" + rl503 + " req=" + server.Requests);

                    // Slow HTTP response -> bounded UDF wait (#N/A), then recovery.
                    CryptoFunctions.ResetCacheForTests(); fakeNow = fakeNow.AddMinutes(1);
                    server.StatusCode = 200; server.Body = "[]"; server.DelayMs = 1000;
                    CryptoFunctions.WaitTimeoutOverrideMsForTests = 180;
                    before = server.Requests;
                    var sw = Stopwatch.StartNew();
                    var slow = CallHistory("SLOWUSDT", 5);
                    sw.Stop();
                    CryptoFunctions.WaitTimeoutOverrideMsForTests = 3500;
                    server.DelayMs = 0;
                    Thread.Sleep(300);
                    fakeNow = fakeNow.AddSeconds(3);
                    var slowRec = CallHistory("SLOWUSDT", 5) as object[,];
                    Check("udf HTTP slow response returns #N/A bounded and later recovers",
                        object.Equals(slow, ExcelError.ExcelErrorNA) && sw.ElapsedMilliseconds < 1500 && slowRec != null &&
                        server.Requests >= before + 2,
                        "res=" + slow + " ms=" + sw.ElapsedMilliseconds + " req=" + server.Requests + " rec=" + (slowRec != null));
                }
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = oldCulture;
                CryptoFunctions.HistoryEndpointOverrideForTests = oldEndpoint;
                CryptoFunctions.FetchOverrideForTests = null;
                CryptoFunctions.UtcNowForTests = null;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = oldWait;
                CryptoFunctions.ResetCacheForTests();
                ApplyRtdLogConfig(initialCfg);
                SetAdapterConfig(initialCfg);
            }
        }

        static void TestRtdLogSanitizationAndWriter()
        {
            Console.WriteLine("=== RtdLog sanitize/truncate UTF-16 + TextWriter level/throttle + level aliases ===");
            string root = NewTempDir("log-r9");
            string initialCfg = InitialConfigPath();
            try
            {
                string s1 = RtdLog.SanitizeOneLine(new string('F', 39) + "😀" + "tail", 40);
                string s2 = RtdLog.SanitizeOneLine(new string('F', 38) + "😀" + "tail", 40);
                string s3 = RtdLog.SanitizeOneLine("A\r\nB\u2028C\u2029D\u0085E\u200bF", 40);
                string t1 = RtdLog.Truncate(new string('O', 39) + "😀" + "tail", 40);
                string d1 = RtdLog.DescribeValue(new string('D', 39) + "😀" + "tail");
                string d2 = RtdLog.DescribeArgs(new[] { new string('A', 39) + "😀" + "tail", "ok" });
                Check("RtdLog sanitize/truncate/describe keep well-formed UTF-16 and one line",
                    R9WellFormed(s1) && R9WellFormed(s2) && R9WellFormed(s3) && R9WellFormed(t1) &&
                    R9WellFormed(d1) && R9WellFormed(d2) &&
                    s1.Length <= 43 && s2.Length <= 43 && t1.Length <= 43 &&
                    !R9HasForbiddenOneLineChars(s1) && !R9HasForbiddenOneLineChars(s3) &&
                    !R9HasForbiddenOneLineChars(t1) && !R9HasForbiddenOneLineChars(d2),
                    "s1len=" + s1.Length + " s2len=" + s2.Length + " t1len=" + t1.Length + " s3=[" + s3 + "]");

                // Server validation messages with surrogate/Unicode fields must stay short/well-formed.
                object srv = MakeServer();
                string fieldErr = ConnectCore(srv, MakeTopic(srv, 1), "BINANCE", "BTCUSDT", new string('F', 39) + "😀" + "tail");
                string originErr = ConnectCore(srv, MakeTopic(srv, 2), new string('O', 39) + "😀" + "tail", "BTCUSDT", "BID");
                Check("server messages with emoji/invalid args stay well-formed/short",
                    fieldErr.StartsWith("ERROR: Unsupported field:") && originErr.StartsWith("ERROR: Unsupported origin:") &&
                    R9WellFormed(fieldErr) && R9WellFormed(originErr) && !R9HasForbiddenOneLineChars(fieldErr) &&
                    !R9HasForbiddenOneLineChars(originErr) && fieldErr.Length <= 90 && originErr.Length <= 90,
                    "fieldLen=" + fieldErr.Length + " originLen=" + originErr.Length + " field=" + fieldErr);

                // Writer level detection / injection / distinct throttle.
                string logDir = Path.Combine(root, "writer");
                string cfgPath = Path.Combine(root, "writer.json");
                WriteConfig(cfgPath, ConfigJson(logDir, "Trace", null, null, 10));
                ApplyRtdLogConfig(cfgPath);
                LogThrottle.ResetForTests();
                var writer = new RtdLogTextWriter("WriterR9");
                writer.WriteLine("2026-12-18 00:00:00|ERROR|WRITER-ERR-R9");
                writer.WriteLine("2026/12/18 00:00:00:123 | Warning | WRITER-WARN-A-R9");
                writer.WriteLine("2026/12/18 00:00:00:123 | Warning | WRITER-WARN-B-R9");
                writer.WriteLine("2026/12/18 00:00:00:123 | Warning | WRITER-WARN-A-R9");
                writer.WriteLine("payload|warn|NOT-A-LEVEL-R9");
                writer.WriteLine("line1\r\n2026-12-18 00:00:00|FATAL|INJECT-R9");
                writer.WriteLine("2026-12-18 00:00:00|FATAL|WRITER-FATAL-R9");
                writer.Write("split|ERROR"); writer.Write('\n');
                writer.WriteLine("LONG-R9-" + new string('x', 5000));
                writer.WriteLine((string)null);
                foreach (char ch in "CHAR-WRITER-R9") writer.Write(ch);
                writer.Write('\n');
                RtdLog.Flush();
                RtdLog.Shutdown();

                string log = ReadLog(logDir);
                string errLine = R9FindMarkerLine(logDir, "WRITER-ERR-R9");
                string warnALine = R9FindMarkerLine(logDir, "WRITER-WARN-A-R9");
                string warnBLine = R9FindMarkerLine(logDir, "WRITER-WARN-B-R9");
                string payloadLine = R9FindMarkerLine(logDir, "NOT-A-LEVEL-R9");
                string injectLine = R9FindMarkerLine(logDir, "INJECT-R9");
                string fatalLine = R9FindMarkerLine(logDir, "WRITER-FATAL-R9");
                string splitLine = R9FindMarkerLine(logDir, "split|ERROR");
                string longLine = R9FindMarkerLine(logDir, "LONG-R9-");
                string charLine = R9FindMarkerLine(logDir, "CHAR-WRITER-R9");
                Check("RtdLogTextWriter maps vendor timestamp levels and rejects payload injection",
                    errLine.Contains("|ERROR|pid=") && warnALine.Contains("|WARN|pid=") && warnBLine.Contains("|WARN|pid=") &&
                    payloadLine.Contains("|INFO|pid=") && !payloadLine.Contains("|WARN|pid=") &&
                    injectLine.Contains("|INFO|pid=") && !injectLine.Contains("|FATAL|pid=") &&
                    fatalLine.Contains("|FATAL|pid=") && splitLine.Contains("|INFO|pid=") && !splitLine.Contains("|ERROR|pid=") &&
                    charLine.Contains("|INFO|pid=") && R9CountLogLines(logDir, "WRITER-WARN-A-R9") == "1" &&
                    R9CountLogLines(logDir, "WRITER-WARN-B-R9") == "1" &&
                    R9CountLogLines(logDir, "INJECT-R9") == "1" &&
                    !R9HasForbiddenOneLineChars(injectLine) && longLine.Length < 2300,
                    "err=" + errLine + " payload=" + payloadLine + " inject=" + injectLine +
                    " warnA=" + R9CountLogLines(logDir, "WRITER-WARN-A-R9") + " warnB=" + R9CountLogLines(logDir, "WRITER-WARN-B-R9"));

                // Representative log.level aliases/whitespace/invalid.
                var cases = new (string Raw, string[] MustLog, string[] MustHide, string Warning)[]
                {
                    ("  debug  ", new[] { "DBG", "INF" }, new[] { "TRC" }, null),
                    ("Verbose", new[] { "TRC", "DBG" }, new string[0], null),
                    ("All", new[] { "TRC" }, new string[0], null),
                    ("0", new[] { "TRC" }, new string[0], null),
                    ("Warning", new[] { "WRN" }, new[] { "INF" }, null),
                    ("Critical", new[] { "FTL" }, new[] { "ERR" }, null),
                    ("5", new[] { "FTL" }, new[] { "ERR" }, null),
                    ("None", new string[0], new[] { "TRC", "DBG", "INF", "WRN", "ERR", "FTL" }, null),
                    ("Disabled", new string[0], new[] { "TRC", "DBG", "INF", "WRN", "ERR", "FTL" }, null),
                    ("6", new string[0], new[] { "TRC", "DBG", "INF", "WRN", "ERR", "FTL" }, null),
                    ("7", new[] { "INF" }, new[] { "DBG" }, "Invalid log.level"),
                    ("-1", new[] { "INF" }, new string[0], "Invalid log.level"),
                    ("infoo", new[] { "INF" }, new string[0], "Invalid log.level"),
                    ("DEBUG|INFO", new[] { "INF" }, new string[0], "Invalid log.level"),
                    ("", new[] { "INF" }, new string[0], "Invalid empty log.level"),
                    ("   ", new[] { "INF" }, new string[0], "Invalid empty log.level")
                };
                bool aliasesOk = true;
                string aliasDetail = "";
                int idx = 0;
                foreach (var c in cases)
                {
                    idx++;
                    string d = Path.Combine(root, "alias" + idx);
                    string cfg = Path.Combine(root, "alias" + idx + ".json");
                    WriteConfig(cfg, ConfigJson(d, c.Raw, null, null, 10));
                    ApplyRtdLogConfig(cfg);
                    var logger = RtdLog.For("Rtd");
                    logger.Trace("TRC-" + idx);
                    logger.Debug("DBG-" + idx);
                    logger.Info("INF-" + idx);
                    logger.Warn("WRN-" + idx);
                    logger.Error("ERR-" + idx);
                    logger.Fatal("FTL-" + idx);
                    RtdLog.Shutdown();
                    string text = ReadLog(d);
                    string tag = idx.ToString(CultureInfo.InvariantCulture);
                    bool ok = c.MustLog.All(m => text.Contains(m + "-" + tag));
                    if (ok)
                        ok = c.MustHide.All(m => !text.Contains(m + "-" + tag));
                    if (ok && c.Warning != null)
                        ok = text.Contains(c.Warning);
                    if (!ok)
                    {
                        aliasesOk = false;
                        aliasDetail += "raw=[" + c.Raw + "] hasTRC=" + text.Contains("TRC-" + tag) +
                            " hasDBG=" + text.Contains("DBG-" + tag) + " hasINF=" + text.Contains("INF-" + tag) +
                            " warn=" + text.Contains("Invalid") + "; ";
                    }
                }
                Check("log.level aliases/whitespace/invalid matrix + warnings", aliasesOk, aliasDetail);

                // Null level behaves as empty -> warning + Info.
                string nullDir = Path.Combine(root, "alias-null");
                string nullCfg = Path.Combine(root, "alias-null.json");
                WriteConfig(nullCfg, ConfigJson(nullDir, null, null, null, 10));
                ApplyRtdLogConfig(nullCfg);
                RtdLog.For("Rtd").Info("NULL-LEVEL-INF-R9");
                RtdLog.Shutdown();
                string nullLog = ReadLog(nullDir);
                Check("log.level null -> Invalid empty warning + Info fallback",
                    nullLog.Contains("NULL-LEVEL-INF-R9") && nullLog.Contains("Invalid empty log.level"),
                    nullLog.Length > 0 ? nullLog.Substring(0, Math.Min(300, nullLog.Length)) : "<empty>");
            }
            finally
            {
                ApplyRtdLogConfig(initialCfg);
                SetAdapterConfig(initialCfg);
                LogThrottle.ResetForTests();
            }
        }

        static void TestNLogExternalWrappersRelativeFallback()
        {
            Console.WriteLine("=== NLog external wrappers/relative paths/invalid fallback ===");
            string root = NewTempDir("nlog-r9");
            string initialCfg = InitialConfigPath();
            var oldFallback = RtdLog.FallbackLogDirectoriesForTests;
            var oldSafeRoot = RtdLog.SafeWriteFallbackRootForTests;
            try
            {
                // AsyncWrapper + BufferingWrapper around FileTarget must be accepted.
                foreach (string wrapper in new[] { "AsyncWrapper", "BufferingWrapper" })
                {
                    string dir = Path.Combine(root, "wrap-" + wrapper);
                    Directory.CreateDirectory(dir);
                    string xmlPath = Path.Combine(root, "wrap-" + wrapper + ".config");
                    string xml = "<nlog xmlns=\"http://www.nlog-project.org/schemas/NLog.xsd\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                        "<targets><target name=\"a\" xsi:type=\"" + wrapper + "\">" +
                        "<target name=\"f\" xsi:type=\"File\" fileName=\"${var:logDir}/wrapped-" + wrapper + ".log\" layout=\"${level}|${message}\" keepFileOpen=\"false\" encoding=\"utf-8\" />" +
                        "</target></targets><rules><logger name=\"*\" minlevel=\"Trace\" writeTo=\"a\" /></rules></nlog>";
                    File.WriteAllText(xmlPath, xml, new UTF8Encoding(false));
                    string cfgPath = Path.Combine(root, "wrap-" + wrapper + ".json");
                    WriteConfig(cfgPath, ConfigJson(dir, "Trace", null, xmlPath, 10));
                    ApplyRtdLogConfig(cfgPath);
                    RtdLog.For("Startup").Info("WRAPPED-" + wrapper + "-MARKER-R9");
                    string logFile = RtdLog.LogFile;
                    RtdLog.Flush();
                    RtdLog.Shutdown();
                    string expected = Path.GetFullPath(Path.Combine(dir, "wrapped-" + wrapper + ".log"));
                    bool fileOk = File.Exists(expected) && File.ReadAllText(expected).Contains("WRAPPED-" + wrapper + "-MARKER-R9");
                    bool fallbackLog = File.Exists(Path.Combine(dir, "cryptortd.log")) &&
                        File.ReadAllText(Path.Combine(dir, "cryptortd.log")).Contains("no FileTarget");
                    Check("NLog external " + wrapper + " wrapping FileTarget is accepted",
                        string.Equals(Path.GetFullPath(logFile), expected, StringComparison.OrdinalIgnoreCase) && fileOk && !fallbackLog,
                        "logFile=" + logFile + " expected=" + expected + " fileOk=" + fileOk + " fallbackLog=" + fallbackLog);
                }

                // Relative FileTarget path resolved under log.directory (not process base dir).
                string relName = "rel-r9-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".log";
                string relDir = Path.Combine(root, "relative");
                Directory.CreateDirectory(relDir);
                string relXml = Path.Combine(root, "relative.config");
                File.WriteAllText(relXml,
                    "<nlog xmlns=\"http://www.nlog-project.org/schemas/NLog.xsd\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                    "<targets><target name=\"f\" xsi:type=\"File\" fileName=\"" + relName + "\" layout=\"${level}|${message}\" keepFileOpen=\"false\" encoding=\"utf-8\" /></targets>" +
                    "<rules><logger name=\"*\" minlevel=\"Trace\" writeTo=\"f\" /></rules></nlog>", new UTF8Encoding(false));
                string relCfg = Path.Combine(root, "relative.json");
                WriteConfig(relCfg, ConfigJson(relDir, "Trace", null, relXml, 10));
                ApplyRtdLogConfig(relCfg);
                RtdLog.For("Startup").Info("RELATIVE-R9-MARKER");
                string relLogFile = RtdLog.LogFile;
                RtdLog.Flush();
                RtdLog.Shutdown();
                string expectedRel = Path.GetFullPath(Path.Combine(relDir, relName));
                string baseDirFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, relName);
                bool relOk = Path.IsPathRooted(relLogFile) &&
                    string.Equals(Path.GetFullPath(relLogFile), expectedRel, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(expectedRel) && File.ReadAllText(expectedRel).Contains("RELATIVE-R9-MARKER") &&
                    !File.Exists(baseDirFile);
                if (File.Exists(baseDirFile)) { try { File.Delete(baseDirFile); } catch { } }
                Check("NLog external relative FileTarget resolved under log.directory",
                    relOk, "logFile=" + relLogFile + " expected=" + expectedRel + " baseFile=" + File.Exists(baseDirFile));

                // Invalid directory falls back through test seam (never touches user LOCALAPPDATA).
                string fallbackDir = Path.Combine(root, "fallback");
                string safeRoot = Path.Combine(root, "safe-fallback");
                string invalidConfigDir = Path.Combine(root, "configured-is-file");
                Directory.CreateDirectory(root);
                File.WriteAllText(invalidConfigDir, "not a directory");
                string fallbackCfg = Path.Combine(root, "fallback.json");
                WriteConfig(fallbackCfg, ConfigJson(invalidConfigDir, "Info", null, null, 10));
                RtdLog.FallbackLogDirectoriesForTests = new[] { fallbackDir };
                RtdLog.SafeWriteFallbackRootForTests = safeRoot;
                ApplyRtdLogConfig(fallbackCfg);
                RtdLog.For("Startup").Info("FALLBACK-R9-MARKER");
                string fallbackLogFile = RtdLog.LogFile;
                string fallbackLogDir = RtdLog.LogDirectory;
                RtdLog.Shutdown();
                string fallbackText = ReadLog(fallbackDir);
                Check("NLog invalid log.directory falls back with warning (seam isolated)",
                    string.Equals(Path.GetFullPath(fallbackLogDir), Path.GetFullPath(fallbackDir), StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFullPath(fallbackLogFile).StartsWith(Path.GetFullPath(fallbackDir), StringComparison.OrdinalIgnoreCase) &&
                    fallbackText.Contains("FALLBACK-R9-MARKER") &&
                    (fallbackText.Contains("Cannot use log.directory") || fallbackText.Contains("Invalid log.directory")),
                    "dir=" + fallbackLogDir + " log=" + fallbackLogFile + " hasWarn=" +
                    (fallbackText.Contains("Cannot use log.directory") || fallbackText.Contains("Invalid log.directory")));

                // Malformed/empty/unknown-target external XML -> warning + fallback built-in.
                string badDir = Path.Combine(root, "invalid-xml");
                string badXml = Path.Combine(root, "invalid.config");
                File.WriteAllText(badXml, "<nlog><targets><target name=\"f\" xsi:type=\"File\" fileName=\"\" /></targets><rules><logger name=\"*\" writeTo=\"missing\"/></rules></nlog>", new UTF8Encoding(false));
                string badCfg = Path.Combine(root, "invalid-xml.json");
                WriteConfig(badCfg, ConfigJson(badDir, "Info", null, badXml, 10));
                RtdLog.FallbackLogDirectoriesForTests = new[] { fallbackDir };
                RtdLog.SafeWriteFallbackRootForTests = safeRoot;
                ApplyRtdLogConfig(badCfg);
                RtdLog.For("Startup").Info("BADXML-FALLBACK-R9");
                RtdLog.Shutdown();
                string badText = ReadLog(badDir);
                Check("NLog external invalid XML falls back to built-in with warning",
                    badText.Contains("BADXML-FALLBACK-R9") && badText.Contains("Failed to load NLog config"),
                    badText.Length > 0 ? badText.Substring(0, Math.Min(300, badText.Length)) : "<empty>");
            }
            finally
            {
                RtdLog.FallbackLogDirectoriesForTests = oldFallback;
                RtdLog.SafeWriteFallbackRootForTests = oldSafeRoot;
                ApplyRtdLogConfig(initialCfg);
                SetAdapterConfig(initialCfg);
            }
        }

        static void TestConfigEdgesAndThrottle()
        {
            Console.WriteLine("=== config edge files/directory/locked/BOM/comments + throttle bounds ===");
            string root = NewTempDir("cfg-r9");
            string initialCfg = InitialConfigPath();
            try
            {
                string cfgPath = Path.Combine(root, "config.json");
                // 0 bytes / whitespace -> warning + defaults.
                File.WriteAllBytes(cfgPath, new byte[0]);
                SetAdapterConfig(cfgPath);
                var cfg = CryptoConfig.Current;
                bool zeroOk = cfg.ConfigFileFound && cfg.Warnings.Any(w => w.Contains("Invalid config.json")) && cfg.HistoryRefreshSec == 10;
                File.WriteAllText(cfgPath, "   \r\n  ", new UTF8Encoding(false));
                SetAdapterConfig(cfgPath);
                cfg = CryptoConfig.Current;
                bool spaceOk = cfg.Warnings.Any(w => w.Contains("Invalid config.json"));
                Check("config 0-byte/whitespace file -> warning+defaults", zeroOk && spaceOk,
                    "zero=" + zeroOk + " space=" + spaceOk);

                // UTF-8 BOM valid JSON accepted without warning.
                File.WriteAllText(cfgPath, "{\"historyRefreshSec\":7}", new UTF8Encoding(true));
                SetAdapterConfig(cfgPath);
                cfg = CryptoConfig.Current;
                Check("config UTF-8 BOM valid JSON accepted", cfg.ConfigFileFound && cfg.HistoryRefreshSec == 7 && cfg.Warnings.Count == 0,
                    "found=" + cfg.ConfigFileFound + " refresh=" + cfg.HistoryRefreshSec + " warns=" + string.Join("|", cfg.Warnings));

                // Comments and trailing comma accepted by JSON parser.
                File.WriteAllText(cfgPath, "{\n // comment\n \"historyRefreshSec\": 9,\n \"log\": { \"level\": \"Debug\" },\n}", new UTF8Encoding(false));
                SetAdapterConfig(cfgPath);
                cfg = CryptoConfig.Current;
                Check("config comments/trailing comma accepted", cfg.HistoryRefreshSec == 9 && cfg.LogLevelRaw == "Debug" && cfg.Warnings.Count == 0,
                    "refresh=" + cfg.HistoryRefreshSec + " level=" + cfg.LogLevelRaw + " warns=" + string.Join("|", cfg.Warnings));

                // config.json as a directory -> warning + defaults.
                string dirPath = Path.Combine(root, "config-dir", "config.json");
                Directory.CreateDirectory(dirPath);
                SetAdapterConfig(dirPath);
                cfg = CryptoConfig.Current;
                Check("config path is directory -> warning+defaults",
                    !cfg.ConfigFileFound && cfg.Warnings.Any(w => w.Contains("path is a directory")) && cfg.HistoryRefreshSec == 10,
                    string.Join("|", cfg.Warnings));

                // Locked config file -> warning, no exception.
                string lockPath = Path.Combine(root, "locked.json");
                WriteConfig(lockPath, "{\"historyRefreshSec\":8}");
                bool lockedWarn = false;
                using (var fs = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    SetAdapterConfig(lockPath);
                    cfg = CryptoConfig.Current;
                    lockedWarn = cfg.Warnings.Any(w => w.Contains("Invalid config.json")) && cfg.HistoryRefreshSec == 10;
                }
                Check("config locked file -> warning+defaults no exception", lockedWarn, "warns=" + string.Join("|", cfg.Warnings));

                // Fractional/textual historyRefreshSec accepted/rejected rules.
                File.WriteAllText(cfgPath, "{\"historyRefreshSec\":1.0}", new UTF8Encoding(false));
                SetAdapterConfig(cfgPath);
                bool r1 = CryptoConfig.Current.HistoryRefreshSec == 1 && CryptoConfig.Current.Warnings.Count == 0;
                File.WriteAllText(cfgPath, "{\"historyRefreshSec\":3600.0}", new UTF8Encoding(false));
                SetAdapterConfig(cfgPath);
                bool r3600 = CryptoConfig.Current.HistoryRefreshSec == 3600 && CryptoConfig.Current.Warnings.Count == 0;
                File.WriteAllText(cfgPath, "{\"historyRefreshSec\":0.0}", new UTF8Encoding(false));
                SetAdapterConfig(cfgPath);
                bool r0 = CryptoConfig.Current.HistoryRefreshSec == 10 && CryptoConfig.Current.Warnings.Count > 0;
                Check("config historyRefreshSec integral float bounds", r1 && r3600 && r0, "1=" + r1 + " 3600=" + r3600 + " 0=" + r0);

                // LogThrottle: first/duplicate/expiry, null/empty key default, bounded keys, parallel safe.
                LogThrottle.ResetForTests();
                bool t1 = LogThrottle.Allow("r9-key", 150);
                bool t2 = LogThrottle.Allow("r9-key", 150);
                Thread.Sleep(180);
                bool t3 = LogThrottle.Allow("r9-key", 150);
                bool nullKey = LogThrottle.Allow(null, 1000) && !LogThrottle.Allow("", 1000);
                LogThrottle.ResetForTests();
                for (int i = 0; i < 320; i++) LogThrottle.Allow("many-" + i, 60000);
                var slotsField = typeof(LogThrottle).GetField("Slots", BindingFlags.NonPublic | BindingFlags.Static);
                var slots = (IDictionary)slotsField.GetValue(null);
                int slotCount = slots != null ? slots.Count : -1;
                bool newestAllowed = LogThrottle.Allow("many-319", 60000) == false && LogThrottle.Allow("new-after-cap", 60000);
                bool parallelOk = true;
                try
                {
                    Parallel.For(0, 400, i => { LogThrottle.Allow("par-" + (i % 40), 5); });
                }
                catch { parallelOk = false; }
                Check("LogThrottle window/default key/bounded LRU/thread-safe",
                    t1 && !t2 && t3 && nullKey && slotCount > 0 && slotCount <= 256 && newestAllowed && parallelOk,
                    "t1=" + t1 + " t2=" + t2 + " t3=" + t3 + " null=" + nullKey + " slots=" + slotCount +
                    " newest=" + newestAllowed + " par=" + parallelOk);
            }
            finally
            {
                LogThrottle.ResetForTests();
                ApplyRtdLogConfig(initialCfg);
                SetAdapterConfig(initialCfg);
            }
        }

        static void TestUdfCacheErrorAndRateLimitEdges()
        {
            Console.WriteLine("=== UDF error cache TTL / rate-limit with cached table / override failures ===");
            string initialCfg = InitialConfigPath();
            string cfgDir = NewTempDir("udf-r9-cache");
            string cfgPath = cfgDir + "\\config.json";
            int oldWait = CryptoFunctions.WaitTimeoutOverrideMsForTests;
            try
            {
                WriteConfig(cfgPath, ConfigJson(cfgDir + "\\logs", "Info", null, null, 7));
                ApplyRtdLogConfig(cfgPath);
                SetAdapterConfig(cfgPath);
                var fakeNow = new DateTime(2026, 8, 1, 10, 0, 0, DateTimeKind.Utc);
                CryptoFunctions.UtcNowForTests = () => fakeNow;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = 4000;
                var table = BuildFakeTable(3);
                int calls = 0;

                // Non-volatile error cache TTL is 2s.
                CryptoFunctions.ResetCacheForTests();
                calls = 0;
                CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
                {
                    Interlocked.Increment(ref calls);
                    return calls == 1 ? new CryptoFunctions.HistoryResult { Error = "boom" } : new CryptoFunctions.HistoryResult { Table = table };
                };
                var e1 = CallHistory("ERRNVUSDT", 5);
                fakeNow = fakeNow.AddSeconds(1);
                var e2 = CallHistory("ERRNVUSDT", 5);
                fakeNow = fakeNow.AddSeconds(2);
                var e3 = CallHistory("ERRNVUSDT", 5);
                Check("udf nonvolatile error cached 2s then recovers",
                    object.Equals(e1, ExcelError.ExcelErrorNA) && object.Equals(e2, ExcelError.ExcelErrorNA) &&
                    e3 is object[,] && calls == 2,
                    "calls=" + calls + " e3=" + (e3 == null ? "null" : e3.GetType().Name));

                // Volatile error cache TTL = min(refreshSec,15) = 7s.
                CryptoFunctions.ResetCacheForTests();
                calls = 0;
                fakeNow = fakeNow.AddMinutes(1);
                CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
                {
                    Interlocked.Increment(ref calls);
                    return calls == 1 ? new CryptoFunctions.HistoryResult { Error = "boom" } : new CryptoFunctions.HistoryResult { Table = table };
                };
                var v1 = CallHistoryVolatile("ERRVUSDT", 5);
                fakeNow = fakeNow.AddSeconds(6);
                var v2 = CallHistoryVolatile("ERRVUSDT", 5);
                fakeNow = fakeNow.AddSeconds(2);
                var v3 = CallHistoryVolatile("ERRVUSDT", 5);
                Check("udf volatile error cached 7s (min refresh/15) then recovers",
                    object.Equals(v1, ExcelError.ExcelErrorNA) && object.Equals(v2, ExcelError.ExcelErrorNA) &&
                    v3 is object[,] && calls == 2,
                    "calls=" + calls + " v3=" + (v3 == null ? "null" : v3.GetType().Name));

                // Rate limit after a cached table keeps #N/A during backoff, even after
                // the short error TTL, then refreshes after Retry-After.
                CryptoFunctions.ResetCacheForTests();
                calls = 0;
                fakeNow = fakeNow.AddMinutes(1);
                CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
                {
                    Interlocked.Increment(ref calls);
                    if (calls == 1) return new CryptoFunctions.HistoryResult { Table = table };
                    if (calls == 2) return new CryptoFunctions.HistoryResult { Error = "rate limited", RateLimited = true, RetryAfterSec = 5 };
                    return new CryptoFunctions.HistoryResult { Table = table };
                };
                var okT = CallHistory("RLTBLUSDT", 5);
                fakeNow = fakeNow.AddSeconds(2); // > nonvolatile micro-cache -> explicit refresh hits rate limit
                var rlT = CallHistory("RLTBLUSDT", 5);
                fakeNow = fakeNow.AddSeconds(3); // error TTL (2s) expired but 5s backoff still active
                var backoffT = CallHistory("RLTBLUSDT", 5);
                bool noFetchBackoff = calls == 2;
                fakeNow = fakeNow.AddSeconds(3); // > 5s since rate limit
                var recoveredT = CallHistory("RLTBLUSDT", 5);
                var entry = GetUdfCacheEntry("RLTBLUSDT|5");
                Check("udf rate-limit with cached table blocks during backoff then recovers",
                    okT is object[,] && object.Equals(rlT, ExcelError.ExcelErrorNA) &&
                    object.Equals(backoffT, ExcelError.ExcelErrorNA) && noFetchBackoff &&
                    recoveredT is object[,] && calls == 3,
                    "calls=" + calls + " entry=" + (entry != null));

                // Override failures/empty results return #N/A, clear InFlight and don't poison.
                CryptoFunctions.ResetCacheForTests();
                calls = 0;
                fakeNow = fakeNow.AddMinutes(1);
                int mode = 0;
                CryptoFunctions.FetchOverrideForTests = (inst, lim) =>
                {
                    Interlocked.Increment(ref calls);
                    if (mode == 0) return null;
                    if (mode == 1) return new CryptoFunctions.HistoryResult();
                    if (mode == 2) throw new InvalidOperationException("override boom");
                    return new CryptoFunctions.HistoryResult { Table = table };
                };
                var nullRes = CallHistory("OVERRIDEUSDT", 5);
                mode = 1; fakeNow = fakeNow.AddSeconds(3); var emptyRes = CallHistory("OVERRIDEUSDT", 5);
                mode = 2; fakeNow = fakeNow.AddSeconds(3); var throwRes = CallHistory("OVERRIDEUSDT", 5);
                bool clearBefore = WaitUntil(() =>
                {
                    var e = GetUdfCacheEntry("OVERRIDEUSDT|5");
                    return e != null && Field(e, "InFlight") == null;
                }, 2000);
                mode = 3; fakeNow = fakeNow.AddSeconds(3); var recRes = CallHistory("OVERRIDEUSDT", 5);
                Check("udf override null/empty/throw -> #N/A no poison and recovers",
                    object.Equals(nullRes, ExcelError.ExcelErrorNA) && object.Equals(emptyRes, ExcelError.ExcelErrorNA) &&
                    object.Equals(throwRes, ExcelError.ExcelErrorNA) && clearBefore && recRes is object[,] && calls == 4,
                    "calls=" + calls + " clear=" + clearBefore);
            }
            finally
            {
                CryptoFunctions.FetchOverrideForTests = null;
                CryptoFunctions.UtcNowForTests = null;
                CryptoFunctions.WaitTimeoutOverrideMsForTests = oldWait;
                CryptoFunctions.ResetCacheForTests();
                ApplyRtdLogConfig(initialCfg);
                SetAdapterConfig(initialCfg);
            }
        }

        static void TestServerValidationEdges()
        {
            Console.WriteLine("=== server aliases/trim/null/empty/long/numeric boundary validation ===");
            object server = MakeServer();
            // Aliases with proper arity/4 args.
            string[] aliasOrigins = { "BINANCE_FUTURES_USDM", "BINANCE_FUTURES_COINM", "BINANCE_FUTURES_USDM_DEPTH", "BINANCE_FUTURES_COINM_DEPTH", "BINANCE_FUTURES_USDM_CANDLE", "BINANCE_FUTURES_COINM_CANDLE", "BINANCE_FUTURES_USDM_TRADE", "BINANCE_FUTURES_COINM_TRADE" };
            bool aliasesOk = true;
            string aliasDetail = "";
            foreach (var orig in aliasOrigins)
            {
                string[] args;
                if (orig.EndsWith("_DEPTH", StringComparison.OrdinalIgnoreCase)) args = new[] { " " + orig.ToLowerInvariant() + " ", " btcusdt ", " bid_depth ", " 0 " };
                else if (orig.EndsWith("_CANDLE", StringComparison.OrdinalIgnoreCase)) args = new[] { orig, "BTCUSDT", " close ", " 0 " };
                else if (orig.EndsWith("_TRADE", StringComparison.OrdinalIgnoreCase)) args = new[] { orig, "BTCUSDT", " price " };
                else args = new[] { orig, "BTCUSDT", " mark_price " };
                string r = ConnectCore(server, MakeTopic(server, 400 + aliasDetail.Length), args);
                bool ok = !r.Contains("Unsupported origin") && !r.Contains("Invalid ") && !r.Contains("Unsupported field") && !r.Contains("Expected");
                if (!ok) { aliasesOk = false; aliasDetail += orig + "=>" + r + "; "; }
            }
            string badAlias = ConnectCore(server, MakeTopic(server, 450), "BINANCE_FUTURES_USDM_FOO", "BTCUSDT", "BID");
            Check("server futures aliases/trim/legacy order validation accepted",
                aliasesOk && badAlias.Contains("Unsupported origin"), aliasDetail + " badAlias=" + badAlias);

            bool clockOk = !ConnectCore(server, MakeTopic(server, 451), "  clock  ").StartsWith("ERROR");
            string gdaxRes = ConnectCore(server, MakeTopic(server, 452), " gdax ", " btc-usd ", " last_price ");
            bool gdaxOk = !gdaxRes.Contains("Unsupported origin") && !gdaxRes.Contains("Invalid instrument") &&
                !gdaxRes.Contains("Unsupported field") && !gdaxRes.Contains("Expected");
            bool candleLegacy = !ConnectCore(server, MakeTopic(server, 453), "binance_candle", " btcusdt ", " close ", " 0 ").Contains("Expected");
            bool coinbaseBad = ConnectCore(server, MakeTopic(server, 454), "COINBASE", "BTCUSDT", "BID").Contains("Invalid instrument");
            Check("server CLOCK/GDAX aliases/trim/legacy candle accepted", clockOk && gdaxOk && candleLegacy && coinbaseBad,
                "clock=" + clockOk + " gdax=" + gdaxOk + " res=" + gdaxRes + " legacy=" + candleLegacy + " cbBad=" + coinbaseBad);

            string missingFieldNull = ConnectCore(server, MakeTopic(server, 460), "BINANCE", "BTCUSDT", (string)null);
            string missingFieldEmpty = ConnectCore(server, MakeTopic(server, 461), "BINANCE", "BTCUSDT", "");
            string missingFieldSpace = ConnectCore(server, MakeTopic(server, 462), "BINANCE", "BTCUSDT", "   ");
            Check("server empty/null field -> clear Missing field (no trailing space)",
                missingFieldNull == "ERROR: Missing field" && missingFieldEmpty == "ERROR: Missing field" &&
                missingFieldSpace == "ERROR: Missing field",
                "null=" + missingFieldNull + " empty=" + missingFieldEmpty + " space=" + missingFieldSpace);

            bool shortErrors = true;
            string edgeDetail = "";
            string[] edgeInputs = new string[]
            {
                ConnectCore(server, MakeTopic(server, 470), (string)null, "BTCUSDT", "BID"),
                ConnectCore(server, MakeTopic(server, 471), "BINANCE", (string)null, "BID"),
                ConnectCore(server, MakeTopic(server, 472), "BINANCE", new string('A', 31), "BID"),
                ConnectCore(server, MakeTopic(server, 473), "BINANCE", "BTCUSDT", new string('F', 80)),
                ConnectCore(server, MakeTopic(server, 474), "BINANCE", "BTCUSDT\u2028X", "BID"),
                ConnectCore(server, MakeTopic(server, 475), "BINANCE", "BTCUSDT", "BID\u2029X"),
                ConnectCore(server, MakeTopic(server, 476), "BINANCE", "\u00A0BTCUSDT\u00A0", " bid "),
                ConnectCore(server, MakeTopic(server, 477), "BINANCE", "币安人生USDT", "BID"),
                ConnectCore(server, MakeTopic(server, 478), "BINANCE", "BTC\u200BUSDT", "BID")
            };
            // 476 valid symbol trimmed, 477 valid Unicode symbol, 478 invalid due ZWSP.
            if (edgeInputs[6].Contains("Invalid instrument") || edgeInputs[7].Contains("Invalid instrument") || !edgeInputs[8].Contains("Invalid instrument"))
                shortErrors = false;
            for (int i = 0; i < edgeInputs.Length; i++)
            {
                if (i == 6 || i == 7) continue;
                string e = edgeInputs[i];
                if (!e.StartsWith("ERROR:") || e.Length > 130 || R9HasForbiddenOneLineChars(e) || !R9WellFormed(e))
                {
                    shortErrors = false;
                    edgeDetail += "#" + i + "=[" + e + "] len=" + e.Length + "; ";
                }
            }
            Check("server null/Unicode/control/31-char/Unsupported field edge messages short/clean",
                shortErrors && edgeInputs[0].Contains("missing origin") && edgeInputs[1].Contains("missing instrument") &&
                edgeInputs[2].Contains("Invalid instrument") && edgeInputs[3].StartsWith("ERROR: Unsupported field: F"),
                edgeDetail);

            // Numeric boundaries and legacy/current candle order.
            bool numericOk = true;
            string numDetail = "";
            var numericCases = new (string[] Args, string Expected)[]
            {
                (new[] { "BINANCE_CANDLE", "BTCUSDT", "15", "CLOSE" }, "Invalid interval"),
                (new[] { "BINANCE_CANDLE", "BTCUSDT", "-1", "CLOSE" }, "Invalid interval"),
                (new[] { "BINANCE_CANDLE", "BTCUSDT", "1.0", "CLOSE" }, "Invalid interval"),
                (new[] { "BINANCE_CANDLE", "BTCUSDT", "NaN", "CLOSE" }, "Invalid interval"),
                (new[] { "BINANCE_DEPTH", "BTCUSDT", "BID_DEPTH", "10" }, "Invalid depth"),
                (new[] { "BINANCE_DEPTH", "BTCUSDT", "BID_DEPTH", "-1" }, "Invalid depth"),
                (new[] { "BINANCE_DEPTH", "BTCUSDT", "BID_DEPTH", "1.0" }, "Invalid depth"),
                (new[] { "BINANCE_HISTORY", "BTCUSDT", "PRICE", "0" }, "Invalid limit"),
                (new[] { "BINANCE_HISTORY", "BTCUSDT", "PRICE", "2" }, "use CRYPTORTD_HISTORY UDF"),
                (new[] { "BINANCE_HISTORY", "BTCUSDT", "PRICE", "501" }, "use CRYPTORTD_HISTORY UDF"),
                (new[] { "BINANCE_HISTORY", "BTCUSDT", "PRICE", "-1" }, "Invalid limit"),
                (new[] { "BINANCE_HISTORY", "BTCUSDT", "PRICE", "1.0" }, "Invalid limit"),
                (new[] { "BINANCE_HISTORY", "BTCUSDT", "PRICE", "2147483648" }, "Invalid limit")
            };
            int topicId = 500;
            foreach (var nc in numericCases)
            {
                string r = ConnectCore(server, MakeTopic(server, topicId++), nc.Args);
                if (!r.Contains(nc.Expected)) { numericOk = false; numDetail += string.Join(",", nc.Args) + "=>" + r + "; "; }
            }
            string hist1 = ConnectCore(server, MakeTopic(server, topicId++), "BINANCE_HISTORY", "BTCUSDT", "PRICE", "01");
            string depth0 = ConnectCore(server, MakeTopic(server, topicId++), "BINANCE_DEPTH", "BTCUSDT", "BID_DEPTH", "00");
            if (hist1.Contains("Invalid") || hist1.Contains("Unsupported") || hist1.Contains("use CRYPTORTD") ||
                depth0.Contains("Invalid") || depth0.Contains("Unsupported"))
            {
                numericOk = false;
                numDetail += "leadingzero hist=" + hist1 + " depth=" + depth0 + "; ";
            }
            Check("server numeric boundaries/fractional/NaN/overflow + leading zero rules", numericOk, numDetail);
        }
    }
}
