using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CryptoRtdXll;
using Newtonsoft.Json.Linq;
using NLog;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static string ConfigJson(string logDir, string level = "Info", JObject levels = null,
            string nlogConfig = null, int? refreshSec = null, string apiKey = "", string secret = "")
        {
            var root = new JObject();
            var log = new JObject();
            log["level"] = level;
            if (levels != null) log["levels"] = levels;
            if (!string.IsNullOrEmpty(logDir)) log["directory"] = logDir;
            if (nlogConfig != null) log["nlogConfig"] = nlogConfig;
            root["log"] = log;
            root["binance"] = new JObject { ["apiKey"] = apiKey, ["secret"] = secret };
            if (refreshSec.HasValue) root["historyRefreshSec"] = refreshSec.Value;
            return root.ToString();
        }

        static string ReadLog(string dir)
        {
            string path = Path.Combine(dir, "cryptortd.log");
            if (!File.Exists(path)) return "";
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs))
                return sr.ReadToEnd();
        }

        static void TestConfigParsing()
        {
            Console.WriteLine("=== config.json parsing/validation ===");
            string cfgPath = Path.Combine(NewTempDir("cfg-parse"), "config.json");

            // Missing config => defaults, no warnings.
            SetAdapterConfig(cfgPath);
            var cfg = CryptoConfig.Current;
            Check("config absent defaults", !cfg.ConfigFileFound && cfg.LogLevelRaw == "Info" && cfg.LogLevelsRaw.Count == 0 &&
                cfg.HistoryRefreshSec == 10 && cfg.ConflateMs == 500 && cfg.AllowInvalidTls == false &&
                cfg.BinanceApiKey == "" && cfg.BinanceSecret == "" && cfg.Warnings.Count == 0,
                "found=" + cfg.ConfigFileFound + " warnings=" + cfg.Warnings.Count);

            // Valid config with all fields.
            WriteConfig(cfgPath, ConfigJson(@"C:\logs-test", "Debug",
                new JObject { ["Rtd"] = "Trace", ["WebSocket"] = "Warn" },
                @"C:\nlog-test\NLog.config", 7, "key123", "secret456"));
            SetAdapterConfig(cfgPath);
            cfg = CryptoConfig.Current;
            Check("config valid parsed", cfg.ConfigFileFound && cfg.LogLevelRaw == "Debug" &&
                cfg.LogLevelsRaw.Count == 2 && cfg.LogLevelsRaw[0].Key == "CryptoRtd.Rtd" && cfg.LogLevelsRaw[0].Value == "Trace" &&
                cfg.LogDirectoryRaw == @"C:\logs-test" && cfg.NlogConfigRaw == @"C:\nlog-test\NLog.config" &&
                cfg.HistoryRefreshSec == 7 && cfg.BinanceApiKey == "key123" && cfg.BinanceSecret == "secret456" && cfg.Warnings.Count == 0,
                "warnings=" + string.Join("|", cfg.Warnings));

            // Invalid JSON syntax => warning + defaults.
            WriteConfig(cfgPath, "{ not valid json ");
            SetAdapterConfig(cfgPath);
            cfg = CryptoConfig.Current;
            Check("config invalid JSON warning+defaults", cfg.Warnings.Count > 0 && cfg.Warnings[0].Contains("Invalid config.json") &&
                cfg.LogLevelRaw == "Info" && cfg.HistoryRefreshSec == 10, cfg.Warnings.Count > 0 ? cfg.Warnings[0] : "no warning");

            // Root not object => warning + defaults.
            WriteConfig(cfgPath, "[1,2,3]");
            SetAdapterConfig(cfgPath);
            cfg = CryptoConfig.Current;
            Check("config root non-object warning", cfg.Warnings.Count > 0 && cfg.LogLevelRaw == "Info", cfg.Warnings.Count > 0 ? cfg.Warnings[0] : "");

            // Duplicate JSON properties => warning + defaults.
            WriteConfig(cfgPath, "{\"log\":{\"level\":\"Info\",\"level\":\"Debug\"}}");
            SetAdapterConfig(cfgPath);
            cfg = CryptoConfig.Current;
            Check("config duplicate JSON key warning", cfg.Warnings.Count > 0 && cfg.LogLevelRaw == "Info", cfg.Warnings.Count > 0 ? cfg.Warnings[0] : "");

            // Duplicate JSON properties differing only by case at any level => warning + defaults.
            string[] caseDuplicates =
            {
                "{\"log\":{\"level\":\"Debug\",\"directory\":\"logs-a\"},\"LOG\":{\"level\":\"Warn\"}}",
                "{\"log\":{\"level\":\"Debug\",\"LEVEL\":\"Error\"},\"historyRefreshSec\":7}",
                "{\"log\":{\"level\":\"Debug\"},\"binance\":{\"apiKey\":\"k1\",\"APIKEY\":\"k2\",\"secret\":\"s1\"}}"
            };
            foreach (string dup in caseDuplicates)
            {
                WriteConfig(cfgPath, dup);
                SetAdapterConfig(cfgPath);
                cfg = CryptoConfig.Current;
                string dupWarns = string.Join("|", cfg.Warnings);
                Check("config case-insensitive duplicate key warning+defaults " + dup.Length,
                    cfg.ConfigFileFound && cfg.Warnings.Any(w => w.Contains("Duplicate key") && w.Contains("case-insensitive duplicate")) &&
                    cfg.LogLevelRaw == "Info" && cfg.LogLevelsRaw.Count == 0 && cfg.HistoryRefreshSec == 10 &&
                    cfg.BinanceApiKey == "" && cfg.BinanceSecret == "" && cfg.LogDirectoryRaw == null,
                    dupWarns + " level=" + cfg.LogLevelRaw + " refresh=" + cfg.HistoryRefreshSec + " key=" + cfg.BinanceApiKey);
            }

            // Wrong types + unknown keys + duplicate override + unknown logger + incomplete credentials.
            var wrong = new JObject();
            wrong["unknownTop"] = true;
            wrong["log"] = new JObject
            {
                ["level"] = 5,
                ["levels"] = new JArray("Rtd"),
                ["directory"] = 42,
                ["nlogConfig"] = false,
                ["other"] = "x"
            };
            wrong["binance"] = new JObject { ["apiKey"] = "only-key", ["secret"] = 99 };
            wrong["historyRefreshSec"] = "ten";
            WriteConfig(cfgPath, wrong.ToString());
            SetAdapterConfig(cfgPath);
            cfg = CryptoConfig.Current;
            string warns = string.Join("|", cfg.Warnings);
            Check("config wrong types warnings/defaults", cfg.LogLevelRaw == "Info" && cfg.HistoryRefreshSec == 10 &&
                cfg.BinanceApiKey == "" && cfg.BinanceSecret == "" &&
                warns.Contains("Unknown key 'unknownTop'") && warns.Contains("Invalid 'log.level'") &&
                warns.Contains("Invalid 'log.levels'") && warns.Contains("Invalid 'log.directory'") &&
                warns.Contains("Invalid 'log.nlogConfig'") && warns.Contains("Invalid 'historyRefreshSec'"), warns);

            foreach (var badRefresh in new object[] { 0, -1, 3601, 5.5, true, JValue.CreateNull() })
            {
                var obj = new JObject { ["historyRefreshSec"] = JToken.FromObject(badRefresh) };
                WriteConfig(cfgPath, obj.ToString());
                SetAdapterConfig(cfgPath);
                cfg = CryptoConfig.Current;
                Check("config historyRefreshSec invalid " + badRefresh, cfg.HistoryRefreshSec == 10 && cfg.Warnings.Any(w => w.Contains("historyRefreshSec")),
                    "warnings=" + string.Join("|", cfg.Warnings));
            }

            // Levels: duplicate case-insensitive last wins warning, unknown logger warning, wildcard no unknown warning.
            var levels = new JObject
            {
                ["Rtd"] = "Debug",
                ["rtd"] = "Warn",
                ["Foo"] = "Trace",
                ["Rtd*"] = "Off"
            };
            WriteConfig(cfgPath, ConfigJson(@"C:\logs-dummy", "Info", levels, null, 5));
            SetAdapterConfig(cfgPath);
            cfg = CryptoConfig.Current;
            warns = string.Join("|", cfg.Warnings);
            var rtdEntries = cfg.LogLevelsRaw.Where(kv => kv.Key.Equals("CryptoRtd.rtd", StringComparison.OrdinalIgnoreCase)).ToList();
            Check("config levels duplicate case-insensitive last wins", rtdEntries.Count == 1 && rtdEntries[0].Value == "Warn" && warns.Contains("Duplicate logger override"), warns);
            Check("config levels unknown logger warning", warns.Contains("Unknown logger 'Foo'") && !warns.Contains("Unknown logger 'Rtd*'"), warns);

            // Valid JSON but binance apiKey/secret only one => warning, disabled.
            WriteConfig(cfgPath, new JObject { ["binance"] = new JObject { ["apiKey"] = "only" } }.ToString());
            SetAdapterConfig(cfgPath);
            cfg = CryptoConfig.Current;
            Check("config incomplete credentials warning", cfg.BinanceApiKey == "" && cfg.Warnings.Any(w => w.Contains("Incomplete binance credentials")),
                string.Join("|", cfg.Warnings));

            // historyRefreshSec valid bounds.
            foreach (var good in new object[] { 1, 3600, 10 })
            {
                WriteConfig(cfgPath, new JObject { ["historyRefreshSec"] = JToken.FromObject(good) }.ToString());
                SetAdapterConfig(cfgPath);
                cfg = CryptoConfig.Current;
                Check("config historyRefreshSec valid " + good, cfg.HistoryRefreshSec == Convert.ToInt32(good) && cfg.Warnings.Count == 0, "warnings=" + cfg.Warnings.Count);
            }

            // N1: every production logger (including HistoryUdf) is known => no false Unknown logger warning.
            string[] productionLoggers =
            {
                "AddIn", "Startup", "Server", "Rtd", "Subscription", "Timer",
                "Binance", "BinanceFutures", "Coinbase", "HistoryUdf", "WebSocket", "BinanceNet",
                "Config", "Unhandled", "UnobservedTask"
            };
            var known = (System.Collections.Generic.IEnumerable<string>)StaticField(typeof(CryptoConfig), "KnownLoggers");
            var knownSet = new System.Collections.Generic.HashSet<string>(known, StringComparer.OrdinalIgnoreCase);
            var allLevels = new JObject();
            foreach (string logger in productionLoggers) allLevels[logger] = "Debug";
            WriteConfig(cfgPath, ConfigJson(@"C:\logs-dummy", "Info", allLevels, null, 5));
            SetAdapterConfig(cfgPath);
            cfg = CryptoConfig.Current;
            Check("config all production loggers known (HistoryUdf no false warning)",
                productionLoggers.All(knownSet.Contains) && cfg.Warnings.Count == 0 && cfg.LogLevelsRaw.Count == productionLoggers.Length,
                "warnings=" + string.Join("|", cfg.Warnings) + " missing=" +
                string.Join(",", productionLoggers.Where(l => !knownSet.Contains(l))));
            WriteConfig(cfgPath, ConfigJson(@"C:\logs-dummy", "Info", new JObject { ["HistoryUdf"] = "Debug" }));
            SetAdapterConfig(cfgPath);
            cfg = CryptoConfig.Current;
            Check("config HistoryUdf level override no warning",
                cfg.Warnings.Count == 0 && cfg.LogLevelsRaw.Count == 1 &&
                cfg.LogLevelsRaw[0].Key == "CryptoRtd.HistoryUdf" && cfg.LogLevelsRaw[0].Value == "Debug",
                "warnings=" + string.Join("|", cfg.Warnings));
        }

        static void TestRtdLogConfigAndReinit()
        {
            Console.WriteLine("=== RtdLog config.json / overrides / external XML / shutdown+reinit ===");
            string root = NewTempDir("nlog-cfg");

            // 1) Specificity + wildcard: *=Off; Rtd=Trace
            string d1 = Path.Combine(root, "override");
            string c1 = Path.Combine(root, "override.json");
            WriteConfig(c1, ConfigJson(d1, "Info", new JObject { ["*"] = "Off", ["Rtd"] = "Trace" }));
            ApplyRtdLogConfig(c1);
            RtdLog.For("Rtd").Trace("trace-marker");
            RtdLog.For("Other").Info("other-hidden");
            RtdLog.Shutdown();
            string log1 = ReadLog(d1);
            Check("nlog *=Off;Rtd=Trace keeps Rtd", log1.Contains("trace-marker") && !log1.Contains("other-hidden"), log1);

            // 2) Case-insensitive levels
            string d2 = Path.Combine(root, "case");
            string c2 = Path.Combine(root, "case.json");
            WriteConfig(c2, ConfigJson(d2, "Info", new JObject { ["RTD"] = "WARN", ["*"] = "INFO" }));
            ApplyRtdLogConfig(c2);
            RtdLog.For("Rtd").Info("rtd-info-hidden");
            RtdLog.For("Rtd").Warn("rtd-warn-marker");
            RtdLog.Shutdown();
            string log2 = ReadLog(d2);
            Check("nlog levels case-insensitive", log2.Contains("rtd-warn-marker") && !log2.Contains("rtd-info-hidden") && log2.Contains("Log initialized"), log2);

            // 3) Invalid levels entry warning always logged, even with level Off
            string d3 = Path.Combine(root, "invalid-off");
            string c3 = Path.Combine(root, "invalid-off.json");
            WriteConfig(c3, ConfigJson(d3, "Off", new JObject { ["Rtd"] = "NoSuch" }));
            ApplyRtdLogConfig(c3);
            RtdLog.For("Rtd").Error("off-hidden");
            RtdLog.Shutdown();
            string log3 = ReadLog(d3);
            Check("nlog invalid level warning even Off", log3.Contains("CryptoRtd.Config") && log3.Contains("Invalid level 'NoSuch'") && !log3.Contains("off-hidden"), log3);

            // 4) Invalid global level => warning + Info fallback
            string d4 = Path.Combine(root, "invalid-global");
            string c4 = Path.Combine(root, "invalid-global.json");
            WriteConfig(c4, ConfigJson(d4, "banana"));
            ApplyRtdLogConfig(c4);
            RtdLog.For("Rtd").Info("info-fallback-marker");
            RtdLog.Shutdown();
            string log4 = ReadLog(d4);
            Check("nlog invalid global level warning+Info", log4.Contains("Invalid log.level='banana'") && log4.Contains("info-fallback-marker"), log4);

            // 5) External NLog config invalid path syntax (NUL) => warning + built-in fallback
            string d5 = Path.Combine(root, "bad-nlog-path");
            string c5 = Path.Combine(root, "bad-nlog-path.json");
            WriteConfig(c5, ConfigJson(d5, "Info", null, "C:\\bad\u0000path\\NLog.config"));
            ApplyRtdLogConfig(c5);
            RtdLog.For("Rtd").Info("badpath-fallback-marker");
            RtdLog.Shutdown();
            string log5 = ReadLog(d5);
            Check("nlog invalid nlogConfig path warning+fallback", log5.Contains("Invalid log.nlogConfig") && log5.Contains("badpath-fallback-marker"), log5);

            // 6) External missing file
            string d6 = Path.Combine(root, "missing-nlog");
            string c6 = Path.Combine(root, "missing-nlog.json");
            string missingXml = Path.Combine(root, "does-not-exist.xml");
            WriteConfig(c6, ConfigJson(d6, "Info", null, missingXml));
            ApplyRtdLogConfig(c6);
            RtdLog.For("Rtd").Info("missing-fallback-marker");
            RtdLog.Shutdown();
            string log6 = ReadLog(d6);
            Check("nlog missing nlogConfig warning+fallback", log6.Contains("log.nlogConfig not found") && log6.Contains("missing-fallback-marker"), log6);

            // 7) External XML without FileTarget (Console only) => warning + fallback
            string d7 = Path.Combine(root, "no-file-target");
            string c7 = Path.Combine(root, "no-file-target.json");
            string xmlNoFile = Path.Combine(root, "console-only.xml");
            File.WriteAllText(xmlNoFile,
                "<nlog xmlns=\"http://www.nlog-project.org/schemas/NLog.xsd\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                "<targets><target name=\"c\" xsi:type=\"Console\" /></targets>" +
                "<rules><logger name=\"*\" minlevel=\"Trace\" writeTo=\"c\" /></rules></nlog>");
            WriteConfig(c7, ConfigJson(d7, "Info", null, xmlNoFile));
            ApplyRtdLogConfig(c7);
            RtdLog.For("Rtd").Info("nofile-fallback-marker");
            RtdLog.Shutdown();
            string log7 = ReadLog(d7);
            Check("nlog external no FileTarget warning+fallback", log7.Contains("no FileTarget") && log7.Contains("nofile-fallback-marker"), log7);

            // 8) External XML with rules empty => warning + fallback
            string d8 = Path.Combine(root, "empty-rules");
            string c8 = Path.Combine(root, "empty-rules.json");
            string xmlEmpty = Path.Combine(root, "empty-rules.xml");
            File.WriteAllText(xmlEmpty,
                "<nlog xmlns=\"http://www.nlog-project.org/schemas/NLog.xsd\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                "<targets><target name=\"f\" xsi:type=\"File\" fileName=\"${var:logDir}/unused.log\" /></targets><rules></rules></nlog>");
            WriteConfig(c8, ConfigJson(d8, "Info", null, xmlEmpty));
            ApplyRtdLogConfig(c8);
            RtdLog.For("Rtd").Info("emptyrules-fallback-marker");
            RtdLog.Shutdown();
            string log8 = ReadLog(d8);
            Check("nlog external empty rules warning+fallback", log8.Contains("no logging rules/targets") && log8.Contains("emptyrules-fallback-marker"), log8);

            // 9) External XML valid with FileTarget => LogFile reflects custom target, marker there
            string d9 = Path.Combine(root, "external-valid");
            string c9 = Path.Combine(root, "external-valid.json");
            string xmlValid = Path.Combine(root, "valid.xml");
            File.WriteAllText(xmlValid,
                "<nlog xmlns=\"http://www.nlog-project.org/schemas/NLog.xsd\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                "<targets><target name=\"f\" xsi:type=\"File\" fileName=\"${var:logDir}/custom-nlog.log\" layout=\"${level:uppercase=true}|${message}\" /></targets>" +
                "<rules><logger name=\"*\" minlevel=\"Trace\" writeTo=\"f\" /></rules></nlog>");
            WriteConfig(c9, ConfigJson(d9, "Info", null, xmlValid));
            ApplyRtdLogConfig(c9);
            RtdLog.For("Rtd").Info("custom-xml-marker");
            string reflectedLogFile = RtdLog.LogFile;
            RtdLog.Shutdown();
            string customPath = Path.Combine(d9, "custom-nlog.log");
            string customContent = File.Exists(customPath) ? File.ReadAllText(customPath) : "";
            Check("nlog external valid FileTarget LogFile reflected", reflectedLogFile != null &&
                Path.GetFullPath(reflectedLogFile).Equals(Path.GetFullPath(customPath), StringComparison.OrdinalIgnoreCase) &&
                customContent.Contains("custom-xml-marker"), "LogFile=" + reflectedLogFile + " content=" + customContent);

            // 10) Shutdown allows reinit and later logs are not lost.
            string d10 = Path.Combine(root, "reinit");
            string c10 = Path.Combine(root, "reinit.json");
            WriteConfig(c10, ConfigJson(d10, "Info"));
            ApplyRtdLogConfig(c10);
            RtdLog.For("Test").Info("before-shutdown-marker");
            RtdLog.Shutdown();
            RtdLog.For("Test").Info("after-reinit-marker");
            RtdLog.Shutdown();
            string log10 = ReadLog(d10);
            Check("nlog Shutdown+reinit keeps later logs", log10.Contains("before-shutdown-marker") && log10.Contains("after-reinit-marker"), log10);

            // 11) AutoClose logs and shutdown can be followed by re-init logs (F5 mitigation).
            ApplyRtdLogConfig(c10);
            new CryptoRtdXll.AddIn().AutoClose();
            RtdLog.For("AfterAutoClose").Info("after-autoclose-marker");
            RtdLog.Shutdown();
            string log11 = ReadLog(d10);
            Check("nlog AutoClose + later reinit log", log11.Contains("AutoClose (COM registration kept") && log11.Contains("after-autoclose-marker"), log11);

            // 12) HistoryUdf logger override is honored without a false Unknown logger warning.
            string d12 = Path.Combine(root, "history-udf");
            string c12 = Path.Combine(root, "history-udf.json");
            WriteConfig(c12, ConfigJson(d12, "Info", new JObject { ["HistoryUdf"] = "Debug" }));
            ApplyRtdLogConfig(c12);
            RtdLog.For("HistoryUdf").Debug("history-udf-debug-marker");
            RtdLog.For("HistoryUdf").Trace("history-udf-trace-hidden");
            RtdLog.Shutdown();
            string log12 = ReadLog(d12);
            Check("nlog HistoryUdf debug override without false warning",
                log12.Contains("history-udf-debug-marker") && !log12.Contains("history-udf-trace-hidden") &&
                !log12.Contains("Unknown logger"), log12);
        }
    }
}
