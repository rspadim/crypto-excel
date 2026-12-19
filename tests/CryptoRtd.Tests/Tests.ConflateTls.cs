using System;
using System.Collections;
using System.Net;
using System.Net.Security;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using CryptoRtdXll;
using ExcelDna.Integration;
using ExcelDna.Integration.Rtd;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static void TestConflationAndTlsPolicy()
        {
            Console.WriteLine("=== RTD conflation (coalesced latest value) + allowInvalidTls config ===");
            string cfgPath = System.IO.Path.Combine(NewTempDir("cfg-conflate-tls"), "config.json");
            WriteConfig(cfgPath, "{\"conflateMs\":400,\"allowInvalidTls\":true}");
            SetAdapterConfig(cfgPath);
            var cfg = CryptoConfig.Current;
            Check("config conflateMs/allowInvalidTls parsed",
                cfg.ConflateMs == 400 && cfg.AllowInvalidTls && cfg.Warnings.Count == 0,
                "conflate=" + cfg.ConflateMs + " tls=" + cfg.AllowInvalidTls + " warnings=" + string.Join("|", cfg.Warnings));

            // TLS callback is only bypassed while enabled and restores the previous handler.
            var priorCallback = ServicePointManager.ServerCertificateValidationCallback;
            RemoteCertificateValidationCallback sentinel = (s, c, ch, e) => false;
            try
            {
                ServicePointManager.ServerCertificateValidationCallback = sentinel;
                TlsPolicy.Apply(true);
                var active = ServicePointManager.ServerCertificateValidationCallback;
                Check("TlsPolicy true installs accepting callback",
                    active != null && !ReferenceEquals(active, sentinel) &&
                    active(null, null, null, SslPolicyErrors.RemoteCertificateNameMismatch));
                TlsPolicy.Apply(false);
                Check("TlsPolicy false restores previous callback",
                    ReferenceEquals(ServicePointManager.ServerCertificateValidationCallback, sentinel));
            }
            finally
            {
                ServicePointManager.ServerCertificateValidationCallback = priorCallback;
            }

            // ServerStart picks up conflateMs/allowInvalidTls from config.
            var server = MakeServer();
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var start = typeof(CryptoRtdXllServer).GetMethod("ServerStart", flags);
            var term = typeof(CryptoRtdXllServer).GetMethod("ServerTerminate", flags);
            object started = start.Invoke(server, null);
            Check("ServerStart succeeds with conflate/TLS config", started is bool && (bool)started);
            Check("ServerStart reads conflateMs", (int)Field(server, "_conflateMs") == 400,
                "conflate=" + Field(server, "_conflateMs"));
            Check("ServerStart resets flush window", (long)Field(server, "_lastFlushTimestamp") == 0);
            Check("ServerStart applies allowInvalidTls", TlsPolicy.AcceptsInvalidCertificates);
            try { term.Invoke(server, null); } catch { }

            // Deterministic timer conflation test: immediate first flush, then no publish
            // inside the window (latest value coalesced) and one publish when window elapses.
            var bare = MakeServer();
            typeof(CryptoRtdXllServer).GetField("_conflateMs", flags).SetValue(bare, 400);
            var mgr = (SubscriptionManager)Field(bare, "_subMgr");
            var topics = (IDictionary)Field(bare, "_topics");
            var topic = (ExcelRtdServer.Topic)MakeTopic(bare, 777);
            topics[777] = topic;
            mgr.Subscribe(777, "TEST/PATH");
            var timer = typeof(CryptoRtdXllServer).GetMethod("TimerElapsed", flags);

            mgr.Set("TEST/PATH", 1.0);
            timer.Invoke(bare, new object[] { null });
            Check("conflation first value published immediately", topic.Value != null && Convert.ToDouble(topic.Value, System.Globalization.CultureInfo.InvariantCulture) == 1.0, "value=" + topic.Value);

            mgr.Set("TEST/PATH", 2.0);
            mgr.Set("TEST/PATH", 3.0);
            timer.Invoke(bare, new object[] { null });
            Check("conflation coalesces inside window (no immediate republish)",
                topic.Value != null && Convert.ToDouble(topic.Value, System.Globalization.CultureInfo.InvariantCulture) == 1.0 && (bool)Prop(mgr, "IsDirty"),
                "value=" + topic.Value + " dirty=" + Prop(mgr, "IsDirty"));

            Thread.Sleep(450);
            timer.Invoke(bare, new object[] { null });
            Check("conflation publishes only latest value after window",
                topic.Value != null && Convert.ToDouble(topic.Value, System.Globalization.CultureInfo.InvariantCulture) == 3.0 && !(bool)Prop(mgr, "IsDirty"),
                "value=" + topic.Value + " dirty=" + Prop(mgr, "IsDirty"));

            // conflateMs=0 disables the window (every tick publishes).
            typeof(CryptoRtdXllServer).GetField("_conflateMs", flags).SetValue(bare, 0);
            mgr.Set("TEST/PATH", 4.0);
            timer.Invoke(bare, new object[] { null });
            bool got4 = topic.Value != null && Convert.ToDouble(topic.Value, System.Globalization.CultureInfo.InvariantCulture) == 4.0;
            mgr.Set("TEST/PATH", 5.0);
            timer.Invoke(bare, new object[] { null });
            bool got5 = topic.Value != null && Convert.ToDouble(topic.Value, System.Globalization.CultureInfo.InvariantCulture) == 5.0;
            Check("conflateMs=0 disables conflation (immediate publishes)", got4 && got5,
                "got4=" + got4 + " got5=" + got5 + " value=" + topic.Value);

            // CLOCK is also conflated when the window is larger than its ~1 s cadence.
            typeof(CryptoRtdXllServer).GetField("_conflateMs", flags).SetValue(bare, 1000);
            var clockTopic = MakeTopic(bare, 778);
            topics[778] = clockTopic;
            mgr.Subscribe(778, "CLOCK");
            typeof(CryptoRtdXllServer).GetField("_lastClockUpdateUtc", flags).SetValue(bare, DateTime.MinValue);
            timer.Invoke(bare, new object[] { null });
            Check("CLOCK update coalesced inside larger conflate window",
                object.Equals(PathValue(mgr, "CLOCK"), SubscriptionManager.UninitializedValue),
                "clock=" + PathValue(mgr, "CLOCK"));
            Thread.Sleep(1050);
            timer.Invoke(bare, new object[] { null });
            Check("CLOCK update published after conflate window", PathValue(mgr, "CLOCK") is DateTime,
                "clock=" + PathValue(mgr, "CLOCK"));

            // Invalid config values warn and fall back to safe defaults.
            WriteConfig(cfgPath, "{\"conflateMs\":5001,\"allowInvalidTls\":\"true\"}");
            SetAdapterConfig(cfgPath);
            cfg = CryptoConfig.Current;
            Check("invalid conflateMs/allowInvalidTls warn+default",
                cfg.ConflateMs == 500 && !cfg.AllowInvalidTls &&
                cfg.Warnings.Exists(w => w.Contains("conflateMs")) &&
                cfg.Warnings.Exists(w => w.Contains("allowInvalidTls")),
                string.Join("|", cfg.Warnings));

            foreach (string raw in new[] { "-1", "5001", "2.5", "true", "null", "\"500\"" })
            {
                WriteConfig(cfgPath, "{\"conflateMs\":" + raw + "}");
                SetAdapterConfig(cfgPath);
                cfg = CryptoConfig.Current;
                Check("config invalid conflateMs " + raw,
                    cfg.ConflateMs == 500 && cfg.Warnings.Exists(w => w.Contains("conflateMs")),
                    "conflate=" + cfg.ConflateMs + " warnings=" + string.Join("|", cfg.Warnings));
            }
            foreach (string raw in new[] { "\"false\"", "1", "null", "[]" })
            {
                WriteConfig(cfgPath, "{\"allowInvalidTls\":" + raw + "}");
                SetAdapterConfig(cfgPath);
                cfg = CryptoConfig.Current;
                Check("config invalid allowInvalidTls " + raw,
                    !cfg.AllowInvalidTls && cfg.Warnings.Exists(w => w.Contains("allowInvalidTls")),
                    "tls=" + cfg.AllowInvalidTls + " warnings=" + string.Join("|", cfg.Warnings));
            }
            foreach (string good in new[] { "0", "5000" })
            {
                WriteConfig(cfgPath, "{\"conflateMs\":" + good + "}");
                SetAdapterConfig(cfgPath);
                cfg = CryptoConfig.Current;
                Check("config conflateMs boundary " + good,
                    cfg.ConflateMs == Convert.ToInt32(good) && cfg.Warnings.Count == 0,
                    "conflate=" + cfg.ConflateMs + " warnings=" + string.Join("|", cfg.Warnings));
            }
            WriteConfig(cfgPath, "{\"allowInvalidTls\":true}");
            SetAdapterConfig(cfgPath);
            cfg = CryptoConfig.Current;
            Check("config allowInvalidTls true valid", cfg.AllowInvalidTls && cfg.Warnings.Count == 0,
                "tls=" + cfg.AllowInvalidTls + " warnings=" + string.Join("|", cfg.Warnings));

            TlsPolicy.Apply(false);
            Check("TlsPolicy false after tests", !TlsPolicy.AcceptsInvalidCertificates);
        }
    }
}
