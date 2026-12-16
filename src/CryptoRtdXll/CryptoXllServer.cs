using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using CryptoRtd;
using ExcelDna.ComInterop;
using ExcelDna.Integration;
using ExcelDna.Integration.Rtd;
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
        }
    }

    [ComVisible(true)]
    [ProgId("crypto")]
    [Guid("0C4B8374-4DDF-3328-BE1B-77A613C4464A")]
    public class CryptoRtdXllServer : ExcelRtdServer
    {
        readonly SubscriptionManager _subMgr = new SubscriptionManager();
        readonly Dictionary<int, ExcelRtdServer.Topic> _topics = new Dictionary<int, ExcelRtdServer.Topic>();
        readonly object _topicsLock = new object();
        BinanceAdapter _binanceAdapter;
        BinanceFuturesAdapter _futuresAdapter;
        CoinbaseAdapter _coinbaseAdapter;
        Timer _timer;

        public const string CLOCK = "CLOCK";

        protected override bool ServerStart()
        {
            ILogger log = RtdLog.For("Server");
            log.Info("ServerStart begin");
            try
            {
                _binanceAdapter = new BinanceAdapter(_subMgr);
                _futuresAdapter = new BinanceFuturesAdapter(_subMgr);
                _coinbaseAdapter = new CoinbaseAdapter(_subMgr);
                _coinbaseAdapter.Start();
                _timer = new Timer(TimerElapsed, null, 33, 33);
                log.Info("ServerStart complete");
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
            if (_timer != null)
            {
                _timer.Dispose();
                _timer = null;
            }
            if (_binanceAdapter != null)
            {
                try { _binanceAdapter.UnsubscribeAllStreams(); } catch { }
                _binanceAdapter = null;
            }
            if (_futuresAdapter != null)
            {
                try { _futuresAdapter.Stop(); } catch { }
                _futuresAdapter = null;
            }
            if (_coinbaseAdapter != null)
            {
                try { _coinbaseAdapter.Stop(); } catch { }
                _coinbaseAdapter = null;
            }
            log.Info("ServerTerminate complete");
        }

        private static string Upper(IList<string> topicInfo, int index)
        {
            if (index < 0 || index >= topicInfo.Count) return string.Empty;
            return (topicInfo[index] ?? string.Empty).ToString().ToUpperInvariant();
        }

        private static bool IsSpotCandle(string origin)
        {
            return origin == BinanceAdapter.BINANCE_CANDLE;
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

        private void TrackTopic(ExcelRtdServer.Topic topic)
        {
            lock (_topicsLock)
            {
                _topics[topic.TopicId] = topic;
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
                    log.Warn("ConnectData topic={0} args=[{1}] -> {2} newValues={3}",
                        topicId, argsText, RtdLog.DescribeValue(result), newValues);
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
                return "ERROR: " + ex.Message;
            }
        }

        private object ConnectDataCore(ExcelRtdServer.Topic topic, IList<string> topicInfo, ref bool newValues)
        {
            try
            {
                newValues = true;

                if (topicInfo == null || topicInfo.Count == 0)
                    return "ERROR: missing topic";

                string origin = Upper(topicInfo, 0);

                if (origin == "BINANCE_FUTURES_USDM") origin = BinanceFuturesAdapter.BINANCE_FUTURES;
                if (origin == "BINANCE_FUTURES_COINM") origin = BinanceFuturesAdapter.BINANCE_FUTURES_COIN;

                if (origin == CLOCK)
                {
                    lock (_subMgr) { _subMgr.Subscribe(topic.TopicId, CLOCK); }
                    TrackTopic(topic);
                    return DateTime.Now;
                }

                if (topicInfo.Count < 2)
                    return "ERROR: Expected: origin, instrument, field[, depth]";

                // BINANCE_HISTORY accepts:
                //   (origin, instrument)
                //   (origin, instrument, limit)
                //   (origin, instrument, field)
                //   (origin, instrument, field, limit)
                if (origin == BinanceAdapter.BINANCE_HISTORY)
                {
                    string histInstrument = Upper(topicInfo, 1);
                    string histField = RtdFields.PRICE;
                    int limit = 100;
                    if (topicInfo.Count > 2)
                    {
                        int parsed;
                        if (Int32.TryParse(topicInfo[2], out parsed))
                        {
                            limit = parsed;
                        }
                        else
                        {
                            string f = Upper(topicInfo, 2);
                            if (!string.IsNullOrEmpty(f)) histField = f;
                            if (topicInfo.Count > 3 && Int32.TryParse(topicInfo[3], out parsed))
                                limit = parsed;
                        }
                    }
                    if (limit <= 0) limit = 100;
                    if (limit > 500) limit = 500;

                    lock (_subMgr)
                    {
                        _subMgr.Subscribe(topic.TopicId, origin, string.Empty, histInstrument, histField, limit);
                    }
                    TrackTopic(topic);
                    return _binanceAdapter.Subscribe(origin, histInstrument, histField, limit);
                }

                if (topicInfo.Count < 3)
                    return "ERROR: Expected: origin, instrument, field[, depth]";

                string instrument = Upper(topicInfo, 1);
                string field = Upper(topicInfo, 2);
                int depth = -1;
                if (topicInfo.Count > 3 && !Int32.TryParse(topicInfo[3], out depth))
                    depth = -1;

                // README syntax for BINANCE_CANDLE is (origin, instrument, interval, field),
                // while depth-style topics are (origin, instrument, field, num).
                // Accept both by swapping when the 3rd argument is the numeric interval.
                if (IsCandleOrigin(origin) && topicInfo.Count > 3)
                {
                    int interval;
                    if (Int32.TryParse(topicInfo[2], out interval))
                    {
                        field = Upper(topicInfo, 3);
                        depth = interval;
                    }
                }

                if (IsCandleOrigin(origin) && depth < 0)
                    depth = 0;
                if (IsDepthOrigin(origin) && depth < 0)
                    depth = 0;

                if (origin == CoinbaseAdapter.COINBASE || origin == CoinbaseAdapter.GDAX)
                {
                    string canonical = CoinbaseAdapter.COINBASE;
                    field = CoinbaseAdapter.NormalizeField(field);
                    lock (_subMgr)
                    {
                        _subMgr.Subscribe(topic.TopicId, canonical, string.Empty, instrument, field);
                    }
                    TrackTopic(topic);
                    return _coinbaseAdapter.Subscribe(canonical, instrument, field);
                }

                if (BinanceFuturesAdapter.IsFuturesOrigin(origin))
                {
                    lock (_subMgr)
                    {
                        if (depth < 0)
                            _subMgr.Subscribe(topic.TopicId, origin, string.Empty, instrument, field);
                        else
                            _subMgr.Subscribe(topic.TopicId, origin, string.Empty, instrument, field, depth);
                    }
                    TrackTopic(topic);
                    return _futuresAdapter.Subscribe(origin, instrument, field, depth);
                }

                if (IsSpotOrigin(origin))
                {
                    if (origin == BinanceAdapter.BINANCE && field == RtdFields.DRIFT)
                    {
                        lock (_subMgr)
                        {
                            _subMgr.Subscribe(topic.TopicId, origin, string.Empty, instrument, field);
                        }
                        TrackTopic(topic);
                        return _binanceAdapter.Subscribe(origin, instrument, field, depth);
                    }

                    lock (_subMgr)
                    {
                        if (depth < 0)
                            _subMgr.Subscribe(topic.TopicId, origin, string.Empty, instrument, field);
                        else
                            _subMgr.Subscribe(topic.TopicId, origin, string.Empty, instrument, field, depth);
                    }
                    TrackTopic(topic);
                    return _binanceAdapter.Subscribe(origin, instrument, field, depth);
                }

                return "ERROR: Unsupported origin: " + origin;
            }
            catch (Exception ex)
            {
                RtdLog.For("Rtd").Error(ex, "ConnectDataCore failed topic={0} args=[{1}]",
                    topic != null ? topic.TopicId : -1, RtdLog.DescribeArgs(topicInfo));
                return "ERROR: " + ex.Message;
            }
        }

        protected override void DisconnectData(ExcelRtdServer.Topic topic)
        {
            if (topic == null) return;
            lock (_subMgr)
            {
                _subMgr.Unsubscribe(topic.TopicId);
            }
            lock (_topicsLock)
            {
                _topics.Remove(topic.TopicId);
            }
            RtdLog.For("Rtd").Info("DisconnectData topic={0}", topic.TopicId);
        }

        private void TimerElapsed(object state)
        {
            try
            {
                bool dirty;
                lock (_subMgr)
                {
                    dirty = _subMgr.IsDirty;
                }
                if (!dirty) return;

                List<UpdatedValue> updates;
                lock (_subMgr)
                {
                    _subMgr.Set(CLOCK, DateTime.Now);
                    updates = _subMgr.GetUpdatedValues();
                }

                foreach (var info in updates)
                {
                    try
                    {
                        ExcelRtdServer.Topic topic = null;
                        lock (_topicsLock)
                        {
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
        }
    }

    struct UpdatedValue
    {
        public int TopicId { get; private set; }
        public object Value { get; private set; }

        public UpdatedValue(int topicId, object value) : this()
        {
            TopicId = topicId;

            if (value is string || value is Newtonsoft.Json.Linq.JValue)
            {
                decimal dec;
                if (Decimal.TryParse(value.ToString(), out dec))
                    Value = dec;
                else
                    Value = value;

                if (dec > 1500_000_000_000 && dec < 1600_000_000_000)
                    Value = DateTimeOffset
                        .FromUnixTimeMilliseconds(Decimal.ToInt64(dec))
                        .DateTime
                        .ToLocalTime();
            }
            else
            {
                Value = value;
            }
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

        private void AddSub(SubInfo subInfo)
        {
            _subByTopicId[subInfo.TopicId] = subInfo;
            List<SubInfo> list;
            if (!_subByPath.TryGetValue(subInfo.Path, out list))
            {
                list = new List<SubInfo>();
                _subByPath[subInfo.Path] = list;
            }
            list.Add(subInfo);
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
                List<SubInfo> list;
                if (_subByPath.TryGetValue(subInfo.Path, out list))
                {
                    list.Remove(subInfo);
                    if (list.Count == 0)
                        _subByPath.Remove(subInfo.Path);
                }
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
                    if (value != subInfo.Value)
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
            return s.Length > 0 && s != UninitializedValue && s != UnsupportedField;
        }

        public static string FormatPath(string origin, string vendor, string instrument, string field)
        {
            return string.Format("{0}/{1}/{2}/{3}",
                origin.ToUpperInvariant(),
                vendor.ToUpperInvariant(),
                instrument.ToUpperInvariant(),
                field.ToUpperInvariant());
        }

        public static string FormatPath(string origin, string vendor, string instrument, string field, int num)
        {
            return string.Format("{0}/{1}/{2}/{3}/{4}",
                origin.ToUpperInvariant(),
                vendor.ToUpperInvariant(),
                instrument.ToUpperInvariant(),
                field.ToUpperInvariant(),
                num);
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
