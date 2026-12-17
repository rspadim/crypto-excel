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
    /// rate limits return null (unknown) so the WebSocket path behaves as before
    /// and slow/offline networks do not produce false "invalid symbol" errors.
    /// Validation is asynchronous, single-flight per (kind, symbol) and uses a
    /// bounded cache (definitive results 10 min, unknown results 15 s).
    /// </summary>
    static class SymbolValidation
    {
        sealed class Entry
        {
            public bool? Result;
            public DateTime ExpiresUtc;
        }

        const int QueryTimeoutMs = 4000;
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
            var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(QueryTimeoutMs + 1000) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CryptoRtd/1.2.1");
            return client;
        }

        static DateTime NowUtc()
        {
            var f = UtcNowForTests;
            return f != null ? f() : DateTime.UtcNow;
        }

        internal static void ResetCacheForTests()
        {
            lock (Sync)
            {
                _cacheGeneration++;
                Cache.Clear();
                InFlight.Clear();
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
            string baseUrl = BaseUrlFor(kind);
            if (baseUrl == null || string.IsNullOrEmpty(symbol))
                return Task.FromResult<bool?>(null);
            string key = kind + "|" + symbol;
            lock (Sync)
            {
                Entry cached;
                DateTime now = NowUtc();
                if (Cache.TryGetValue(key, out cached) && cached.ExpiresUtc > now)
                    return Task.FromResult(cached.Result);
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
                    Cache[key] = new Entry
                    {
                        Result = result,
                        ExpiresUtc = NowUtc().Add(result.HasValue ? CacheTtl : UnknownCacheTtl)
                    };
                }
            }
            return result;
        }

        static async Task<bool?> QueryAsync(string baseUrl, string symbol)
        {
            try
            {
                string url = baseUrl + "?symbol=" + Uri.EscapeDataString(symbol);
                using (var cts = new CancellationTokenSource(QueryTimeoutMs))
                using (var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                {
                    int code = (int)response.StatusCode;
                    if (code >= 200 && code < 300) return false; // valid
                    if (code == 400)
                    {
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
