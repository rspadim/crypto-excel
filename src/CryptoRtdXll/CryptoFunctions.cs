using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ExcelDna.Integration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;

namespace CryptoRtdXll
{
    /// <summary>
    /// Excel UDFs for Binance historical trades (tabular object[,] return,
    /// not limited by the 255-char RTD cell string limit).
    /// CRYPTORTD_HISTORY is non-volatile (Ctrl+Alt+F9/CalculateFull*/macro/argument change);
    /// CRYPTORTD_HISTORY_VOLATILE is volatile with cooldown/cache/single-flight
    /// controlled by config.json historyRefreshSec (default 10 seconds).
    /// Fetch concurrency/pending work is globally bounded with backpressure (#N/A),
    /// cache entries are compact, byte/entry/LRU/TTL bounded and cleared on shutdown.
    /// </summary>
    public static class CryptoFunctions
    {
        const int DefaultLimit = 100;
        const int MaxLimit = 500;
        const int RequestAbortMs = 10000;
        const int WaitMarginMs = 2000;
        const int MinWaitTimeoutMs = 3000;
        const int NonVolatileMicroCacheMs = 1500;
        const int DefaultRefreshSec = 10;
        const int DefaultCacheIdleTtlMs = 60 * 60 * 1000;
        const int DefaultMaxCacheEntries = 128;
        const int DefaultMaxCacheBytes = 8 * 1024 * 1024;
        const int DefaultMaxConcurrentFetches = 4;
        const int DefaultMaxPendingFetches = 64;
        const int BatchGapMs = 250;
        const int MinBlockBudgetMs = 300;
        const int MaxBlockBudgetMs = 2000;

        // Default-safe bounds (idle entries expire; LRU entry/byte caps keep memory bounded).
        internal static int CacheIdleTtlMs = DefaultCacheIdleTtlMs;
        internal static int MaxCacheEntries = DefaultMaxCacheEntries;
        internal static int MaxCacheBytes = DefaultMaxCacheBytes;
        internal static int MaxConcurrentFetches = DefaultMaxConcurrentFetches;
        internal static int MaxPendingFetches = DefaultMaxPendingFetches;
        // Test seam: force a small wait deadline without waiting real seconds.
        internal static int WaitTimeoutOverrideMsForTests;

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
        internal static string HistoryEndpointOverrideForTests;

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

        /// <summary>
        /// Compact cached history table: no boxed object[,] cells retained in cache.
        /// A fresh object[,] is materialized per cached UDF return.
        /// </summary>
        sealed class CachedHistory
        {
            public int RowCount;
            public string Instrument;
            public long[] TradeIds;
            public decimal[] Prices;
            public decimal[] Quantities;
            public DateTime[] Times;
            public bool[] BestMatches;
            public bool[] BuyerMakers;

            public long EstimatedBytes
            {
                get
                {
                    long perRow = 8 + 16 + 16 + 8 + 1 + 1; // long/decimal/decimal/DateTime/bool/bool
                    return 512 + RowCount * (perRow + 8) + (Instrument != null ? Instrument.Length * 2 : 0);
                }
            }

            public static CachedHistory FromTable(object[,] table, string instrument)
            {
                if (table == null || table.GetLength(0) < 1 || table.GetLength(1) < 7) return null;
                int rows = table.GetLength(0) - 1;
                var result = new CachedHistory
                {
                    RowCount = rows,
                    Instrument = instrument ?? string.Empty,
                    TradeIds = new long[rows],
                    Prices = new decimal[rows],
                    Quantities = new decimal[rows],
                    Times = new DateTime[rows],
                    BestMatches = new bool[rows],
                    BuyerMakers = new bool[rows]
                };
                for (int i = 0; i < rows; i++)
                {
                    int r = i + 1;
                    // Accept only the exact value types produced by BuildTable. Missing
                    // or malformed fields must never be cached as 0/false/DateTime.MinValue.
                    if (!(table[r, 1] is long) || (long)table[r, 1] <= 0) return null;
                    if (!(table[r, 2] is decimal) || (decimal)table[r, 2] <= 0m) return null;
                    if (!(table[r, 3] is decimal) || (decimal)table[r, 3] <= 0m) return null;
                    if (!(table[r, 4] is DateTime)) return null;
                    DateTime time = (DateTime)table[r, 4];
                    if (time == DateTime.MinValue || time.Year < 2000) return null;
                    if (!(table[r, 5] is bool) || !(table[r, 6] is bool)) return null;
                    result.TradeIds[i] = (long)table[r, 1];
                    result.Prices[i] = (decimal)table[r, 2];
                    result.Quantities[i] = (decimal)table[r, 3];
                    result.Times[i] = time;
                    result.BestMatches[i] = (bool)table[r, 5];
                    result.BuyerMakers[i] = (bool)table[r, 6];
                }
                return result;
            }

            public object[,] ToTable()
            {
                object[,] table = new object[RowCount + 1, 7];
                table[0, 0] = "SYMBOL";
                table[0, 1] = "TRADE_ID";
                table[0, 2] = "PRICE";
                table[0, 3] = "QUANTITY";
                table[0, 4] = "TRADE_TIME";
                table[0, 5] = "IS_BEST_MATCH";
                table[0, 6] = "BUYER_IS_MAKER";
                for (int i = 0; i < RowCount; i++)
                {
                    int r = i + 1;
                    table[r, 0] = Instrument;
                    table[r, 1] = TradeIds[i];
                    table[r, 2] = Prices[i];
                    table[r, 3] = Quantities[i];
                    table[r, 4] = Times[i];
                    table[r, 5] = BestMatches[i];
                    table[r, 6] = BuyerMakers[i];
                }
                return table;
            }
        }

        sealed class CacheEntry
        {
            public DateTime LastSuccessUtc = DateTime.MinValue;
            public DateTime LastAccessUtc = DateTime.MinValue;
            public CachedHistory Table;
            public string Error;
            public DateTime ErrorUntilUtc = DateTime.MinValue;
            public DateTime BackoffUntilUtc = DateTime.MinValue;
            public Task<HistoryResult> InFlight;
            public long InFlightDeadlineTicks;
        }

        static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);
        static readonly Dictionary<string, DateTime> WarnThrottle = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        static long _requestCount;
        internal static long RequestCount { get { return Interlocked.Read(ref _requestCount); } }
        internal static int CacheCount { get { lock (Sync) { return Cache.Count; } } }
        internal static long CacheBytes { get { lock (Sync) { return CacheBytesLocked(); } } }

        static SemaphoreSlim FetchGate = new SemaphoreSlim(DefaultMaxConcurrentFetches, DefaultMaxConcurrentFetches);
        static int _gateCapacity = DefaultMaxConcurrentFetches;
        static int _pendingFetches;
        static int _cacheGeneration;
        static long _batchStartTicks;
        static long _batchBudgetTicks;
        static long _lastCallEndTicks;
        static bool _batchActive;

        static int ComputeWaitTimeoutMs(int refreshSec)
        {
            if (WaitTimeoutOverrideMsForTests > 0)
                return WaitTimeoutOverrideMsForTests;
            int maxMs = RequestAbortMs + WaitMarginMs;
            int minMs = Math.Min(MinWaitTimeoutMs, maxMs);
            int wanted;
            try { wanted = checked(refreshSec * 1000); }
            catch { wanted = maxMs; }
            if (wanted < minMs) wanted = minMs;
            if (wanted > maxMs) wanted = maxMs;
            return wanted;
        }

        static int ComputeBlockBudgetMs(int refreshSec)
        {
            int halfCooldown = refreshSec * 500;
            int budget = Math.Max(MinBlockBudgetMs, Math.Min(MaxBlockBudgetMs, halfCooldown));
            return budget;
        }

        static long MsToStopwatchTicks(int ms)
        {
            return (long)ms * Stopwatch.Frequency / 1000L;
        }

        static void PruneExpiredCacheLocked(DateTime nowUtc)
        {
            int ttlMs = CacheIdleTtlMs > 0 ? CacheIdleTtlMs : DefaultCacheIdleTtlMs;
            List<string> expired = null;
            foreach (var pair in Cache)
            {
                if (pair.Value.InFlight != null) continue;
                if ((nowUtc - pair.Value.LastAccessUtc).TotalMilliseconds >= ttlMs)
                {
                    if (expired == null) expired = new List<string>();
                    expired.Add(pair.Key);
                }
            }
            if (expired != null)
            {
                foreach (var key in expired) Cache.Remove(key);
            }
        }

        static long CacheBytesLocked()
        {
            long total = 0;
            foreach (var pair in Cache)
            {
                if (pair.Value.Table != null)
                    total += pair.Value.Table.EstimatedBytes;
            }
            return total;
        }

        static void PruneCacheCapacityLocked(string keepKey)
        {
            int max = MaxCacheEntries > 0 ? MaxCacheEntries : DefaultMaxCacheEntries;
            long maxBytes = MaxCacheBytes > 0 ? MaxCacheBytes : DefaultMaxCacheBytes;
            if (Cache.Count <= max && CacheBytesLocked() <= maxBytes) return;
            var victims = new List<KeyValuePair<string, CacheEntry>>();
            foreach (var pair in Cache)
            {
                if (pair.Value.InFlight == null && !string.Equals(pair.Key, keepKey, StringComparison.Ordinal))
                    victims.Add(pair);
            }
            victims.Sort((a, b) => a.Value.LastAccessUtc.CompareTo(b.Value.LastAccessUtc));
            foreach (var victim in victims)
            {
                if (Cache.Count <= max && CacheBytesLocked() <= maxBytes) break;
                Cache.Remove(victim.Key);
            }
        }

        static void ResetBatchTrackingLocked()
        {
            _batchActive = false;
            _batchStartTicks = 0;
            _batchBudgetTicks = 0;
            _lastCallEndTicks = 0;
        }

        internal static void ResetCacheForTests()
        {
            lock (Sync)
            {
                _cacheGeneration++;
                Cache.Clear();
                WarnThrottle.Clear();
                Interlocked.Exchange(ref _requestCount, 0);
                ResetBatchTrackingLocked();
                if (Volatile.Read(ref _pendingFetches) == 0)
                {
                    int capacity = Math.Max(1, MaxConcurrentFetches);
                    if (capacity != _gateCapacity)
                    {
                        var old = FetchGate;
                        FetchGate = new SemaphoreSlim(capacity, capacity);
                        _gateCapacity = capacity;
                        try { old.Dispose(); } catch { }
                    }
                }
            }
        }

        /// <summary>Clear UDF cache on ServerTerminate/RtdLog.Shutdown (in-flight results are discarded).</summary>
        internal static void ClearCache()
        {
            lock (Sync)
            {
                _cacheGeneration++;
                Cache.Clear();
                WarnThrottle.Clear();
                ResetBatchTrackingLocked();
            }
        }

        [ExcelFunction(Name = "CRYPTORTD_HISTORY", Category = "CryptoRtd", IsVolatile = false, IsThreadSafe = true,
            Description = "Tabela de trades históricos da Binance Spot (nao volatil: Ctrl+Alt+F9/CalculateFull*/macro ou mudanca de argumentos).")]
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
            if (arg is decimal)
            {
                // Check integrality in decimal (converting to double would round
                // 10.0000000000000001m to 10 and silently accept a fractional limit).
                decimal d = (decimal)arg;
                if (d != decimal.Truncate(d) || d < 1m || d > MaxLimit) return false;
                limit = (int)d;
                return true;
            }
            if (arg is long)
            {
                long l = (long)arg;
                if (l < 1 || l > MaxLimit) return false;
                limit = (int)l;
                return true;
            }
            if (arg is int || arg is short || arg is byte)
            {
                int n = Convert.ToInt32(arg, CultureInfo.InvariantCulture);
                if (n < 1 || n > MaxLimit) return false;
                limit = n;
                return true;
            }
            double value;
            try
            {
                if (arg is double) value = (double)arg;
                else if (arg is float) value = (float)arg;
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
            try
            {
                return ExecuteHistoryCore(instrument, limit, volatileMode);
            }
            finally
            {
                Interlocked.Exchange(ref _lastCallEndTicks, Stopwatch.GetTimestamp());
            }
        }

        static object ExecuteHistoryCore(string instrument, int limit, bool volatileMode)
        {
            string key = instrument + "|" + limit.ToString(CultureInfo.InvariantCulture);
            int refreshSec = RefreshSec();
            DateTime now = NowUtc();
            Task<HistoryResult> waitTask = null;
            long deadlineTicks = 0;
            long batchDeadlineTicks;

            lock (Sync)
            {
                long callTicks = Stopwatch.GetTimestamp();
                long lastEnd = Interlocked.Read(ref _lastCallEndTicks);
                if (!_batchActive || lastEnd == 0 || callTicks - lastEnd > MsToStopwatchTicks(BatchGapMs))
                {
                    _batchActive = true;
                    _batchStartTicks = callTicks;
                    _batchBudgetTicks = MsToStopwatchTicks(ComputeBlockBudgetMs(refreshSec));
                }
                batchDeadlineTicks = _batchStartTicks + _batchBudgetTicks;

                PruneExpiredCacheLocked(now);
                CacheEntry entry;
                if (!Cache.TryGetValue(key, out entry))
                {
                    entry = new CacheEntry { LastAccessUtc = now };
                    Cache[key] = entry;
                    PruneCacheCapacityLocked(key);
                }
                else
                {
                    entry.LastAccessUtc = now;
                }

                if (entry.InFlight != null)
                {
                    waitTask = entry.InFlight;
                    deadlineTicks = entry.InFlightDeadlineTicks;
                }
                else if (entry.Error != null && now < entry.ErrorUntilUtc)
                {
                    return ExcelError.ExcelErrorNA;
                }
                else if (now < entry.BackoffUntilUtc &&
                    (entry.Error != null || entry.Table != null))
                {
                    return ExcelError.ExcelErrorNA;
                }
                else if (entry.Error == null && entry.Table != null)
                {
                    if (volatileMode)
                    {
                        // Cooldown starts at fetch completion (LastSuccessUtc), so it
                        // never expires during the fetch itself.
                        if (now < entry.LastSuccessUtc.AddSeconds(refreshSec))
                            return entry.Table.ToTable();
                    }
                    else
                    {
                        if (now < entry.LastSuccessUtc.AddMilliseconds(NonVolatileMicroCacheMs))
                            return entry.Table.ToTable();
                    }
                }

                if (entry.InFlight == null)
                {
                    int waitTimeoutMs = ComputeWaitTimeoutMs(refreshSec);
                    entry.InFlightDeadlineTicks = Stopwatch.GetTimestamp() + MsToStopwatchTicks(waitTimeoutMs);
                    int generation = _cacheGeneration;
                    entry.InFlight = FetchHistoryAsync(instrument, limit, volatileMode, refreshSec, waitTimeoutMs, generation);
                    waitTask = entry.InFlight;
                    deadlineTicks = entry.InFlightDeadlineTicks;
                }
            }

            if (waitTask == null) return ExcelError.ExcelErrorNA;
            long effectiveDeadline = Math.Min(deadlineTicks, batchDeadlineTicks);
            HistoryResult result = null;
            try
            {
                long remainingTicks = effectiveDeadline - Stopwatch.GetTimestamp();
                if (remainingTicks <= 0 && !waitTask.IsCompleted)
                    return ExcelError.ExcelErrorNA;
                int remainingMs = remainingTicks <= 0
                    ? 0
                    : (int)Math.Min(int.MaxValue, remainingTicks * 1000.0 / Stopwatch.Frequency + 0.999);
                if (remainingMs > 0 && !waitTask.Wait(remainingMs))
                    return ExcelError.ExcelErrorNA;
                result = waitTask.Result;
            }
            catch (Exception ex)
            {
                WarnThrottled("wait-failed", "CRYPTORTD_HISTORY wait failed: " + RtdLog.ErrorText(ex));
                return ExcelError.ExcelErrorNA;
            }
            if (result == null) return ExcelError.ExcelErrorNA;
            if (result.Error != null) return ExcelError.ExcelErrorNA;
            if (result.Table == null) return ExcelError.ExcelErrorNA;
            return CloneMatrix(result.Table);
        }

        static async Task<HistoryResult> FetchHistoryAsync(string instrument, int limit, bool volatileMode,
            int refreshSec, int waitTimeoutMs, int generation)
        {
            // Always yield before running any body: the caller assigns entry.InFlight
            // while holding Sync, and the cache update below must never execute
            // synchronously before that assignment (e.g. the local busy path).
            await Task.Yield();
            string key = instrument + "|" + limit.ToString(CultureInfo.InvariantCulture);
            HistoryResult result;
            try
            {
                int pending = Interlocked.Increment(ref _pendingFetches);
                if (pending > Math.Max(1, MaxPendingFetches))
                {
                    Interlocked.Decrement(ref _pendingFetches);
                    result = new HistoryResult { Error = "busy" };
                }
                else
                {
                    bool acquired = false;
                    SemaphoreSlim gate = FetchGate;
                    try
                    {
                        await gate.WaitAsync().ConfigureAwait(false);
                        acquired = true;
                        result = await Task.Run(() => FetchOnce(instrument, limit, waitTimeoutMs)).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        result = new HistoryResult { Error = "fetch failed" };
                        WarnThrottled("fetch-exception", "CRYPTORTD_HISTORY fetch failed: " + RtdLog.ErrorText(ex));
                    }
                    finally
                    {
                        if (acquired)
                        {
                            try { gate.Release(); } catch { }
                        }
                        Interlocked.Decrement(ref _pendingFetches);
                    }
                }
            }
            catch (Exception ex)
            {
                result = new HistoryResult { Error = "fetch failed" };
                WarnThrottled("fetch-exception", "CRYPTORTD_HISTORY fetch failed: " + RtdLog.ErrorText(ex));
            }

            lock (Sync)
            {
                if (generation != _cacheGeneration)
                    return result;
                DateTime now = NowUtc();
                CacheEntry entry;
                if (!Cache.TryGetValue(key, out entry))
                {
                    entry = new CacheEntry();
                    Cache[key] = entry;
                }
                try
                {
                    entry.LastAccessUtc = now;
                    CachedHistory compact = null;
                    if (result.Error == null && result.Table != null)
                    {
                        compact = CachedHistory.FromTable(result.Table, instrument);
                        if (compact == null)
                        {
                            // Malformed/partial table (e.g. test/vendor override): never
                            // publish or cache rows coerced to 0/false/MinValue.
                            result.Table = null;
                            result.Error = "invalid response table";
                        }
                    }
                    if (compact != null)
                    {
                        entry.Table = compact;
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
                    PruneExpiredCacheLocked(now);
                    PruneCacheCapacityLocked(key);
                }
                finally
                {
                    entry.InFlight = null;
                    entry.InFlightDeadlineTicks = 0;
                }
            }
            return result;
        }

        static HistoryResult FetchOnce(string instrument, int limit, int waitTimeoutMs)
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
                string endpoint = HistoryEndpointOverrideForTests;
                if (string.IsNullOrEmpty(endpoint))
                    endpoint = "https://api.binance.com/api/v3/historicalTrades";
                string url = endpoint + "?symbol=" +
                    Uri.EscapeDataString(instrument) + "&limit=" + limit.ToString(CultureInfo.InvariantCulture);
                int abortMs = waitTimeoutMs > 0 ? waitTimeoutMs : RequestAbortMs;
                int requestMs = abortMs >= int.MaxValue - 1000 ? int.MaxValue : abortMs + 1000;
                request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = requestMs;
                request.ReadWriteTimeout = requestMs;
                request.UserAgent = "CryptoRtd/1.2.3";
                var localRequest = request;
                abortTimer = new Timer(_ => { try { localRequest.Abort(); } catch { } }, null, abortMs, Timeout.Infinite);
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var stream = response.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string body = reader.ReadToEnd();
                    var arr = JToken.Parse(body) as JArray;
                    if (arr == null)
                    {
                        WarnThrottled("invalid-json", "CRYPTORTD_HISTORY invalid JSON response instrument=" +
                            RtdLog.SanitizeOneLine(instrument, 40) + " limit=" + limit);
                        return new HistoryResult { Error = "invalid response" };
                    }
                    var table = BuildTable(instrument, arr);
                    Log.Debug("CRYPTORTD_HISTORY fetched instrument={0} limit={1} rows={2}", instrument, limit, arr.Count);
                    return new HistoryResult { Table = table };
                }
            }
            catch (WebException we)
            {
                int status = 0;
                int retryAfter = 0;
                bool rateLimited = false;
                using (var response = we.Response as HttpWebResponse)
                {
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
                }
                WarnThrottled("request-failed", "CRYPTORTD_HISTORY request failed instrument=" +
                    RtdLog.SanitizeOneLine(instrument, 40) + " limit=" + limit + " status=" + status +
                    " error=" + RtdLog.SanitizeOneLine(we.Message, 200));
                return new HistoryResult
                {
                    Error = "request failed",
                    RateLimited = rateLimited,
                    RetryAfterSec = retryAfter
                };
            }
            catch (Exception ex)
            {
                WarnThrottled("request-exception", "CRYPTORTD_HISTORY request exception instrument=" +
                    RtdLog.SanitizeOneLine(instrument, 40) + " limit=" + limit + ": " + RtdLog.ErrorText(ex));
                return new HistoryResult { Error = "request failed" };
            }
            finally
            {
                try { if (abortTimer != null) abortTimer.Dispose(); } catch { }
            }
        }

        const long MinPlausibleTradeMs = 946684800000L;   // 2000-01-01T00:00:00Z
        const long MaxPlausibleTradeMs = 253402300799999L; // 9999-12-31T23:59:59.999Z

        static object[,] BuildTable(string instrument, JArray arr)
        {
            var rows = new List<object[]>();
            if (arr != null)
            {
                foreach (var token in arr)
                {
                    var o = token as JObject;
                    if (o == null) continue;
                    long id;
                    long ms;
                    decimal price;
                    decimal qty;
                    bool bestMatch;
                    bool buyerMaker;
                    if (!long.TryParse(AsString(o["id"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out id) || id <= 0)
                        continue;
                    if (!decimal.TryParse(AsString(o["price"]), NumberStyles.Float, CultureInfo.InvariantCulture, out price) || price <= 0m)
                        continue;
                    if (!decimal.TryParse(AsString(o["qty"]), NumberStyles.Float, CultureInfo.InvariantCulture, out qty) || qty <= 0m)
                        continue;
                    if (!long.TryParse(AsString(o["time"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out ms) ||
                        ms < MinPlausibleTradeMs || ms > MaxPlausibleTradeMs)
                        continue;
                    if (!bool.TryParse(AsString(o["isBestMatch"]), out bestMatch) ||
                        !bool.TryParse(AsString(o["isBuyerMaker"]), out buyerMaker))
                        continue;
                    DateTime tradeTime;
                    try { tradeTime = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime; }
                    catch { continue; }
                    rows.Add(new object[] { instrument, id, price, qty, tradeTime, bestMatch, buyerMaker });
                }
            }
            // Header + valid rows only. Empty/invalid/partial payloads return a
            // header-only matrix instead of publishing 0/false/1899/1970 rows.
            object[,] table = new object[rows.Count + 1, 7];
            table[0, 0] = "SYMBOL";
            table[0, 1] = "TRADE_ID";
            table[0, 2] = "PRICE";
            table[0, 3] = "QUANTITY";
            table[0, 4] = "TRADE_TIME";
            table[0, 5] = "IS_BEST_MATCH";
            table[0, 6] = "BUYER_IS_MAKER";
            for (int i = 0; i < rows.Count; i++)
            {
                int r = i + 1;
                for (int j = 0; j < 7; j++)
                    table[r, j] = rows[i][j];
            }
            return table;
        }

        static string AsString(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return string.Empty;
            var value = token as JValue;
            if (value != null)
            {
                object raw = value.Value;
                if (raw == null) return string.Empty;
                string text = raw as string;
                if (text != null) return text;
                var formattable = raw as IFormattable;
                if (formattable != null) return formattable.ToString(null, CultureInfo.InvariantCulture);
                return Convert.ToString(raw, CultureInfo.InvariantCulture) ?? string.Empty;
            }
            return token.ToString(Formatting.None);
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
