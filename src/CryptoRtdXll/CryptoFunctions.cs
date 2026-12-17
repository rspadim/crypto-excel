using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ExcelDna.Integration;
using Newtonsoft.Json.Linq;
using NLog;

namespace CryptoRtdXll
{
    /// <summary>
    /// Excel UDFs for Binance historical trades (tabular object[,] return,
    /// not limited by the 255-char RTD cell string limit).
    /// CRYPTORTD_HISTORY is non-volatile (F9/macro/argument change);
    /// CRYPTORTD_HISTORY_VOLATILE is volatile with cooldown/cache/single-flight
    /// controlled by config.json historyRefreshSec (default 10 seconds).
    /// </summary>
    public static class CryptoFunctions
    {
        const int DefaultLimit = 100;
        const int MaxLimit = 500;
        const int HttpTimeoutMs = 15000;
        const int RequestAbortMs = 10000;
        const int NonVolatileMicroCacheMs = 1500;
        const int DefaultRefreshSec = 10;

        static readonly ILogger Log = RtdLog.For("HistoryUdf");
        static readonly object Sync = new object();
        static readonly Regex SymbolRegex =
            new Regex("^[\\p{L}\\p{N}][\\p{L}\\p{N}]*(?:_[\\p{L}\\p{N}]+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal sealed class HistoryResult
        {
            public object[,] Table;
            public string Error;
            public bool RateLimited;
            public int RetryAfterSec;
        }

        internal static Func<DateTime> UtcNowForTests;
        internal static Func<string, int, HistoryResult> FetchOverrideForTests;

        static DateTime NowUtc()
        {
            var f = UtcNowForTests;
            return f != null ? f() : DateTime.UtcNow;
        }

        static void WarnThrottled(string key, string message)
        {
            bool shouldLog = false;
            lock (Sync)
            {
                DateTime now = NowUtc();
                DateTime last;
                if (!WarnThrottle.TryGetValue(key, out last) || (now - last).TotalSeconds >= 60)
                {
                    WarnThrottle[key] = now;
                    shouldLog = true;
                }
            }
            if (shouldLog) Log.Warn(message);
        }

        sealed class CacheEntry
        {
            public DateTime LastSuccessUtc = DateTime.MinValue;
            public object[,] Table;
            public string Error;
            public DateTime ErrorUntilUtc = DateTime.MinValue;
            public DateTime BackoffUntilUtc = DateTime.MinValue;
            public Task<HistoryResult> InFlight;
        }

        static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);
        static readonly Dictionary<string, DateTime> WarnThrottle = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        static long _requestCount;
        internal static long RequestCount { get { return Interlocked.Read(ref _requestCount); } }

        internal static void ResetCacheForTests()
        {
            lock (Sync)
            {
                Cache.Clear();
                WarnThrottle.Clear();
                Interlocked.Exchange(ref _requestCount, 0);
            }
        }

        [ExcelFunction(Name = "CRYPTORTD_HISTORY", Category = "CryptoRtd", IsVolatile = false, IsThreadSafe = true,
            Description = "Tabela de trades históricos da Binance Spot (nao volatil: atualiza com F9/macro ou mudanca de argumentos).")]
        public static object CRYPTORTD_HISTORY(
            [ExcelArgument(Name = "instrument", Description = "Simbolo Binance Spot, ex. BTCUSDT")]
            object instrument,
            [ExcelArgument(Name = "limit", Description = "Quantidade de trades (1..500, padrao 100)")]
            object limit = null)
        {
            return Execute(instrument, limit, false);
        }

        [ExcelFunction(Name = "CRYPTORTD_HISTORY_VOLATILE", Category = "CryptoRtd", IsVolatile = true, IsThreadSafe = true,
            Description = "Tabela de trades históricos da Binance Spot (volatil com cooldown historyRefreshSec do config.json).")]
        public static object CRYPTORTD_HISTORY_VOLATILE(
            [ExcelArgument(Name = "instrument", Description = "Simbolo Binance Spot, ex. BTCUSDT")]
            object instrument,
            [ExcelArgument(Name = "limit", Description = "Quantidade de trades (1..500, padrao 100)")]
            object limit = null)
        {
            return Execute(instrument, limit, true);
        }

        static bool IsMissing(object value)
        {
            if (value == null) return true;
            string typeName = value.GetType().Name;
            return typeName == "ExcelMissing" || typeName == "ExcelEmpty";
        }

        static object Execute(object instrumentArg, object limitArg, bool volatileMode)
        {
            try
            {
                string instrument = ReadInstrument(instrumentArg);
                if (instrument == null)
                {
                    WarnThrottled("invalid-instrument", "CRYPTORTD_HISTORY invalid instrument argument");
                    return ExcelError.ExcelErrorValue;
                }
                int limit;
                if (!TryReadLimit(limitArg, out limit))
                {
                    WarnThrottled("invalid-limit", "CRYPTORTD_HISTORY invalid limit argument");
                    return ExcelError.ExcelErrorValue;
                }
                return ExecuteHistory(instrument, limit, volatileMode);
            }
            catch (Exception ex)
            {
                Log.Warn("CRYPTORTD_HISTORY failed: {0}", RtdLog.ErrorText(ex));
                return ExcelError.ExcelErrorValue;
            }
        }

        static string ReadInstrument(object arg)
        {
            if (IsMissing(arg)) return null;
            string s = arg as string;
            if (s == null) return null;
            s = s.Trim().ToUpperInvariant();
            if (s.Length == 0 || s.Length > 30) return null;
            if (!SymbolRegex.IsMatch(s)) return null;
            return s;
        }

        static bool TryReadLimit(object arg, out int limit)
        {
            limit = DefaultLimit;
            if (IsMissing(arg)) return true;
            if (arg is string) return false;
            if (arg is bool) return false;
            double value;
            try
            {
                if (arg is double) value = (double)arg;
                else if (arg is float) value = (float)arg;
                else if (arg is decimal) value = (double)(decimal)arg;
                else if (arg is int || arg is long || arg is short || arg is byte) value = Convert.ToDouble(arg, CultureInfo.InvariantCulture);
                else return false;
            }
            catch { return false; }
            if (double.IsNaN(value) || double.IsInfinity(value)) return false;
            if (value != Math.Floor(value)) return false;
            if (value < 1 || value > MaxLimit) return false;
            limit = (int)value;
            return true;
        }

        static int RefreshSec()
        {
            int sec = DefaultRefreshSec;
            try
            {
                var cfg = CryptoConfig.Current;
                if (cfg != null) sec = cfg.HistoryRefreshSec;
            }
            catch { }
            if (sec < 1) sec = DefaultRefreshSec;
            if (sec > 3600) sec = 3600;
            return sec;
        }

        static object ExecuteHistory(string instrument, int limit, bool volatileMode)
        {
            string key = instrument + "|" + limit.ToString(CultureInfo.InvariantCulture);
            int refreshSec = RefreshSec();
            DateTime now = NowUtc();
            Task<HistoryResult> waitTask = null;

            lock (Sync)
            {
                CacheEntry entry;
                if (!Cache.TryGetValue(key, out entry))
                {
                    entry = new CacheEntry();
                    Cache[key] = entry;
                }

                if (entry.InFlight != null)
                {
                    waitTask = entry.InFlight;
                }
                else if (entry.Error != null && now < entry.ErrorUntilUtc)
                {
                    return ExcelError.ExcelErrorNA;
                }
                else if (entry.Error != null && now < entry.BackoffUntilUtc)
                {
                    return ExcelError.ExcelErrorNA;
                }
                else if (entry.Table != null && now < entry.BackoffUntilUtc)
                {
                    return ExcelError.ExcelErrorNA;
                }
                else if (entry.Table != null)
                {
                    if (volatileMode)
                    {
                        if (now < entry.LastSuccessUtc.AddSeconds(refreshSec))
                            return CloneMatrix(entry.Table);
                    }
                    else
                    {
                        if (now < entry.LastSuccessUtc.AddMilliseconds(NonVolatileMicroCacheMs))
                            return CloneMatrix(entry.Table);
                    }
                }

                if (entry.InFlight == null)
                {
                    entry.InFlight = Task.Run(() => FetchHistory(instrument, limit, volatileMode, refreshSec));
                    waitTask = entry.InFlight;
                }
            }

            if (waitTask == null) return ExcelError.ExcelErrorNA;
            HistoryResult result = null;
            try
            {
                if (!waitTask.Wait(HttpTimeoutMs + 5000))
                    return ExcelError.ExcelErrorNA;
                result = waitTask.Result;
            }
            catch (Exception ex)
            {
                Log.Warn("CRYPTORTD_HISTORY wait failed: {0}", RtdLog.ErrorText(ex));
                return ExcelError.ExcelErrorNA;
            }
            if (result == null) return ExcelError.ExcelErrorNA;
            if (result.Error != null) return ExcelError.ExcelErrorNA;
            if (result.Table == null) return ExcelError.ExcelErrorNA;
            return CloneMatrix(result.Table);
        }

        static Task<HistoryResult> FetchHistory(string instrument, int limit, bool volatileMode, int refreshSec)
        {
            return Task.Run(() =>
            {
                string key = instrument + "|" + limit.ToString(CultureInfo.InvariantCulture);
                var result = FetchOnce(instrument, limit);
                lock (Sync)
                {
                    CacheEntry entry;
                    if (!Cache.TryGetValue(key, out entry))
                    {
                        entry = new CacheEntry();
                        Cache[key] = entry;
                    }
                    DateTime now = NowUtc();
                    if (result.Error == null && result.Table != null)
                    {
                        entry.Table = result.Table;
                        entry.Error = null;
                        entry.ErrorUntilUtc = DateTime.MinValue;
                        entry.LastSuccessUtc = now;
                        if (result.RateLimited && result.RetryAfterSec > 0)
                            entry.BackoffUntilUtc = now.AddSeconds(result.RetryAfterSec);
                        else
                            entry.BackoffUntilUtc = DateTime.MinValue;
                    }
                    else
                    {
                        entry.Error = result.Error ?? "request failed";
                        int errorCacheSec = volatileMode ? Math.Min(refreshSec, 15) : 2;
                        if (errorCacheSec < 1) errorCacheSec = 1;
                        entry.ErrorUntilUtc = now.AddSeconds(errorCacheSec);
                        if (result.RateLimited)
                        {
                            int retry = result.RetryAfterSec > 0 ? result.RetryAfterSec : Math.Max(30, refreshSec);
                            entry.BackoffUntilUtc = now.AddSeconds(retry);
                        }
                    }
                    entry.InFlight = null;
                }
                return result;
            });
        }

        static HistoryResult FetchOnce(string instrument, int limit)
        {
            Interlocked.Increment(ref _requestCount);
            var overrideFetch = FetchOverrideForTests;
            if (overrideFetch != null)
            {
                try
                {
                    return overrideFetch(instrument, limit) ?? new HistoryResult { Error = "override null" };
                }
                catch (Exception ex)
                {
                    return new HistoryResult { Error = "override exception: " + RtdLog.ErrorText(ex) };
                }
            }
            HttpWebRequest request = null;
            Timer abortTimer = null;
            try
            {
                string url = "https://api.binance.com/api/v3/historicalTrades?symbol=" +
                    Uri.EscapeDataString(instrument) + "&limit=" + limit.ToString(CultureInfo.InvariantCulture);
                request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = HttpTimeoutMs;
                request.ReadWriteTimeout = HttpTimeoutMs;
                request.UserAgent = "CryptoRtd/1.2.0";
                var localRequest = request;
                abortTimer = new Timer(_ => { try { localRequest.Abort(); } catch { } }, null, RequestAbortMs, Timeout.Infinite);
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var stream = response.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string body = reader.ReadToEnd();
                    var arr = JToken.Parse(body) as JArray;
                    if (arr == null)
                    {
                        Log.Warn("CRYPTORTD_HISTORY invalid JSON response instrument={0} limit={1}", instrument, limit);
                        return new HistoryResult { Error = "invalid response" };
                    }
                    var table = BuildTable(instrument, arr);
                    Log.Debug("CRYPTORTD_HISTORY fetched instrument={0} limit={1} rows={2}", instrument, limit, arr.Count);
                    return new HistoryResult { Table = table };
                }
            }
            catch (WebException we)
            {
                var response = we.Response as HttpWebResponse;
                int status = 0;
                int retryAfter = 0;
                bool rateLimited = false;
                if (response != null)
                {
                    try
                    {
                        status = (int)response.StatusCode;
                        rateLimited = status == 429 || status == 418 || status == 503;
                        string ra = response.Headers["Retry-After"];
                        if (!string.IsNullOrEmpty(ra))
                            int.TryParse(ra, NumberStyles.Integer, CultureInfo.InvariantCulture, out retryAfter);
                        if (rateLimited && retryAfter <= 0) retryAfter = 30;
                    }
                    catch { }
                }
                Log.Warn("CRYPTORTD_HISTORY request failed instrument={0} limit={1} status={2} error={3}",
                    instrument, limit, status, RtdLog.SanitizeOneLine(we.Message, 200));
                return new HistoryResult
                {
                    Error = "request failed",
                    RateLimited = rateLimited,
                    RetryAfterSec = retryAfter
                };
            }
            catch (Exception ex)
            {
                Log.Warn("CRYPTORTD_HISTORY request exception instrument={0} limit={1}: {2}",
                    instrument, limit, RtdLog.ErrorText(ex));
                return new HistoryResult { Error = "request failed" };
            }
            finally
            {
                try { if (abortTimer != null) abortTimer.Dispose(); } catch { }
            }
        }

        static object[,] BuildTable(string instrument, JArray arr)
        {
            int rows = arr.Count + 1;
            object[,] table = new object[rows, 7];
            table[0, 0] = "SYMBOL";
            table[0, 1] = "TRADE_ID";
            table[0, 2] = "PRICE";
            table[0, 3] = "QUANTITY";
            table[0, 4] = "TRADE_TIME";
            table[0, 5] = "IS_BEST_MATCH";
            table[0, 6] = "BUYER_IS_MAKER";
            int r = 1;
            foreach (var token in arr)
            {
                var o = token as JObject;
                if (o == null) continue;
                long id = 0;
                long ms = 0;
                decimal price = 0m;
                decimal qty = 0m;
                bool bestMatch = false;
                bool buyerMaker = false;
                long.TryParse(AsString(o["id"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
                decimal.TryParse(AsString(o["price"]), NumberStyles.Float, CultureInfo.InvariantCulture, out price);
                decimal.TryParse(AsString(o["qty"]), NumberStyles.Float, CultureInfo.InvariantCulture, out qty);
                long.TryParse(AsString(o["time"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out ms);
                bool.TryParse(AsString(o["isBestMatch"]), out bestMatch);
                bool.TryParse(AsString(o["isBuyerMaker"]), out buyerMaker);
                DateTime tradeTime = DateTime.MinValue;
                if (ms > 0)
                {
                    try { tradeTime = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime; } catch { tradeTime = DateTime.MinValue; }
                }
                table[r, 0] = instrument;
                table[r, 1] = id;
                table[r, 2] = price;
                table[r, 3] = qty;
                table[r, 4] = tradeTime;
                table[r, 5] = bestMatch;
                table[r, 6] = buyerMaker;
                r++;
            }
            if (r < rows)
            {
                object[,] trimmed = new object[r, 7];
                for (int i = 0; i < r; i++)
                    for (int j = 0; j < 7; j++)
                        trimmed[i, j] = table[i, j];
                return trimmed;
            }
            return table;
        }

        static string AsString(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return string.Empty;
            return token.ToString();
        }

        static object[,] CloneMatrix(object[,] source)
        {
            int r = source.GetLength(0);
            int c = source.GetLength(1);
            object[,] copy = new object[r, c];
            for (int i = 0; i < r; i++)
                for (int j = 0; j < c; j++)
                    copy[i, j] = source[i, j];
            return copy;
        }
    }
}
