using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using NLog;
using NLog.Config;
using NLog.Targets;

namespace CryptoRtdXll
{
    /// <summary>
    /// NLog configuration shared by the add-in.
    ///
    /// Default: %LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log, daily + 10 MB
    /// rotation, 10 days / 10 archive files.
    ///
    /// Configuration (environment variables):
    ///   CRYPTORTD_LOG_DIR       alternate log directory
    ///   CRYPTORTD_LOG_LEVEL     global level: Trace|Debug|Info|Warn|Error|Fatal|Off
    ///                           (aliases: Verbose, Warning, Critical, None; 0-6)
    ///   CRYPTORTD_LOG_LEVELS    per-logger overrides, e.g.
    ///                           "Rtd=Debug;WebSocket=Trace;BinanceNet=Warn"
    ///   CRYPTORTD_NLOG_CONFIG   path to a standard NLog.config XML file
    ///                           (default lookup: %LOCALAPPDATA%\CryptoRtd\NLog.config)
    /// All failures are swallowed so logging can never break RTD.
    /// </summary>
    public static class RtdLog
    {
        const long DefaultMaxFileBytes = 10L * 1024L * 1024L;
        const int DefaultMaxArchiveDays = 10;
        const int DefaultMaxArchiveFiles = 10;

        static readonly object InitLock = new object();
        static bool _initialized;
        static string _logDir;
        static string _logFile;

        public static string LogDirectory { get { Initialize(); return _logDir; } }
        public static string LogFile { get { Initialize(); return _logFile; } }

        static RtdLog()
        {
            try
            {
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    try
                    {
                        LogManager.GetLogger("CryptoRtd.Unhandled").Error(e.ExceptionObject as Exception,
                            "Unhandled AppDomain exception (IsTerminating={0})", e.IsTerminating);
                    }
                    catch { }
                };
                TaskScheduler.UnobservedTaskException += (s, e) =>
                {
                    try
                    {
                        LogManager.GetLogger("CryptoRtd.UnobservedTask").Error(e.Exception,
                            "Unobserved task exception");
                        e.SetObserved();
                    }
                    catch { }
                };
            }
            catch { }
        }

        public static ILogger For(string name)
        {
            Initialize();
            try { return LogManager.GetLogger("CryptoRtd." + name); }
            catch { return LogManager.GetLogger("CryptoRtd"); }
        }

        public static void Initialize()
        {
            if (_initialized) return;
            lock (InitLock)
            {
                if (_initialized) return;
                try
                {
                    Configure();
                }
                catch
                {
                    // Never let logging setup break the add-in.
                }
                _initialized = true;
            }
        }

        private static string ResolveLogDirectory()
        {
            var candidates = new List<string>();
            try
            {
                string envDir = Environment.GetEnvironmentVariable("CRYPTORTD_LOG_DIR");
                if (!string.IsNullOrWhiteSpace(envDir))
                    candidates.Add(Environment.ExpandEnvironmentVariables(envDir.Trim()));
            }
            catch { }

            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(local))
                    candidates.Add(Path.Combine(local, "CryptoRtd", "logs"));
            }
            catch { }

            try
            {
                string temp = Path.GetTempPath();
                if (!string.IsNullOrWhiteSpace(temp))
                    candidates.Add(Path.Combine(temp, "CryptoRtd", "logs"));
            }
            catch { }

            foreach (var candidate in candidates)
            {
                try
                {
                    string full = Path.GetFullPath(candidate);
                    Directory.CreateDirectory(full);
                    // Verify we can actually create a file there.
                    string probe = Path.Combine(full, ".write-test");
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);
                    return full;
                }
                catch { }
            }
            return null;
        }

        private static bool ParseLogLevel(string raw, out LogLevel level)
        {
            level = LogLevel.Info;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            switch (raw.Trim().ToUpperInvariant())
            {
                case "TRACE":
                case "VERBOSE":
                case "ALL":
                case "0":
                    level = LogLevel.Trace; return true;
                case "DEBUG":
                case "1":
                    level = LogLevel.Debug; return true;
                case "INFO":
                case "INFORMATION":
                case "2":
                    level = LogLevel.Info; return true;
                case "WARN":
                case "WARNING":
                case "3":
                    level = LogLevel.Warn; return true;
                case "ERROR":
                case "4":
                    level = LogLevel.Error; return true;
                case "FATAL":
                case "CRITICAL":
                case "5":
                    level = LogLevel.Fatal; return true;
                case "OFF":
                case "NONE":
                case "DISABLED":
                case "6":
                    level = LogLevel.Off; return true;
                default:
                    return false;
            }
        }

        private static string ResolveExternalConfigPath()
        {
            try
            {
                string envPath = Environment.GetEnvironmentVariable("CRYPTORTD_NLOG_CONFIG");
                if (!string.IsNullOrWhiteSpace(envPath))
                    return Path.GetFullPath(Environment.ExpandEnvironmentVariables(envPath.Trim()));
            }
            catch { }

            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(local))
                {
                    string defaultPath = Path.Combine(local, "CryptoRtd", "NLog.config");
                    if (File.Exists(defaultPath)) return defaultPath;
                }
            }
            catch { }
            return null;
        }

        private static void Configure()
        {
            string dir = ResolveLogDirectory();
            if (string.IsNullOrEmpty(dir))
                return;

            _logDir = dir;
            _logFile = Path.Combine(dir, "cryptortd.log");

            var startup = LogManager.GetLogger("CryptoRtd.Startup");
            var warnings = new List<string>();

            // 1) A standard NLog.config XML file takes precedence when present.
            string externalConfig = ResolveExternalConfigPath();
            if (!string.IsNullOrEmpty(externalConfig))
            {
                if (File.Exists(externalConfig))
                {
                    try
                    {
                        var xmlConfig = new XmlLoggingConfiguration(externalConfig);
                        xmlConfig.Variables["logDir"] = dir;
                        LogManager.ThrowConfigExceptions = false;
                        LogManager.ThrowExceptions = false;
                        LogManager.AutoShutdown = false;
                        LogManager.Configuration = xmlConfig;
                        LogManager.ReconfigExistingLoggers();
                        startup.Info("Log initialized from NLog.config file={0} logDir={1} defaultLogFile={2}",
                            externalConfig, dir, _logFile);
                        return;
                    }
                    catch (Exception ex)
                    {
                        warnings.Add("Failed to load NLog config '" + externalConfig + "': " + ex.Message);
                    }
                }
                else
                {
                    warnings.Add("CRYPTORTD_NLOG_CONFIG not found: " + externalConfig);
                }
            }

            // 2) Built-in programmatic configuration.
            LogLevel globalLevel = LogLevel.Info;
            string levelEnv = null;
            try { levelEnv = Environment.GetEnvironmentVariable("CRYPTORTD_LOG_LEVEL"); } catch { }
            if (!string.IsNullOrWhiteSpace(levelEnv))
            {
                LogLevel parsed;
                if (ParseLogLevel(levelEnv, out parsed))
                    globalLevel = parsed;
                else
                    warnings.Add("Invalid CRYPTORTD_LOG_LEVEL='" + levelEnv.Trim() + "'; using Info");
            }

            var overrides = new List<KeyValuePair<string, LogLevel>>();
            string overridesEnv = null;
            try { overridesEnv = Environment.GetEnvironmentVariable("CRYPTORTD_LOG_LEVELS"); } catch { }
            if (!string.IsNullOrWhiteSpace(overridesEnv))
            {
                foreach (var rawEntry in overridesEnv.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string entry = rawEntry.Trim();
                    if (entry.Length == 0) continue;
                    int eq = entry.IndexOf('=');
                    if (eq <= 0 || eq == entry.Length - 1)
                    {
                        warnings.Add("Invalid CRYPTORTD_LOG_LEVELS entry '" + entry + "' (expected name=level)");
                        continue;
                    }
                    string loggerName = entry.Substring(0, eq).Trim();
                    string levelText = entry.Substring(eq + 1).Trim();
                    LogLevel parsed;
                    if (!ParseLogLevel(levelText, out parsed))
                    {
                        warnings.Add("Invalid level '" + levelText + "' for logger '" + loggerName + "'");
                        continue;
                    }
                    string pattern = loggerName;
                    if (pattern != "*" && !pattern.StartsWith("CryptoRtd", StringComparison.OrdinalIgnoreCase))
                        pattern = "CryptoRtd." + pattern;
                    overrides.Add(new KeyValuePair<string, LogLevel>(pattern, parsed));
                }
            }

            var config = new LoggingConfiguration();
            FileTarget fileTarget = null;
            if (globalLevel != LogLevel.Off || overrides.Count > 0)
            {
                fileTarget = new FileTarget("cryptortd-file")
                {
                    FileName = _logFile,
                    ArchiveFileName = Path.Combine(dir, "archive", "cryptortd.{#}.log"),
                    ArchiveEvery = FileArchivePeriod.Day,
                    ArchiveAboveSize = DefaultMaxFileBytes,
                    MaxArchiveDays = DefaultMaxArchiveDays,
                    MaxArchiveFiles = DefaultMaxArchiveFiles,
                    ArchiveNumbering = ArchiveNumberingMode.Sequence,
                    KeepFileOpen = false,
                    // Multiple Excel processes share this log file; ConcurrentWrites
                    // serializes appends across processes (requires KeepFileOpen=false).
                    ConcurrentWrites = true,
                    CreateDirs = true,
                    Encoding = new UTF8Encoding(false),
                    Layout = "${longdate}|${level:uppercase=true}|pid=${processid}|t=${threadid}|${logger}|${message}${onexception:inner= | ${exception:format=ToString}}"
                };
                config.AddTarget(fileTarget);

                // NLog level rules are additive: to override the global rule for one logger
                // we first block its levels below the desired minimum (final, no targets),
                // then add the rule that writes the allowed levels to the file target.
                var allLevels = new[]
                {
                    LogLevel.Trace, LogLevel.Debug, LogLevel.Info,
                    LogLevel.Warn, LogLevel.Error, LogLevel.Fatal
                };
                foreach (var pair in overrides)
                {
                    int levelIndex = Array.IndexOf(allLevels, pair.Value);
                    if (levelIndex < 0) levelIndex = allLevels.Length; // Off
                    if (levelIndex > 0)
                    {
                        var block = new LoggingRule { LoggerNamePattern = pair.Key, Final = true };
                        block.SetLoggingLevels(LogLevel.Trace, allLevels[levelIndex - 1]);
                        config.LoggingRules.Add(block);
                    }
                    if (pair.Value != LogLevel.Off)
                    {
                        var allow = new LoggingRule { LoggerNamePattern = pair.Key, Final = true };
                        allow.SetLoggingLevels(pair.Value, LogLevel.Fatal);
                        allow.Targets.Add(fileTarget);
                        config.LoggingRules.Add(allow);
                    }
                }

                if (globalLevel != LogLevel.Off)
                    config.AddRule(globalLevel, LogLevel.Fatal, fileTarget);
            }

            LogManager.ThrowConfigExceptions = false;
            LogManager.ThrowExceptions = false;
            LogManager.AutoShutdown = false;
            LogManager.Configuration = config;
            LogManager.ReconfigExistingLoggers();

            if (globalLevel != LogLevel.Off || overrides.Count > 0)
            {
                var overrideText = new StringBuilder();
                foreach (var pair in overrides)
                {
                    if (overrideText.Length > 0) overrideText.Append(", ");
                    overrideText.Append(pair.Key).Append('=').Append(pair.Value);
                }
                startup.Info(
                    "Log initialized. file={0} level={1} overrides=[{2}] rotation=10MB/day keep={3}days/{4}files config=built-in",
                    _logFile, globalLevel, overrideText, DefaultMaxArchiveDays, DefaultMaxArchiveFiles);
            }
            foreach (var warning in warnings)
                startup.Warn(warning);
        }

        public static string DescribeValue(object value)
        {
            try
            {
                if (value == null) return "<null>";
                var s = value as string;
                if (s != null) return "\"" + Truncate(s, 240) + "\"";
                var arr = value as Array;
                if (arr != null) return "array[" + arr.Length + "]{" + value.GetType().Name + "}";
                return Truncate(Convert.ToString(value, CultureInfo.InvariantCulture), 240);
            }
            catch
            {
                return "<" + (value == null ? "null" : value.GetType().Name) + ">";
            }
        }

        public static string DescribeArgs(IList<string> args)
        {
            try
            {
                if (args == null) return "<null>";
                var sb = new StringBuilder();
                for (int i = 0; i < args.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append('#').Append(i).Append('=');
                    string a = args[i];
                    if (a == null) sb.Append("<null>");
                    else sb.Append('"').Append(Truncate(a, 160)).Append('"');
                    if (sb.Length > 1200)
                    {
                        sb.Append("...");
                        break;
                    }
                }
                return sb.ToString();
            }
            catch
            {
                return "<unreadable>";
            }
        }

        public static string Truncate(string value, int max)
        {
            if (value == null) return string.Empty;
            if (max < 1) max = 1;
            if (value.Length <= max) return value;
            return value.Substring(0, max) + "...";
        }
    }

    /// <summary>
    /// TextWriter bridge so CryptoExchange.Net / Binance.Net log messages end up
    /// in the same NLog file instead of Console.Out (useless inside Excel).
    /// </summary>
    public sealed class RtdLogTextWriter : TextWriter
    {
        readonly ILogger _logger;
        readonly StringBuilder _buffer = new StringBuilder();
        readonly object _lock = new object();

        public RtdLogTextWriter(string loggerName)
        {
            _logger = RtdLog.For(loggerName);
        }

        public override Encoding Encoding { get { return Encoding.UTF8; } }

        public override void Write(char value)
        {
            lock (_lock)
            {
                if (value == '\n') FlushLineLocked();
                else if (value != '\r') _buffer.Append(value);
            }
        }

        public override void Write(string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            lock (_lock)
            {
                foreach (char c in value)
                {
                    if (c == '\n') FlushLineLocked();
                    else if (c != '\r') _buffer.Append(c);
                    if (_buffer.Length > 4000) FlushLineLocked();
                }
            }
        }

        public override void WriteLine(string value)
        {
            lock (_lock)
            {
                if (!string.IsNullOrEmpty(value)) _buffer.Append(value);
                FlushLineLocked();
            }
        }

        private void FlushLineLocked()
        {
            if (_buffer.Length == 0) return;
            string line = _buffer.ToString();
            _buffer.Length = 0;
            try { _logger.Info(RtdLog.Truncate(line, 2000)); } catch { }
        }
    }
}
