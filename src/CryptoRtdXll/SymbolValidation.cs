using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace CryptoRtdXll
{
    /// <summary>
    /// Lightweight Binance symbol existence check using public ticker/price REST.
    /// Returns true only when Binance explicitly rejects the symbol as invalid
    /// (HTTP 400 / code -1121 / "Invalid symbol"). Network errors, timeouts and
    /// rate limits return null (unknown). Callers must not treat null as a
    /// validated symbol; the adapters retry validation with backoff and surface a
    /// short ERROR instead of opening a WebSocket for an unvalidated symbol.
    /// Validation is asynchronous, single-flight per (kind, symbol) and uses a
    /// bounded LRU/TTL cache (definitive results 10 min, unknown results 15 s).
    /// </summary>
    static class SymbolValidation
    {
        sealed class Entry
        {
            public bool? Result;
            public DateTime ExpiresUtc;
            public DateTime LastAccessUtc;
        }

        internal static int QueryTimeoutMs = 4000;
        internal static int MaxCacheEntries = 256;
        static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
        static readonly TimeSpan UnknownCacheTtl = TimeSpan.FromSeconds(15);

        static readonly object Sync = new object();
        static readonly Dictionary<string, Entry> Cache = new Dictionary<string, Entry>(StringComparer.Ordinal);
        static readonly Dictionary<string, Task<bool?>> InFlight = new Dictionary<string, Task<bool?>>(StringComparer.Ordinal);
        static int _cacheGeneration;

        internal static Func<string, string, bool?> CheckOverrideForTests;
        internal static string BaseUrlOverrideForTests;
        internal static Func<DateTime> UtcNowForTests;

        static readonly HttpClient Client = CreateClient();

        static HttpClient CreateClient()
        {
            try
            {
                // .NET Framework defaults to only 2 connections per host, which
                // serializes symbol checks and stalls burst subscriptions.
                if (ServicePointManager.DefaultConnectionLimit < 64)
                    ServicePointManager.DefaultConnectionLimit = 64;
                if ((ServicePointManager.SecurityProtocol & SecurityProtocolType.Tls12) == 0)
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { }
            var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(30000) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CryptoRtd/1.2.2");
            return client;
        }

        static DateTime NowUtc()
        {
            var f = UtcNowForTests;
            return f != null ? f() : DateTime.UtcNow;
        }

        internal static int CacheCountForTests
        {
            get { lock (Sync) return Cache.Count; }
        }

        internal static void ResetCacheForTests()
        {
            ClearCache();
        }

        /// <summary>Clear cached results and invalidate in-flight writes (shutdown/reinit/tests).</summary>
        internal static void ClearCache()
        {
            lock (Sync)
            {
                _cacheGeneration++;
                Cache.Clear();
                InFlight.Clear();
            }
        }

        static void PruneExpiredLocked(DateTime now)
        {
            if (Cache.Count == 0) return;
            List<string> expired = null;
            foreach (var kv in Cache)
            {
                if (kv.Value.ExpiresUtc <= now)
                {
                    if (expired == null) expired = new List<string>();
                    expired.Add(kv.Key);
                }
            }
            if (expired != null)
            {
                foreach (var key in expired) Cache.Remove(key);
            }
        }

        static void TrimLruLocked()
        {
            int limit = Math.Max(1, MaxCacheEntries);
            while (Cache.Count > limit)
            {
                string oldestKey = null;
                DateTime oldest = DateTime.MaxValue;
                foreach (var kv in Cache)
                {
                    if (kv.Value.LastAccessUtc < oldest)
                    {
                        oldest = kv.Value.LastAccessUtc;
                        oldestKey = kv.Key;
                    }
                }
                if (oldestKey == null) break;
                Cache.Remove(oldestKey);
            }
        }

        static string BaseUrlFor(string kind)
        {
            string overridden = BaseUrlOverrideForTests;
            if (!string.IsNullOrEmpty(overridden)) return overridden;
            switch (kind)
            {
                case "spot": return "https://api.binance.com/api/v3/ticker/price";
                case "usdm": return "https://fapi.binance.com/fapi/v1/ticker/price";
                case "coinm": return "https://dapi.binance.com/dapi/v1/ticker/price";
                default: return null;
            }
        }

        /// <summary>true = definitely invalid symbol; false = valid; null = unknown (network/other error).</summary>
        public static Task<bool?> CheckAsync(string kind, string symbol)
        {
            return CheckAsync(kind, symbol, false);
        }

        /// <summary>
        /// revalidateUnknown bypasses a cached null result (used by adapters between
        /// retry attempts) while still honoring cached definitive true/false results.
        /// </summary>
        internal static Task<bool?> CheckAsync(string kind, string symbol, bool revalidateUnknown)
        {
            string baseUrl = BaseUrlFor(kind);
            if (baseUrl == null || string.IsNullOrEmpty(symbol))
                return Task.FromResult<bool?>(null);
            string key = kind + "|" + symbol;
            lock (Sync)
            {
                DateTime now = NowUtc();
                PruneExpiredLocked(now);
                Entry cached;
                if (Cache.TryGetValue(key, out cached) && cached.ExpiresUtc > now)
                {
                    if (!(revalidateUnknown && !cached.Result.HasValue))
                    {
                        cached.LastAccessUtc = now;
                        return Task.FromResult(cached.Result);
                    }
                    Cache.Remove(key);
                }
                Task<bool?> running;
                if (InFlight.TryGetValue(key, out running))
                {
                    if (!running.IsCompleted) return running;
                    // Completed task whose cleanup continuation has not run yet:
                    // never return stale in-flight work after cache expiry.
                    InFlight.Remove(key);
                }
                int generation = _cacheGeneration;
                // Always start via Task.Run so the task is stored in InFlight
                // before it can complete (even when the test override is synchronous).
                running = Task.Run(() => ResolveAndCacheAsync(kind, baseUrl, key, symbol, generation));
                InFlight[key] = running;
                running.ContinueWith(t =>
                {
                    var ignored = t.Exception;
                    lock (Sync)
                    {
                        Task<bool?> current;
                        if (InFlight.TryGetValue(key, out current) && ReferenceEquals(current, t))
                            InFlight.Remove(key);
                    }
                }, TaskScheduler.Default);
                return running;
            }
        }

        public static bool? Check(string kind, string symbol)
        {
            return CheckAsync(kind, symbol).GetAwaiter().GetResult();
        }

        static async Task<bool?> ResolveAndCacheAsync(string kind, string baseUrl, string key, string symbol, int generation)
        {
            bool? result = null;
            try
            {
                var overrideCheck = CheckOverrideForTests;
                if (overrideCheck != null)
                    result = overrideCheck(kind, symbol);
                else
                    result = await QueryAsync(baseUrl, symbol).ConfigureAwait(false);
            }
            catch
            {
                result = null;
            }
            lock (Sync)
            {
                if (generation == _cacheGeneration)
                {
                    DateTime now = NowUtc();
                    PruneExpiredLocked(now);
                    Cache[key] = new Entry
                    {
                        Result = result,
                        ExpiresUtc = now.Add(result.HasValue ? CacheTtl : UnknownCacheTtl),
                        LastAccessUtc = now
                    };
                    TrimLruLocked();
                }
            }
            return result;
        }

        static async Task<bool?> QueryAsync(string baseUrl, string symbol)
        {
            try
            {
                string url = baseUrl + "?symbol=" + Uri.EscapeDataString(symbol);
                int timeoutMs = Math.Max(100, QueryTimeoutMs);
                using (var cts = new CancellationTokenSource(timeoutMs))
                using (var response = await Client.GetAsync(url, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false))
                {
                    int code = (int)response.StatusCode;
                    if (code >= 200 && code < 300) return false; // valid
                    if (code == 400)
                    {
                        // ResponseContentRead already buffered the body under cts.Token.
                        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (body.IndexOf("-1121", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            body.IndexOf("Invalid symbol", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            body.IndexOf("invalid symbol", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                    return null;
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
