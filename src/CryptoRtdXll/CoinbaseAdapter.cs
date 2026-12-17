using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NLog;
using CryptoRtdXll;

namespace CryptoRtd
{
    /// <summary>
    /// Coinbase Exchange (former GDAX) ticker adapter.
    /// The old wss://ws-feed.gdax.com endpoint was retired; Coinbase's current
    /// public feed is wss://ws-feed.exchange.coinbase.com and accepts the same
    /// ticker subscribe message.
    /// </summary>
    class CoinbaseAdapter
    {
        static readonly ILogger Log = RtdLog.For("Coinbase");
        public const string COINBASE = "COINBASE";
        public const string GDAX = "GDAX";
        const string Endpoint = "wss://ws-feed.exchange.coinbase.com";

        static readonly HashSet<string> Fields = new HashSet<string>(StringComparer.Ordinal)
        {
            "BID", "BID_SIZE", "ASK", "ASK_SIZE", "LAST", "LAST_SIZE", "SIDE",
            "OPEN", "HIGH", "LOW", "VOL", "VOL_30D", "TRADE_ID", "TIME", "SYMBOL"
        };

        static readonly HashSet<string> NumericFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "BID", "BID_SIZE", "ASK", "ASK_SIZE", "LAST", "LAST_SIZE",
            "OPEN", "HIGH", "LOW", "VOL", "VOL_30D"
        };

        readonly SubscriptionManager _subMgr;
        readonly GdaxWebSocketClient _socket;
        readonly object _sync = new object();
        readonly CancellationTokenSource _cts = new CancellationTokenSource();
        readonly HashSet<string> _subscribedProducts = new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string, int> _pathRefs = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly Dictionary<string, HashSet<string>> _productPaths = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        readonly Dictionary<string, Task> _retryTasks = new Dictionary<string, Task>(StringComparer.Ordinal);
        readonly Dictionary<string, CancellationTokenSource> _productCts = new Dictionary<string, CancellationTokenSource>(StringComparer.Ordinal);
        volatile bool _stopped;
        volatile bool _started;

        public CoinbaseAdapter(SubscriptionManager subMgr)
        {
            _subMgr = subMgr;
            _socket = new GdaxWebSocketClient(new Uri(Endpoint));
            _socket.MessageReceived += OnMessage;
        }

        public static bool IsValidField(string field)
        {
            return Fields.Contains(field ?? string.Empty);
        }

        public void Start()
        {
            if (_stopped || _started) return;
            _started = true;
            Log.Info("Starting Coinbase adapter endpoint={0}", Endpoint);
            try
            {
                _socket.Start();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Coinbase adapter failed to start");
            }
        }

        public void Stop()
        {
            if (_stopped) return;
            _stopped = true;
            Log.Info("Stopping Coinbase adapter");
            try { _socket.MessageReceived -= OnMessage; } catch { }
            try { _cts.Cancel(); } catch { }
            List<Task> tasks;
            List<CancellationTokenSource> productCts;
            lock (_sync)
            {
                tasks = _retryTasks.Values.ToList();
                productCts = _productCts.Values.ToList();
                _retryTasks.Clear();
                _productCts.Clear();
                _pathRefs.Clear();
                _productPaths.Clear();
                _subscribedProducts.Clear();
            }
            foreach (var pcts in productCts)
            {
                try { pcts.Cancel(); } catch { }
            }
            try { _socket.ClosePermanently(); }
            catch (Exception ex) { Log.Warn(ex, "Coinbase adapter stop error"); }
            try { _socket.ClearSubscribedInstruments(); } catch { }
            try { Task.WaitAll(tasks.ToArray(), 1500); }
            catch (Exception ex) { Log.Debug(ex, "Coinbase retry task wait error"); }
            foreach (var pcts in productCts)
            {
                try { pcts.Dispose(); } catch { }
            }
        }

        public static string NormalizeField(string field)
        {
            switch (field)
            {
                case "LAST_PRICE":
                case "PRICE":
                    return "LAST";
                case "LAST_SIDE":
                    return "SIDE";
                case "OPEN_24H":
                    return "OPEN";
                case "HIGH_24H":
                    return "HIGH";
                case "LOW_24H":
                    return "LOW";
                case "VOLUME_24H":
                    return "VOL";
                case "VOLUME_30D":
                    return "VOL_30D";
                default:
                    return field;
            }
        }

        public object Subscribe(string origin, string instrument, string field)
        {
            Log.Debug("Subscribe origin={0} instrument={1} field={2}", origin, instrument, field);
            if (_stopped) return SubscriptionManager.UninitializedValue;
            string product = (instrument ?? string.Empty).Trim().ToUpperInvariant();
            field = NormalizeField((field ?? string.Empty).Trim().ToUpperInvariant());
            if (!IsValidField(field)) return "ERROR: Unsupported field";

            string path = SubscriptionManager.FormatPath(COINBASE, string.Empty, product, field);
            bool startRetry = false;
            lock (_sync)
            {
                if (_stopped) return SubscriptionManager.UninitializedValue;
                int refs;
                _pathRefs.TryGetValue(path, out refs);
                _pathRefs[path] = refs + 1;
                HashSet<string> paths;
                if (!_productPaths.TryGetValue(product, out paths))
                {
                    paths = new HashSet<string>(StringComparer.Ordinal);
                    _productPaths[product] = paths;
                }
                paths.Add(path);
                if (!_subscribedProducts.Contains(product) && !_retryTasks.ContainsKey(product))
                {
                    var pcts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    _productCts[product] = pcts;
                    _retryTasks[product] = LaunchRetry(product, pcts);
                    startRetry = true;
                }
            }
            if (startRetry)
                Log.Info("Subscribing Coinbase product={0}", product);
            return SubscriptionManager.UninitializedValue;
        }

        public void Unsubscribe(string origin, string instrument, string field, int num)
        {
            if (string.IsNullOrEmpty(instrument) || string.IsNullOrEmpty(field)) return;
            string product = instrument.Trim().ToUpperInvariant();
            field = NormalizeField(field.Trim().ToUpperInvariant());
            string path = SubscriptionManager.FormatPath(COINBASE, string.Empty, product, field);
            string toUnsubscribe = null;
            CancellationTokenSource toCancel = null;
            lock (_sync)
            {
                int refs;
                if (!_pathRefs.TryGetValue(path, out refs)) return;
                if (refs > 1)
                {
                    _pathRefs[path] = refs - 1;
                    return;
                }
                _pathRefs.Remove(path);
                HashSet<string> paths;
                if (_productPaths.TryGetValue(product, out paths))
                {
                    paths.Remove(path);
                    if (paths.Count == 0)
                    {
                        _productPaths.Remove(product);
                        _subscribedProducts.Remove(product);
                        _retryTasks.Remove(product);
                        if (_productCts.TryGetValue(product, out toCancel))
                            _productCts.Remove(product);
                        toUnsubscribe = product;
                    }
                }
            }
            if (toCancel != null)
            {
                try { toCancel.Cancel(); } catch { }
                try { toCancel.Dispose(); } catch { }
            }
            if (toUnsubscribe != null)
            {
                try { _socket.UnsubscribeTickers(toUnsubscribe); }
                catch (Exception ex) { Log.Debug(ex, "Coinbase unsubscribe failed product={0}", toUnsubscribe); }
            }
        }

        private Task LaunchRetry(string product, CancellationTokenSource pcts)
        {
            return Task.Run(async () =>
            {
                var token = pcts.Token;
                int maxAttempts = 12;
                try
                {
                    for (int attempt = 1; attempt <= maxAttempts; attempt++)
                    {
                        if (_stopped || token.IsCancellationRequested) return;
                        bool stillWanted;
                        lock (_sync)
                        {
                            stillWanted = _productPaths.ContainsKey(product);
                        }
                        if (!stillWanted) return;
                        try
                        {
                            await _socket.SubscribeTickers(product).ConfigureAwait(false);
                            if (_stopped)
                            {
                                _socket.RemoveSubscribedInstrument(product);
                                return;
                            }
                            lock (_sync)
                            {
                                if (_productPaths.ContainsKey(product))
                                    _subscribedProducts.Add(product);
                            }
                            Log.Info("SubscribeTickers sent product={0} attempt={1}", product, attempt);
                            return;
                        }
                        catch (Exception ex)
                        {
                            Log.Debug("SubscribeTickers failed product={0} attempt={1}: {2}",
                                product, attempt, RtdLog.ErrorText(ex));
                        }
                        if (attempt < maxAttempts)
                        {
                            if (token.WaitHandle.WaitOne(250 * Math.Min(attempt, 4)))
                                return;
                        }
                    }
                    lock (_sync)
                    {
                        _subscribedProducts.Remove(product);
                    }
                    Log.Error("SubscribeTickers gave up product={0} after {1} attempts", product, maxAttempts);
                    SetProductError(product, "ERROR: subscribe failed");
                }
                catch (Exception ex)
                {
                    if (!(ex is OperationCanceledException))
                        Log.Error(ex, "Coinbase subscribe task failed product={0}", product);
                }
                finally
                {
                    lock (_sync)
                    {
                        CancellationTokenSource current;
                        if (_productCts.TryGetValue(product, out current) && ReferenceEquals(current, pcts))
                        {
                            _productCts.Remove(product);
                            _retryTasks.Remove(product);
                        }
                    }
                }
            });
        }

        private void SetProductError(string product, string error)
        {
            if (_stopped) return;
            List<string> paths;
            lock (_sync)
            {
                HashSet<string> set;
                paths = _productPaths.TryGetValue(product, out set) ? set.ToList() : new List<string>();
            }
            lock (_subMgr)
            {
                foreach (var path in paths)
                    _subMgr.Set(path, error);
            }
        }

        private void OnMessage(object sender, WebSocketMessageEventArgs e)
        {
            if (_stopped) return;
            try
            {
                var msg = e.Message as JObject;
                if (msg == null) return;
                string type = (string)msg["type"];
                if (type == "error")
                {
                    string message = (string)msg["message"] ?? string.Empty;
                    string reason = (string)msg["reason"] ?? string.Empty;
                    Log.Warn("Coinbase error message={0} reason={1}",
                        RtdLog.SanitizeOneLine(message, 200), RtdLog.SanitizeOneLine(reason, 200));
                    HandleServerError(product => reason.IndexOf(product, StringComparison.OrdinalIgnoreCase) >= 0
                        || message.IndexOf(product, StringComparison.OrdinalIgnoreCase) >= 0);
                    return;
                }
                if (type == "subscriptions")
                {
                    Log.Debug("Coinbase subscriptions confirmed");
                    return;
                }
                if (type != "ticker") return;

                string product = ((string)msg["product_id"] ?? string.Empty).Trim().ToUpperInvariant();
                if (product.Length == 0) return;

                lock (_subMgr)
                {
                    SetField(product, "BID", msg["best_bid"]);
                    SetField(product, "BID_SIZE", msg["best_bid_size"]);
                    SetField(product, "ASK", msg["best_ask"]);
                    SetField(product, "ASK_SIZE", msg["best_ask_size"]);
                    SetField(product, "LAST", msg["price"]);
                    SetField(product, "LAST_SIZE", msg["last_size"]);
                    SetField(product, "SIDE", msg["side"]);
                    SetField(product, "OPEN", msg["open_24h"]);
                    SetField(product, "HIGH", msg["high_24h"]);
                    SetField(product, "LOW", msg["low_24h"]);
                    SetField(product, "VOL", msg["volume_24h"]);
                    SetField(product, "VOL_30D", msg["volume_30d"]);
                    SetField(product, "TRADE_ID", msg["trade_id"]);
                    SetField(product, "TIME", msg["time"]);
                    SetField(product, "SYMBOL", msg["product_id"]);
                }
            }
            catch (Exception ex)
            {
                // keep the websocket alive
                Log.Error(ex, "Error handling Coinbase message");
            }
        }

        private void HandleServerError(Func<string, bool> matcher)
        {
            List<string> affected = new List<string>();
            List<CancellationTokenSource> toCancel = new List<CancellationTokenSource>();
            lock (_sync)
            {
                foreach (var product in _subscribedProducts.ToList())
                {
                    if (matcher(product))
                    {
                        _subscribedProducts.Remove(product);
                        _retryTasks.Remove(product);
                        affected.Add(product);
                    }
                }
                foreach (var product in _retryTasks.Keys.ToList())
                {
                    if (_productPaths.ContainsKey(product) && matcher(product))
                    {
                        _retryTasks.Remove(product);
                        if (!affected.Contains(product))
                            affected.Add(product);
                    }
                }
                foreach (var product in affected)
                {
                    CancellationTokenSource pcts;
                    if (_productCts.TryGetValue(product, out pcts))
                    {
                        _productCts.Remove(product);
                        toCancel.Add(pcts);
                    }
                }
            }
            foreach (var pcts in toCancel)
            {
                try { pcts.Cancel(); } catch { }
                try { pcts.Dispose(); } catch { }
            }
            foreach (var product in affected)
            {
                _socket.RemoveSubscribedInstrument(product);
                Log.Warn("Coinbase product rejected/invalidated product={0}", product);
                SetProductError(product, "ERROR: subscribe failed");
            }
        }

        private void SetField(string product, string field, JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return;
            if (!(token is JValue)) return;
            object raw = ((JValue)token).Value;
            if (raw == null) return;

            object value;
            if (NumericFields.Contains(field))
            {
                decimal dec;
                if (raw is decimal || raw is double || raw is float || raw is long || raw is int)
                {
                    try { dec = Convert.ToDecimal(raw, CultureInfo.InvariantCulture); }
                    catch { return; }
                }
                else
                {
                    string s = raw as string;
                    if (s == null || !decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out dec))
                        return;
                }
                value = dec;
            }
            else if (field == "TRADE_ID")
            {
                long id;
                if (raw is long) id = (long)raw;
                else if (!long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                    return;
                value = id;
            }
            else if (field == "TIME")
            {
                DateTime dt;
                if (raw is DateTime)
                {
                    dt = (DateTime)raw;
                }
                else
                {
                    string s = raw as string;
                    if (s == null || !DateTime.TryParse(s, CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt))
                        return;
                }
                if (dt.Kind == DateTimeKind.Utc)
                    dt = dt.ToLocalTime();
                else if (dt.Kind == DateTimeKind.Unspecified)
                    dt = DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();
                value = dt;
            }
            else
            {
                string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
                if (string.IsNullOrEmpty(s)) return;
                value = s;
            }
            _subMgr.Set(SubscriptionManager.FormatPath(COINBASE, string.Empty, product, field), value);
        }
    }
}
