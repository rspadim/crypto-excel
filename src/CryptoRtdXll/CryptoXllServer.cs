using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using CryptoRtd;
using ExcelDna.ComInterop;
using ExcelDna.Integration;
using ExcelDna.Integration.Rtd;

namespace CryptoRtdXll
{
    public class AddIn : IExcelAddIn
    {
        public void AutoOpen() { ComServer.DllRegisterServer(); }
        public void AutoClose() { ComServer.DllUnregisterServer(); }
    }

    [ComVisible(true)]
    [ProgId("crypto")]
    public class CryptoRtdXllServer : ExcelRtdServer
    {
        readonly SubscriptionManager _subMgr = new SubscriptionManager();
        readonly Dictionary<int, ExcelRtdServer.Topic> _topics = new Dictionary<int, ExcelRtdServer.Topic>();
        BinanceAdapter _binanceAdapter;
        Timer _timer;

        public const string CLOCK = "CLOCK";

        protected override bool ServerStart()
        {
            _binanceAdapter = new BinanceAdapter(_subMgr);
            _timer = new Timer(TimerElapsed, null, 33, 33);
            return true;
        }

        protected override void ServerTerminate()
        {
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
        }

        protected override object ConnectData(ExcelRtdServer.Topic topic, IList<string> topicInfo, ref bool newValues)
        {
            try
            {
                newValues = true;

                if (topicInfo == null || topicInfo.Count == 0)
                    return "ERROR: missing topic";

                string origin = (topicInfo[0] ?? string.Empty).ToString().ToUpperInvariant();

                if (topicInfo.Count == 1)
                {
                    if (origin == CLOCK)
                    {
                        lock (_subMgr) { _subMgr.Subscribe(topic.TopicId, CLOCK); }
                        _topics[topic.TopicId] = topic;
                        return SubscriptionManager.UninitializedValue;
                    }
                    return "Unsupported origin: " + origin;
                }

                if (topicInfo.Count < 3)
                    return "ERROR: Expected: origin, instrument, field[, depth]";

                string instrument = (topicInfo[1] ?? string.Empty).ToString().ToUpperInvariant();
                string field = (topicInfo[2] ?? string.Empty).ToString().ToUpperInvariant();
                int depth = -1;
                if (topicInfo.Count > 3 && !Int32.TryParse(topicInfo[3], out depth))
                    depth = -1;

                // README syntax for BINANCE_CANDLE is (origin, instrument, interval, field),
                // while depth-style topics are (origin, instrument, field, num).
                // Accept both by swapping when the 3rd argument is the numeric interval.
                if (origin == BinanceAdapter.BINANCE_CANDLE && topicInfo.Count > 3)
                {
                    int interval;
                    if (Int32.TryParse(topicInfo[2], out interval))
                    {
                        field = (topicInfo[3] ?? string.Empty).ToString().ToUpperInvariant();
                        depth = interval;
                    }
                }

                switch (origin)
                {
                    case CLOCK:
                        lock (_subMgr) { _subMgr.Subscribe(topic.TopicId, CLOCK); }
                        _topics[topic.TopicId] = topic;
                        return SubscriptionManager.UninitializedValue;

                    case BinanceAdapter.BINANCE:
                    case BinanceAdapter.BINANCE_24H:
                    case BinanceAdapter.BINANCE_DEPTH:
                    case BinanceAdapter.BINANCE_CANDLE:
                    case BinanceAdapter.BINANCE_TRADE:
                    case BinanceAdapter.BINANCE_HISTORY:
                        lock (_subMgr)
                        {
                            if (depth < 0)
                                _subMgr.Subscribe(topic.TopicId, origin, string.Empty, instrument, field);
                            else
                                _subMgr.Subscribe(topic.TopicId, origin, string.Empty, instrument, field, depth);
                        }
                        _topics[topic.TopicId] = topic;
                        return _binanceAdapter.Subscribe(origin, instrument, field, depth);

                    default:
                        return "ERROR: Unsupported origin: " + origin;
                }
            }
            catch (Exception ex)
            {
                return "ERROR: " + ex.Message;
            }
        }

        protected override void DisconnectData(ExcelRtdServer.Topic topic)
        {
            lock (_subMgr)
            {
                _subMgr.Unsubscribe(topic.TopicId);
            }
            _topics.Remove(topic.TopicId);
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
                    ExcelRtdServer.Topic topic;
                    if (_topics.TryGetValue(info.TopicId, out topic))
                    {
                        object value = info.Value;
                        if (value is Array)
                            value = value.ToString();
                        topic.UpdateValue(value);
                    }
                }
            }
            catch
            {
                // keep timer alive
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

        readonly Dictionary<string, SubInfo> _subByPath;
        readonly Dictionary<int, SubInfo> _subByTopicId;

        public SubscriptionManager()
        {
            _subByPath = new Dictionary<string, SubInfo>();
            _subByTopicId = new Dictionary<int, SubInfo>();
        }

        public bool IsDirty { get; private set; }

        public void Subscribe(int topicId, string origin)
        {
            var subInfo = new SubInfo(topicId, origin);
            _subByTopicId[topicId] = subInfo;
            _subByPath[subInfo.Path] = subInfo;
        }

        public void Subscribe(int topicId, string origin, string vendor, string instrument, string field)
        {
            var subInfo = new SubInfo(topicId, FormatPath(origin, vendor, instrument, field));
            _subByTopicId[topicId] = subInfo;
            _subByPath[subInfo.Path] = subInfo;
        }

        public void Subscribe(int topicId, string origin, string vendor, string instrument, string field, int depth)
        {
            var subInfo = new SubInfo(topicId, FormatPath(origin, vendor, instrument, field, depth));
            _subByTopicId[topicId] = subInfo;
            _subByPath[subInfo.Path] = subInfo;
        }

        public void Unsubscribe(int topicId)
        {
            SubInfo subInfo;
            if (_subByTopicId.TryGetValue(topicId, out subInfo))
            {
                _subByTopicId.Remove(topicId);
                _subByPath.Remove(subInfo.Path);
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
            SubInfo subInfo;
            if (_subByPath.TryGetValue(path, out subInfo))
            {
                if (value != subInfo.Value)
                {
                    subInfo.Value = value;
                    IsDirty = true;
                }
            }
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
