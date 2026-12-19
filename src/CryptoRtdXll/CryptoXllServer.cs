using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using CryptoRtd;
using ExcelDna.ComInterop;
using ExcelDna.Integration;
using ExcelDna.Integration.Rtd;
using Newtonsoft.Json.Linq;
using NLog;

namespace CryptoRtdXll
{
    public class AddIn : IExcelAddIn
    {
        static string SafeXllPath()
        {
            try { return ExcelDnaUtil.XllPath ?? "<unknown>"; }
            catch (Exception ex) { return "<unavailable: " + ex.GetType().Name + ">"; }
        }

        static string SafeProcessPath()
        {
            try { return System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName; }
            catch { return "<unknown>"; }
        }

        public void AutoOpen()
        {
            RtdLog.Initialize();
            ILogger log = RtdLog.For("AddIn");
            try
            {
                log.Info("AutoOpen start. version={0} bitness={1} xll={2} process={3} logFile={4}",
                    typeof(AddIn).Assembly.GetName().Version,
                    IntPtr.Size == 8 ? "64-bit" : "32-bit",
                    SafeXllPath(), SafeProcessPath(), RtdLog.LogFile);
            }
            catch { }
            try
            {
                TlsPolicy.ApplyFromConfig();
                if (CryptoConfig.Current.AllowInvalidTls)
                    RtdLog.For("AddIn").Warn("TLS certificate validation DISABLED by config.json allowInvalidTls=true");
            }
            catch { }

            try
            {
                ComServer.DllRegisterServer();
                log.Info("AutoOpen complete: ComServer registered");
            }
            catch (Exception ex)
            {
                log.Error(ex, "AutoOpen failed during ComServer.DllRegisterServer");
                throw;
            }
        }

        public void AutoClose()
        {
            // Do NOT call ComServer.DllUnregisterServer() here: with multiple Excel
            // processes open, closing/unloading one instance must not remove the
            // "crypto" ProgId/CLSID registry entries used by the other instances.
            // The installer's uninstaller removes the COM registration.
            RtdLog.For("AddIn").Info("AutoClose (COM registration kept; removed by uninstaller)");
            RtdLog.Shutdown();
        }
    }

    [ComVisible(true)]
    [ProgId("crypto")]
    [Guid("0C4B8374-4DDF-3328-BE1B-77A613C4464A")]
    public class CryptoRtdXllServer : ExcelRtdServer
    {
        readonly SubscriptionManager _subMgr = new SubscriptionManager();
        readonly Dictionary<int, ExcelRtdServer.Topic> _topics = new Dictionary<int, ExcelRtdServer.Topic>();
        readonly Dictionary<int, SubscriptionRoute> _routes = new Dictionary<int, SubscriptionRoute>();
        readonly object _topicsLock = new object();
        BinanceAdapter _binanceAdapter;
        BinanceFuturesAdapter _futuresAdapter;
        CoinbaseAdapter _coinbaseAdapter;
        Timer _timer;
        volatile bool _stopping;
        int _timerBusy;
        int _conflateMs;
        long _lastFlushTimestamp;
        DateTime _lastClockUpdateUtc = DateTime.MinValue;

        public const string CLOCK = "CLOCK";
        internal static int ClockRefreshMs = 1000;
        internal static int RtdTimerIntervalMs = 500;

        protected override bool ServerStart()
        {
            ILogger log = RtdLog.For("Server");
            log.Info("ServerStart begin");
            try
            {
                if (_timer != null || _binanceAdapter != null || _futuresAdapter != null || _coinbaseAdapter != null)
                {
                    try { ServerTerminate(); } catch (Exception ex) { log.Warn(ex, "Previous server cleanup failed"); }
                }
                _stopping = false;
                lock (_topicsLock)
                {
                    _topics.Clear();
                    _routes.Clear();
                }
                lock (_subMgr)
                {
                    _subMgr.Clear();
                }
                _binanceAdapter = new BinanceAdapter(_subMgr);
                _futuresAdapter = new BinanceFuturesAdapter(_subMgr);
                // Coinbase connects lazily on the first COINBASE/GDAX subscription
                // (Binance-only workbooks must not keep an idle Coinbase socket).
                _coinbaseAdapter = new CoinbaseAdapter(_subMgr);
                _lastClockUpdateUtc = DateTime.MinValue;
                int conflateMs = CryptoConfig.Current.ConflateMs;
                if (conflateMs < CryptoConfig.MinConflateMs) conflateMs = CryptoConfig.MinConflateMs;
                if (conflateMs > CryptoConfig.MaxConflateMs) conflateMs = CryptoConfig.MaxConflateMs;
                _conflateMs = conflateMs;
                _lastFlushTimestamp = 0;
                TlsPolicy.Apply(CryptoConfig.Current.AllowInvalidTls);
                int timerInterval = Math.Max(10, RtdTimerIntervalMs);
                _timer = new Timer(TimerElapsed, null, timerInterval, timerInterval);
                log.Info("ServerStart complete conflateMs={0}", conflateMs);
                return true;
            }
            catch (Exception ex)
            {
                log.Error(ex, "ServerStart failed");
                throw;
            }
        }

        protected override void ServerTerminate()
        {
            ILogger log = RtdLog.For("Server");
            log.Info("ServerTerminate begin");
            _stopping = true;
            if (_timer != null)
            {
                try { _timer.Dispose(); } catch (Exception ex) { log.Warn(ex, "Timer dispose failed"); }
                _timer = null;
                // Wait briefly for an in-flight timer callback to finish.
                DateTime deadline = DateTime.UtcNow.AddMilliseconds(300);
                while (Volatile.Read(ref _timerBusy) != 0 && DateTime.UtcNow < deadline)
                    Thread.Sleep(10);
            }
            if (_binanceAdapter != null)
            {
                try { _binanceAdapter.UnsubscribeAllStreams(); }
                catch (Exception ex) { log.Error(ex, "Binance adapter stop failed"); }
                _binanceAdapter = null;
            }
            if (_futuresAdapter != null)
            {
                try { _futuresAdapter.Stop(); }
                catch (Exception ex) { log.Error(ex, "Futures adapter stop failed"); }
                _futuresAdapter = null;
            }
            if (_coinbaseAdapter != null)
            {
                try { _coinbaseAdapter.Stop(); }
                catch (Exception ex) { log.Error(ex, "Coinbase adapter stop failed"); }
                _coinbaseAdapter = null;
            }
            lock (_topicsLock)
            {
                _topics.Clear();
                _routes.Clear();
            }
            lock (_subMgr)
            {
                _subMgr.Clear();
            }
            try { CryptoFunctions.ClearCache(); } catch { }
            try { SymbolValidation.ClearCache(); } catch { }
            log.Info("ServerTerminate complete");
            RtdLog.Flush();
        }

        private static string Upper(IList<string> topicInfo, int index)
        {
            if (index < 0 || index >= topicInfo.Count) return string.Empty;
            return (topicInfo[index] ?? string.Empty).Trim().ToUpperInvariant();
        }

        private static string CanonicalOrigin(string origin)
        {
            switch (origin)
            {
                case "BINANCE_FUTURES_USDM": return BinanceFuturesAdapter.BINANCE_FUTURES;
                case "BINANCE_FUTURES_USDM_DEPTH": return BinanceFuturesAdapter.BINANCE_FUTURES_DEPTH;
                case "BINANCE_FUTURES_USDM_CANDLE": return BinanceFuturesAdapter.BINANCE_FUTURES_CANDLE;
                case "BINANCE_FUTURES_USDM_TRADE": return BinanceFuturesAdapter.BINANCE_FUTURES_TRADE;
                case "BINANCE_FUTURES_COINM": return BinanceFuturesAdapter.BINANCE_FUTURES_COIN;
                case "BINANCE_FUTURES_COINM_DEPTH": return BinanceFuturesAdapter.BINANCE_FUTURES_COIN_DEPTH;
                case "BINANCE_FUTURES_COINM_CANDLE": return BinanceFuturesAdapter.BINANCE_FUTURES_COIN_CANDLE;
                case "BINANCE_FUTURES_COINM_TRADE": return BinanceFuturesAdapter.BINANCE_FUTURES_COIN_TRADE;
                default: return origin;
            }
        }

        private static bool IsCandleOrigin(string origin)
        {
            return origin == BinanceAdapter.BINANCE_CANDLE
                || origin == BinanceFuturesAdapter.BINANCE_FUTURES_CANDLE
                || origin == BinanceFuturesAdapter.BINANCE_FUTURES_COIN_CANDLE;
        }

        private static bool IsDepthOrigin(string origin)
        {
            return origin == BinanceAdapter.BINANCE_DEPTH
                || origin == BinanceFuturesAdapter.BINANCE_FUTURES_DEPTH
                || origin == BinanceFuturesAdapter.BINANCE_FUTURES_COIN_DEPTH;
        }

        private static bool IsSpotOrigin(string origin)
        {
            return origin == BinanceAdapter.BINANCE
                || origin == BinanceAdapter.BINANCE_24H
                || origin == BinanceAdapter.BINANCE_DEPTH
                || origin == BinanceAdapter.BINANCE_CANDLE
                || origin == BinanceAdapter.BINANCE_TRADE
                || origin == BinanceAdapter.BINANCE_HISTORY;
        }

        private static readonly Regex BinanceSymbolRegex =
            new Regex("^[\\p{L}\\p{N}]+(?:_[\\p{L}\\p{N}]+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex CoinbaseProductRegex =
            new Regex("^[A-Z0-9]{1,15}-[A-Z0-9]{1,15}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex IntegerTokenRegex =
            new Regex("^[+-]?\\d+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static bool IsValidBinanceSymbol(string instrument)
        {
            if (string.IsNullOrEmpty(instrument) || instrument.Length > 30) return false;
            return BinanceSymbolRegex.IsMatch(instrument);
        }

        private static bool TryParseStrictInt(string raw, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(raw)) return false;
            return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        private static string ShortError(string message)
        {
            return "ERROR: " + RtdLog.SanitizeOneLine(message, 113);
        }

        private static string UnsupportedFieldError(string field)
        {
            if (string.IsNullOrWhiteSpace(field))
                return "ERROR: Missing field";
            return "ERROR: Unsupported field: " + RtdLog.SanitizeOneLine(field, 40);
        }

        private static string ErrorLogSignature(string error)
        {
            if (string.IsNullOrEmpty(error)) return "empty";
            if (error.StartsWith("ERROR: Unsupported field", StringComparison.OrdinalIgnoreCase)) return "Unsupported field";
            if (error.StartsWith("ERROR: Invalid instrument", StringComparison.OrdinalIgnoreCase)) return "Invalid instrument";
            if (error.StartsWith("ERROR: Invalid interval", StringComparison.OrdinalIgnoreCase)) return "Invalid interval";
            if (error.StartsWith("ERROR: Invalid depth", StringComparison.OrdinalIgnoreCase)) return "Invalid depth";
            if (error.StartsWith("ERROR: Invalid limit", StringComparison.OrdinalIgnoreCase)) return "Invalid limit";
            if (error.StartsWith("ERROR: use CRYPTORTD_HISTORY", StringComparison.OrdinalIgnoreCase)) return "history limit > 1";
            if (error.StartsWith("ERROR: subscribe failed", StringComparison.OrdinalIgnoreCase)) return "subscribe failed";
            if (error.StartsWith("ERROR: Expected", StringComparison.OrdinalIgnoreCase))
                return RtdLog.SanitizeOneLine(error, 80);
            if (error.StartsWith("ERROR: Unknown", StringComparison.OrdinalIgnoreCase)) return "Unknown origin";
            return "other validation error";
        }

        private void ReleaseTopic(int topicId)
        {
            SubscriptionRoute route;
            lock (_topicsLock)
            {
                _topics.Remove(topicId);
                _routes.TryGetValue(topicId, out route);
                _routes.Remove(topicId);
            }
            lock (_subMgr)
            {
                _subMgr.Unsubscribe(topicId);
            }
            if (route != null && !route.IsClock)
            {
                try
                {
                    if (route.Origin == CoinbaseAdapter.COINBASE)
                    {
                        if (_coinbaseAdapter != null)
                            _coinbaseAdapter.Unsubscribe(route.Origin, route.Instrument, route.Field, route.Num);
                    }
                    else if (BinanceFuturesAdapter.IsFuturesOrigin(route.Origin))
                    {
                        if (_futuresAdapter != null)
                            _futuresAdapter.Unsubscribe(route.Origin, route.Instrument, route.Field, route.HasNum ? route.Num : -1);
                    }
                    else if (_binanceAdapter != null)
                    {
                        _binanceAdapter.Unsubscribe(route.Origin, route.Instrument, route.Field, route.Num);
                    }
                }
                catch (Exception ex)
                {
                    RtdLog.For("Rtd").Warn(ex, "Adapter unsubscribe failed topic={0} origin={1} instrument={2} field={3}",
                        topicId, route.Origin, route.Instrument, route.Field);
                }
            }
        }

        private void TrackTopic(ExcelRtdServer.Topic topic, SubscriptionRoute route)
        {
            lock (_topicsLock)
            {
                _topics[topic.TopicId] = topic;
                _routes[topic.TopicId] = route;
            }
        }

        private void UntrackTopic(int topicId)
        {
            lock (_topicsLock)
            {
                _topics.Remove(topicId);
                _routes.Remove(topicId);
            }
        }

        protected override object ConnectData(ExcelRtdServer.Topic topic, IList<string> topicInfo, ref bool newValues)
        {
            ILogger log = RtdLog.For("Rtd");
            int topicId = topic != null ? topic.TopicId : -1;
            string argsText = RtdLog.DescribeArgs(topicInfo);
            try
            {
                object result = ConnectDataCore(topic, topicInfo, ref newValues);
                string resultText = result as string;
                if (resultText != null && resultText.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase))
                {
                    // Invalid-cell storms (e.g. hundreds of bad formulas) are
                    // collapsed by error signature; the cell still gets the short ERROR.
                    string signature = ErrorLogSignature(resultText);
                    if (LogThrottle.Allow("connect-error|" + signature, 60000))
                    {
                        log.Warn("ConnectData topic={0} args=[{1}] -> {2} newValues={3}",
                            topicId, argsText, RtdLog.DescribeValue(result), newValues);
                    }
                }
                else
                {
                    // Logged once per subscription, never per market-data update.
                    log.Info("ConnectData topic={0} args=[{1}] -> {2} newValues={3}",
                        topicId, argsText, RtdLog.DescribeValue(result), newValues);
                }
                return result;
            }
            catch (Exception ex)
            {
                log.Error(ex, "ConnectData failed topic={0} args=[{1}]", topicId, argsText);
                return ShortError("internal error");
            }
        }

        private object ConnectDataCore(ExcelRtdServer.Topic topic, IList<string> topicInfo, ref bool newValues)
        {
            try
            {
                newValues = true;

                if (topic == null) return ShortError("missing topic");
                if (topicInfo == null || topicInfo.Count == 0)
                    return ShortError("missing topic");

                // Reusing a TopicId without DisconnectData must release the previous
                // route/subscription (server + adapter refcount) before validating anew.
                ReleaseTopic(topic.TopicId);

                string origin = CanonicalOrigin(Upper(topicInfo, 0));
                if (origin.Length == 0)
                    return ShortError("missing origin");

                if (origin == CLOCK)
                {
                    if (topicInfo.Count != 1)
                        return ShortError("Expected: CLOCK");
                    TrackTopic(topic, SubscriptionRoute.ForClock());
                    lock (_subMgr) { _subMgr.Subscribe(topic.TopicId, CLOCK); }
                    return DateTime.Now;
                }

                bool spot = IsSpotOrigin(origin);
                bool futures = BinanceFuturesAdapter.IsFuturesOrigin(origin);
                bool coinbase = origin == CoinbaseAdapter.COINBASE || origin == CoinbaseAdapter.GDAX;
                if (!spot && !futures && !coinbase)
                    return ShortError("Unsupported origin: " + RtdLog.Truncate(RtdLog.SanitizeOneLine(origin, 40), 40));

                if (coinbase)
                {
                    if (topicInfo.Count != 3)
                        return ShortError("Expected: origin, instrument, field");
                }
                else if (origin == BinanceAdapter.BINANCE_HISTORY)
                {
                    if (topicInfo.Count < 2 || topicInfo.Count > 4)
                        return ShortError("Expected: origin, instrument[, field][, limit]");
                }
                else if (IsDepthOrigin(origin) || IsCandleOrigin(origin))
                {
                    if (topicInfo.Count != 4)
                        return IsCandleOrigin(origin)
                            ? ShortError("Expected: origin, instrument, interval, field")
                            : ShortError("Expected: origin, instrument, field, depth");
                }
                else
                {
                    if (topicInfo.Count != 3)
                        return ShortError("Expected: origin, instrument, field");
                }

                string instrument = Upper(topicInfo, 1);
                if (instrument.Length == 0)
                    return ShortError("missing instrument");
                if (coinbase)
                {
                    if (!CoinbaseProductRegex.IsMatch(instrument))
                        return ShortError("Invalid instrument (expected BASE-QUOTE)");
                }
                else
                {
                    if (!IsValidBinanceSymbol(instrument))
                        return ShortError("Invalid instrument");
                }

                string field;
                int num = -1;
                int limit = 100;

                if (origin == BinanceAdapter.BINANCE_HISTORY)
                {
                    field = RtdFields.PRICE;
                    limit = 1;
                    if (topicInfo.Count == 3)
                    {
                        string arg2 = Upper(topicInfo, 2);
                        int parsed;
                        if (TryParseStrictInt(arg2, out parsed))
                        {
                            limit = parsed;
                        }
                        else if (IntegerTokenRegex.IsMatch(arg2))
                        {
                            return ShortError("Invalid limit (expected 1)");
                        }
                        else
                        {
                            field = arg2;
                        }
                    }
                    else if (topicInfo.Count == 4)
                    {
                        field = Upper(topicInfo, 2);
                        string limitRaw = Upper(topicInfo, 3);
                        int parsed;
                        if (!TryParseStrictInt(limitRaw, out parsed))
                            return ShortError("Invalid limit (expected 1)");
                        limit = parsed;
                    }
                    if (!BinanceAdapter.IsValidHistoryField(field))
                        return UnsupportedFieldError(field);
                    if (limit < 1)
                        return ShortError("Invalid limit (expected 1)");
                    if (limit > 1)
                        return ShortError("use CRYPTORTD_HISTORY UDF for limit > 1");
                    num = 1;
                }
                else if (IsCandleOrigin(origin))
                {
                    string arg2 = Upper(topicInfo, 2);
                    string arg3 = Upper(topicInfo, 3);
                    int a, b;
                    bool aInt = TryParseStrictInt(arg2, out a);
                    bool bInt = TryParseStrictInt(arg3, out b);
                    if (aInt)
                    {
                        if (a < 0 || a > 14)
                            return ShortError("Invalid interval (expected 0..14)");
                        num = a;
                        field = arg3;
                    }
                    else if (bInt)
                    {
                        if (b < 0 || b > 14)
                            return ShortError("Invalid interval (expected 0..14)");
                        num = b;
                        field = arg2;
                    }
                    else
                    {
                        return ShortError("Invalid interval (expected 0..14)");
                    }
                    if (!BinanceAdapter.IsValidCandleField(field))
                        return UnsupportedFieldError(field);
                }
                else if (IsDepthOrigin(origin))
                {
                    field = Upper(topicInfo, 2);
                    string rawDepth = Upper(topicInfo, 3);
                    int parsedDepth;
                    if (!TryParseStrictInt(rawDepth, out parsedDepth) || parsedDepth < 0 || parsedDepth > 9)
                        return ShortError("Invalid depth (expected 0..9)");
                    if (!BinanceAdapter.IsValidDepthField(field))
                        return UnsupportedFieldError(field);
                    num = parsedDepth;
                }
                else
                {
                    field = Upper(topicInfo, 2);
                    if (coinbase)
                    {
                        field = CoinbaseAdapter.NormalizeField(field);
                        if (!CoinbaseAdapter.IsValidField(field))
                            return UnsupportedFieldError(field);
                    }
                    else if (futures)
                    {
                        if (!BinanceFuturesAdapter.IsValidField(origin, field))
                            return UnsupportedFieldError(field);
                    }
                    else
                    {
                        if (!BinanceAdapter.IsValidField(origin, field))
                            return UnsupportedFieldError(field);
                    }
                }

                if (coinbase)
                {
                    string canonical = CoinbaseAdapter.COINBASE;
                    field = CoinbaseAdapter.NormalizeField(field);
                    TrackTopic(topic, new SubscriptionRoute(canonical, instrument, field, -1, false));
                    lock (_subMgr)
                    {
                        _subMgr.Subscribe(topic.TopicId, canonical, string.Empty, instrument, field);
                    }
                    try
                    {
                        return _coinbaseAdapter.Subscribe(canonical, instrument, field);
                    }
                    catch (Exception ex)
                    {
                        RtdLog.For("Rtd").Error(ex, "Coinbase subscribe failed instrument={0} field={1}", instrument, field);
                        ReleaseTopic(topic.TopicId);
                        return ShortError("subscribe failed");
                    }
                }

                if (futures)
                {
                    bool hasNum = IsDepthOrigin(origin) || IsCandleOrigin(origin);
                    TrackTopic(topic, new SubscriptionRoute(origin, instrument, field, num, hasNum));
                    lock (_subMgr)
                    {
                        if (hasNum)
                            _subMgr.Subscribe(topic.TopicId, origin, string.Empty, instrument, field, num);
                        else
                            _subMgr.Subscribe(topic.TopicId, origin, string.Empty, instrument, field);
                    }
                    try
                    {
                        return _futuresAdapter.Subscribe(origin, instrument, field, hasNum ? num : -1);
                    }
                    catch (Exception ex)
                    {
                        RtdLog.For("Rtd").Error(ex, "Futures subscribe failed origin={0} instrument={1} field={2}", origin, instrument, field);
                        ReleaseTopic(topic.TopicId);
                        return ShortError("subscribe failed");
                    }
                }

                // Binance spot / legacy
                {
                    bool hasNum = IsDepthOrigin(origin) || IsCandleOrigin(origin);
                    if (origin == BinanceAdapter.BINANCE_HISTORY) hasNum = true;
                    TrackTopic(topic, new SubscriptionRoute(origin, instrument, field, num, hasNum));
                    lock (_subMgr)
                    {
                        if (hasNum)
                            _subMgr.Subscribe(topic.TopicId, origin, string.Empty, instrument, field, num);
                        else
                            _subMgr.Subscribe(topic.TopicId, origin, string.Empty, instrument, field);
                    }
                    try
                    {
                        return _binanceAdapter.Subscribe(origin, instrument, field, num);
                    }
                    catch (Exception ex)
                    {
                        RtdLog.For("Rtd").Error(ex, "Binance subscribe failed origin={0} instrument={1} field={2}", origin, instrument, field);
                        ReleaseTopic(topic.TopicId);
                        return ShortError("subscribe failed");
                    }
                }
            }
            catch (Exception ex)
            {
                RtdLog.For("Rtd").Error(ex, "ConnectDataCore failed topic={0} args=[{1}]",
                    topic != null ? topic.TopicId : -1, RtdLog.DescribeArgs(topicInfo));
                return ShortError("internal error");
            }
        }

        protected override void DisconnectData(ExcelRtdServer.Topic topic)
        {
            if (topic == null) return;
            int topicId = topic.TopicId;
            ReleaseTopic(topicId);
            RtdLog.For("Rtd").Info("DisconnectData topic={0}", topicId);
        }

        private bool ConflationAllowsFlush()
        {
            int conflateMs = _conflateMs;
            if (conflateMs <= 0) return true;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long last = _lastFlushTimestamp;
            if (last != 0)
            {
                long elapsedMs = (now - last) * 1000L / System.Diagnostics.Stopwatch.Frequency;
                if (elapsedMs < conflateMs) return false;
            }
            _lastFlushTimestamp = now;
            return true;
        }

        private void TimerElapsed(object state)
        {
            if (_stopping) return;
            if (Interlocked.CompareExchange(ref _timerBusy, 1, 0) != 0)
                return;
            try
            {
                if (_stopping) return;
                List<UpdatedValue> updates = null;
                lock (_subMgr)
                {
                    // CLOCK is refreshed at ~1 Hz even when there are no market
                    // streams/dirty values (isolated =RTD("crypto",,"CLOCK")).
                    bool clockDue = false;
                    DateTime utcNow = DateTime.UtcNow;
                    if (_subMgr.HasPath(CLOCK))
                    {
                        int intervalMs = ClockRefreshMs > 0 ? ClockRefreshMs : 1000;
                        if (_lastClockUpdateUtc == DateTime.MinValue ||
                            (utcNow - _lastClockUpdateUtc).TotalMilliseconds >= intervalMs)
                            clockDue = true;
                    }
                    if (!clockDue && !_subMgr.IsDirty) return;

                    // Conflation: updates arriving faster than conflateMs stay coalesced in
                    // SubscriptionManager (latest value per path) and are published in one batch
                    // per window, capping Excel recalculations without losing the final value.
                    if (!ConflationAllowsFlush()) return;

                    if (clockDue)
                    {
                        _subMgr.Set(CLOCK, DateTime.Now);
                        _lastClockUpdateUtc = utcNow;
                    }
                    if (!_subMgr.IsDirty) return;
                    updates = _subMgr.GetUpdatedValues();
                }
                if (updates == null || updates.Count == 0) return;

                foreach (var info in updates)
                {
                    if (_stopping) break;
                    try
                    {
                        ExcelRtdServer.Topic topic = null;
                        lock (_topicsLock)
                        {
                            if (_stopping) break;
                            _topics.TryGetValue(info.TopicId, out topic);
                        }
                        if (topic != null)
                        {
                            object value = info.Value;
                            if (value is Array)
                                value = value.ToString();
                            topic.UpdateValue(value);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (LogThrottle.Allow("timer-update-error", 60000))
                            RtdLog.For("Timer").Error(ex, "UpdateValue failed topic={0} value={1}",
                                info.TopicId, RtdLog.DescribeValue(info.Value));
                    }
                }
            }
            catch (Exception ex)
            {
                // keep timer alive
                RtdLog.For("Timer").Error(ex, "TimerElapsed failed");
            }
            finally
            {
                Interlocked.Exchange(ref _timerBusy, 0);
            }
        }
    }

    sealed class SubscriptionRoute
    {
        public string Origin { get; private set; }
        public string Instrument { get; private set; }
        public string Field { get; private set; }
        public int Num { get; private set; }
        public bool HasNum { get; private set; }
        public bool IsClock { get; private set; }

        public SubscriptionRoute(string origin, string instrument, string field, int num, bool hasNum)
        {
            Origin = origin;
            Instrument = instrument;
            Field = field;
            Num = num;
            HasNum = hasNum;
            IsClock = false;
        }

        private SubscriptionRoute() { IsClock = true; }

        public static SubscriptionRoute ForClock()
        {
            return new SubscriptionRoute();
        }
    }

    struct UpdatedValue
    {
        public int TopicId { get; private set; }
        public object Value { get; private set; }

        public UpdatedValue(int topicId, object value) : this()
        {
            TopicId = topicId;
            Value = ConvertValue(value);
        }

        private static object ConvertValue(object value)
        {
            if (value == null) return null;
            var jvalue = value as JValue;
            object raw = jvalue != null ? jvalue.Value : value;
            if (raw == null) return null;

            var s = raw as string;
            if (s != null)
            {
                decimal dec;
                if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out dec))
                    return dec;
                DateTime dt;
                if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt))
                    return dt;
                return s;
            }
            if (raw is decimal || raw is double || raw is float || raw is int || raw is long || raw is short || raw is byte || raw is uint || raw is ulong)
            {
                try { return Convert.ToDecimal(raw, CultureInfo.InvariantCulture); }
                catch { return raw; }
            }
            return raw;
        }
    }

    class SubscriptionManager
    {
        public static readonly string UninitializedValue = "<?>";
        public static readonly string UnsupportedField = "<!>";

        readonly Dictionary<string, List<SubInfo>> _subByPath;
        readonly Dictionary<int, SubInfo> _subByTopicId;

        public SubscriptionManager()
        {
            _subByPath = new Dictionary<string, List<SubInfo>>();
            _subByTopicId = new Dictionary<int, SubInfo>();
        }

        public bool IsDirty { get; private set; }

        public bool HasPath(string path)
        {
            List<SubInfo> list;
            return !string.IsNullOrEmpty(path) && _subByPath.TryGetValue(path, out list) && list.Count > 0;
        }

        private void AddSub(SubInfo subInfo)
        {
            SubInfo old;
            if (_subByTopicId.TryGetValue(subInfo.TopicId, out old))
            {
                RemoveFromPath(old);
            }
            _subByTopicId[subInfo.TopicId] = subInfo;
            List<SubInfo> list;
            if (!_subByPath.TryGetValue(subInfo.Path, out list))
            {
                list = new List<SubInfo>();
                _subByPath[subInfo.Path] = list;
            }
            list.Add(subInfo);
        }

        private void RemoveFromPath(SubInfo subInfo)
        {
            List<SubInfo> list;
            if (_subByPath.TryGetValue(subInfo.Path, out list))
            {
                list.Remove(subInfo);
                if (list.Count == 0)
                    _subByPath.Remove(subInfo.Path);
            }
        }

        public void Clear()
        {
            _subByPath.Clear();
            _subByTopicId.Clear();
            IsDirty = false;
        }

        public void Subscribe(int topicId, string origin)
        {
            var subInfo = new SubInfo(topicId, origin);
            AddSub(subInfo);
        }

        public void Subscribe(int topicId, string origin, string vendor, string instrument, string field)
        {
            var subInfo = new SubInfo(topicId, FormatPath(origin, vendor, instrument, field));
            AddSub(subInfo);
        }

        public void Subscribe(int topicId, string origin, string vendor, string instrument, string field, int depth)
        {
            var subInfo = new SubInfo(topicId, FormatPath(origin, vendor, instrument, field, depth));
            AddSub(subInfo);
        }

        public void Unsubscribe(int topicId)
        {
            SubInfo subInfo;
            if (_subByTopicId.TryGetValue(topicId, out subInfo))
            {
                _subByTopicId.Remove(topicId);
                RemoveFromPath(subInfo);
            }
        }

        public List<UpdatedValue> GetUpdatedValues()
        {
            var updated = new List<UpdatedValue>(_subByTopicId.Count);
            foreach (var subInfo in _subByTopicId.Values)
            {
                if (subInfo.IsDirty)
                {
                    updated.Add(new UpdatedValue(subInfo.TopicId, subInfo.Value));
                    subInfo.IsDirty = false;
                }
            }
            IsDirty = false;
            return updated;
        }

        public void Set(string path, object value)
        {
            List<SubInfo> list;
            if (_subByPath.TryGetValue(path, out list))
            {
                foreach (var subInfo in list)
                {
                    if (!object.Equals(value, subInfo.Value))
                    {
                        subInfo.Value = value;
                        IsDirty = true;
                        if (!subInfo.ReceivedValue && IsRealValue(value))
                        {
                            subInfo.ReceivedValue = true;
                            RtdLog.For("Subscription").Info("First value path={0} value={1}",
                                subInfo.Path, RtdLog.DescribeValue(value));
                        }
                    }
                }
            }
        }

        private static bool IsRealValue(object value)
        {
            if (value == null) return false;
            var s = value as string;
            if (s == null) return true;
            if (s.Length == 0 || s == UninitializedValue || s == UnsupportedField) return false;
            if (s.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static string Clean(string component)
        {
            if (component == null) return string.Empty;
            return component.ToUpperInvariant().Replace('/', '_');
        }

        public static string FormatPath(string origin, string vendor, string instrument, string field)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}/{1}/{2}/{3}",
                Clean(origin), Clean(vendor), Clean(instrument), Clean(field));
        }

        public static string FormatPath(string origin, string vendor, string instrument, string field, int num)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}/{1}/{2}/{3}/{4}",
                Clean(origin), Clean(vendor), Clean(instrument), Clean(field), num);
        }

        class SubInfo
        {
            public int TopicId { get; private set; }
            public string Path { get; private set; }
            private object _value;

            public object Value
            {
                get { return _value; }
                set
                {
                    _value = value;
                    IsDirty = true;
                }
            }

            public bool IsDirty { get; set; }
            public bool ReceivedValue { get; set; }

            public SubInfo(int topicId, string path)
            {
                TopicId = topicId;
                Path = path;
                Value = UninitializedValue;
                IsDirty = false;
            }
        }
    }
}
