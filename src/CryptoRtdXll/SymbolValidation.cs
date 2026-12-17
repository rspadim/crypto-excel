using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

namespace CryptoRtdXll
{
    /// <summary>
    /// Lightweight Binance symbol existence check using public ticker/price REST.
    /// Returns true only when Binance explicitly rejects the symbol as invalid
    /// (HTTP 400 / code -1121 / "Invalid symbol"). Network errors, timeouts and
    /// rate limits return null (unknown) so the WebSocket path behaves as before
    /// and slow/offline networks do not produce false "invalid symbol" errors.
    /// Definitive results are cached briefly per adapter-kind + symbol.
    /// </summary>
    static class SymbolValidation
    {
        sealed class Entry
        {
            public bool Invalid;
            public DateTime ExpiresUtc;
        }

        static readonly object Sync = new object();
        static readonly Dictionary<string, Entry> Cache = new Dictionary<string, Entry>(StringComparer.Ordinal);
        static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

        internal static Func<string, string, bool?> CheckOverrideForTests;

        internal static void ResetCacheForTests()
        {
            lock (Sync) { Cache.Clear(); }
        }

        static string BaseUrlFor(string kind)
        {
            switch (kind)
            {
                case "spot": return "https://api.binance.com/api/v3/ticker/price";
                case "usdm": return "https://fapi.binance.com/fapi/v1/ticker/price";
                case "coinm": return "https://dapi.binance.com/dapi/v1/ticker/price";
                default: return null;
            }
        }

        /// <summary>true = definitely invalid symbol; false = valid; null = unknown (network/other error).</summary>
        public static bool? Check(string kind, string symbol)
        {
            var overrideCheck = CheckOverrideForTests;
            if (overrideCheck != null)
            {
                try { return overrideCheck(kind, symbol); }
                catch { return null; }
            }
            string baseUrl = BaseUrlFor(kind);
            if (baseUrl == null || string.IsNullOrEmpty(symbol)) return null;
            string key = kind + "|" + symbol;
            lock (Sync)
            {
                Entry cached;
                if (Cache.TryGetValue(key, out cached) && cached.ExpiresUtc > DateTime.UtcNow)
                    return cached.Invalid ? (bool?)true : false;
            }

            bool? result = Query(baseUrl, symbol);
            if (result.HasValue)
            {
                lock (Sync)
                {
                    Cache[key] = new Entry { Invalid = result.Value, ExpiresUtc = DateTime.UtcNow.Add(CacheTtl) };
                }
            }
            return result;
        }

        static bool? Query(string baseUrl, string symbol)
        {
            try
            {
                string url = baseUrl + "?symbol=" + Uri.EscapeDataString(symbol);
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = 8000;
                request.ReadWriteTimeout = 8000;
                request.UserAgent = "CryptoRtd/1.2.0";
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int code = (int)response.StatusCode;
                    if (code >= 200 && code < 300) return false; // valid
                    return null;
                }
            }
            catch (WebException we)
            {
                var response = we.Response as HttpWebResponse;
                if (response == null) return null; // connection failure/timeout => unknown
                try
                {
                    using (response)
                    {
                        int code = (int)response.StatusCode;
                        string body = string.Empty;
                        try
                        {
                            using (var stream = response.GetResponseStream())
                            using (var reader = new StreamReader(stream, Encoding.UTF8))
                                body = reader.ReadToEnd();
                        }
                        catch { }
                        if (code == 400 && (body.IndexOf("-1121", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            body.IndexOf("Invalid symbol", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            body.IndexOf("invalid symbol", StringComparison.OrdinalIgnoreCase) >= 0))
                            return true;
                        return null;
                    }
                }
                catch { return null; }
            }
            catch
            {
                return null;
            }
        }
    }
}
