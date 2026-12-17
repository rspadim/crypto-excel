using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NLog.Config;
using NLog.Filters;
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
    ///                           (aliases: Verbose, Warning, Critical, None, All, Information, Disabled; 0-6)
    ///   CRYPTORTD_LOG_LEVELS    per-logger overrides, e.g.
    ///                           "Rtd=Debug;WebSocket=Trace;BinanceNet=Warn"
    ///                           More specific patterns win over wildcards (e.g. "*=Off;Rtd=Trace"
    ///                           leaves Rtd at Trace). Matching is case-insensitive.
    ///   CRYPTORTD_NLOG_CONFIG   path to a standard NLog.config XML file
    ///                           (default lookup: %LOCALAPPDATA%\CryptoRtd\NLog.config)
    /// All failures are swallowed so logging can never break RTD.
    /// </summary>
    public static class RtdLog
    {
        const long DefaultMaxFileBytes = 10L * 1024L * 1024L;
        const int DefaultMaxArchiveDays = 10;
        const int DefaultMaxArchiveFiles = 10;
        const string ConfigLoggerName = "CryptoRtd.Config";

        static readonly object InitLock = new object();
        static volatile bool _initialized;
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
                catch (Exception ex)
                {
                    // Never let logging setup break the add-in, but leave a trace if possible.
                    SafeWriteFallback("RtdLog.Configure failed: " + ErrorText(ex));
                }
                _initialized = true;
            }
        }

        /// <summary>Flush buffered log targets without shutting logging down.</summary>
        public static void Flush()
        {
            try { LogManager.Flush(); } catch { }
        }

        /// <summary>Flush and shut down NLog (used by AutoClose).</summary>
        public static void Shutdown()
        {
            try { LogManager.Flush(); } catch { }
            try { LogManager.Shutdown(); } catch { }
        }

        static void SafeWriteFallback(string message)
        {
            try
            {
                string baseDir = Path.GetTempPath();
                if (string.IsNullOrWhiteSpace(baseDir)) return;
                string dir = Path.Combine(baseDir, "CryptoRtd", "logs");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "cryptortd-init-error.log");
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
                    + " pid=" + System.Diagnostics.Process.GetCurrentProcess().Id
                    + " " + SanitizeOneLine(message, 1000) + Environment.NewLine;
                try
                {
                    File.AppendAllText(file, line, new UTF8Encoding(false));
                }
                catch
                {
                    try { File.AppendAllText(Path.Combine(baseDir, "CryptoRtd-init-error.log"), line, new UTF8Encoding(false)); } catch { }
                }
            }
            catch { }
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
                string probe = null;
                try
                {
                    string full = Path.GetFullPath(candidate);
                    Directory.CreateDirectory(full);
                    // Unique probe name avoids races between Excel instances; always remove it.
                    probe = Path.Combine(full, ".write-test-" + Guid.NewGuid().ToString("N"));
                    File.WriteAllText(probe, "ok");
                    return full;
                }
                catch { }
                finally
                {
                    if (probe != null)
                    {
                        try { if (File.Exists(probe)) File.Delete(probe); } catch { }
                    }
                }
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

        private static int PatternSpecificity(string pattern)
        {
            int literal = 0, wildcards = 0;
            foreach (char c in pattern)
            {
                if (c == '*' || c == '?') wildcards++;
                else literal++;
            }
            return literal * 10 - wildcards;
        }

        private static bool HasWildcard(string pattern)
        {
            return pattern.IndexOf('*') >= 0 || pattern.IndexOf('?') >= 0;
        }

        sealed class LevelOverride
        {
            public string Pattern;
            public LogLevel Level;
            public int Index;
        }

        sealed class LoggerLevelFilter : Filter
        {
            readonly List<KeyValuePair<string, LogLevel>> _overrides;
            readonly LogLevel _globalLevel;

            public LoggerLevelFilter(List<KeyValuePair<string, LogLevel>> overrides, LogLevel globalLevel)
            {
                _overrides = overrides;
                _globalLevel = globalLevel;
            }

            protected override FilterResult Check(LogEventInfo logEvent)
            {
                if (logEvent == null || logEvent.LoggerName == null) return FilterResult.Ignore;
                string name = logEvent.LoggerName;
                foreach (var pair in _overrides)
                {
                    if (WildcardMatchIgnoreCase(pair.Key, name))
                        return logEvent.Level >= pair.Value ? FilterResult.Log : FilterResult.Ignore;
                }
                if (_globalLevel == LogLevel.Off) return FilterResult.Ignore;
                return logEvent.Level >= _globalLevel ? FilterResult.Log : FilterResult.Ignore;
            }

            static bool WildcardMatchIgnoreCase(string pattern, string text)
            {
                int p = 0, t = 0, star = -1, match = 0;
                while (t < text.Length)
                {
                    if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])))
                    {
                        p++; t++;
                    }
                    else if (p < pattern.Length && pattern[p] == '*')
                    {
                        star = p++;
                        match = t;
                    }
                    else if (star != -1)
                    {
                        p = star + 1;
                        t = ++match;
                    }
                    else
                    {
                        return false;
                    }
                }
                while (p < pattern.Length && pattern[p] == '*') p++;
                return p == pattern.Length;
            }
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

            LogManager.ThrowConfigExceptions = false;
            LogManager.ThrowExceptions = false;
            LogManager.AutoShutdown = false;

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
                        var ruleTargets = new List<Target>();
                        foreach (var rule in xmlConfig.LoggingRules)
                        {
                            foreach (var target in rule.Targets)
                            {
                                if (target != null && !ruleTargets.Contains(target))
                                    ruleTargets.Add(target);
                            }
                        }
                        if (xmlConfig.LoggingRules.Count == 0 || ruleTargets.Count == 0)
                            throw new InvalidOperationException("external NLog config has no logging rules/targets");

                        LogManager.Configuration = xmlConfig;
                        LogManager.ReconfigExistingLoggers();

                        string discoveredLogFile = null;
                        foreach (var target in ruleTargets)
                        {
                            var extFileTarget = target as FileTarget;
                            if (extFileTarget == null) continue;
                            try
                            {
                                string rendered = extFileTarget.FileName != null
                                    ? extFileTarget.FileName.Render(LogEventInfo.CreateNullEvent())
                                    : null;
                                if (!string.IsNullOrWhiteSpace(rendered))
                                {
                                    discoveredLogFile = rendered;
                                    break;
                                }
                            }
                            catch { }
                        }
                        if (!string.IsNullOrWhiteSpace(discoveredLogFile))
                            _logFile = discoveredLogFile;

                        startup.Info("Log initialized from NLog.config file={0} logDir={1} logFile={2} targets={3}",
                            externalConfig, dir, _logFile, ruleTargets.Count);
                        return;
                    }
                    catch (Exception ex)
                    {
                        LogManager.Configuration = new LoggingConfiguration();
                        warnings.Add("Failed to load NLog config '" + externalConfig + "': " + ErrorText(ex));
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
                    warnings.Add("Invalid CRYPTORTD_LOG_LEVEL='" + SanitizeOneLine(levelEnv.Trim(), 80) + "'; using Info");
            }

            var overrides = new List<LevelOverride>();
            string overridesEnv = null;
            try { overridesEnv = Environment.GetEnvironmentVariable("CRYPTORTD_LOG_LEVELS"); } catch { }
            if (!string.IsNullOrWhiteSpace(overridesEnv))
            {
                int index = 0;
                foreach (var rawEntry in overridesEnv.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    index++;
                    string entry = rawEntry.Trim();
                    if (entry.Length == 0) continue;
                    int eq = entry.IndexOf('=');
                    if (eq <= 0 || eq == entry.Length - 1)
                    {
                        warnings.Add("Invalid CRYPTORTD_LOG_LEVELS entry '" + SanitizeOneLine(entry, 100) + "' (expected name=level)");
                        continue;
                    }
                    string loggerName = entry.Substring(0, eq).Trim();
                    string levelText = entry.Substring(eq + 1).Trim();
                    LogLevel parsed;
                    if (!ParseLogLevel(levelText, out parsed))
                    {
                        warnings.Add("Invalid level '" + SanitizeOneLine(levelText, 60) + "' for logger '" + SanitizeOneLine(loggerName, 80) + "'");
                        continue;
                    }
                    string pattern = loggerName;
                    if (pattern != "*" && !pattern.StartsWith("CryptoRtd", StringComparison.OrdinalIgnoreCase))
                        pattern = "CryptoRtd." + pattern;
                    // Case-insensitive dedupe: last entry for the same pattern wins.
                    overrides.RemoveAll(o => string.Equals(o.Pattern, pattern, StringComparison.OrdinalIgnoreCase));
                    overrides.Add(new LevelOverride { Pattern = pattern, Level = parsed, Index = index });
                }
            }

            // Specific patterns win over wildcards; equal specificity keeps the last entry first.
            overrides.Sort((a, b) =>
            {
                int byWildcard = HasWildcard(a.Pattern).CompareTo(HasWildcard(b.Pattern));
                if (byWildcard != 0) return byWildcard;
                int bySpec = PatternSpecificity(b.Pattern).CompareTo(PatternSpecificity(a.Pattern));
                if (bySpec != 0) return bySpec;
                return b.Index.CompareTo(a.Index);
            });

            var config = new LoggingConfiguration();
            FileTarget fileTarget = null;
            bool needTarget = globalLevel != LogLevel.Off || overrides.Count > 0 || warnings.Count > 0;
            if (needTarget)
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

                // Configuration warnings are always written, regardless of configured levels.
                if (warnings.Count > 0)
                {
                    var warnRule = new LoggingRule(ConfigLoggerName, LogLevel.Warn, LogLevel.Fatal, fileTarget) { Final = true };
                    config.LoggingRules.Add(warnRule);
                }

                // Single catch-all rule with an explicit filter: NLog's built-in
                // LoggerNamePattern matching is case-sensitive, while our overrides
                // are documented as case-insensitive and specificity-ordered.
                var filterOverrides = new List<KeyValuePair<string, LogLevel>>();
                foreach (var pair in overrides)
                    filterOverrides.Add(new KeyValuePair<string, LogLevel>(pair.Pattern, pair.Level));
                var filterRule = new LoggingRule("*", LogLevel.Trace, LogLevel.Fatal, fileTarget);
                filterRule.Filters.Add(new LoggerLevelFilter(filterOverrides, globalLevel));
                config.LoggingRules.Add(filterRule);
            }

            LogManager.Configuration = config;
            LogManager.ReconfigExistingLoggers();

            foreach (var warning in warnings)
            {
                try { LogManager.GetLogger(ConfigLoggerName).Warn(warning); } catch { }
                try { SafeWriteFallback(warning); } catch { }
            }

            if (globalLevel != LogLevel.Off || overrides.Count > 0)
            {
                var overrideText = new StringBuilder();
                foreach (var pair in overrides)
                {
                    if (overrideText.Length > 0) overrideText.Append(", ");
                    overrideText.Append(pair.Pattern).Append('=').Append(pair.Level);
                }
                startup.Info(
                    "Log initialized. file={0} level={1} overrides=[{2}] rotation=10MB/day keep={3}days/{4}files config=built-in",
                    _logFile, globalLevel, overrideText, DefaultMaxArchiveDays, DefaultMaxArchiveFiles);
            }
        }

        public static string SanitizeOneLine(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            var sb = new StringBuilder(value.Length);
            int limit = max > 0 ? max : 240;
            foreach (char c in value)
            {
                if (sb.Length >= limit) break;
                if (c == '\r' || c == '\n' || c == '\t' || char.IsControl(c))
                    sb.Append(' ');
                else
                    sb.Append(c);
            }
            if (value.Length > limit) sb.Append("...");
            return sb.ToString();
        }

        public static string ErrorText(Exception ex)
        {
            if (ex == null) return "<null>";
            var inner = ex is AggregateException ? ((AggregateException)ex).Flatten().InnerException : ex;
            if (inner == null) inner = ex;
            return SanitizeOneLine(inner.GetType().Name + ": " + (inner.Message ?? string.Empty), 300);
        }

        public static string DescribeValue(object value)
        {
            try
            {
                if (value == null) return "<null>";
                var s = value as string;
                if (s != null) return "\"" + SanitizeOneLine(s, 240) + "\"";
                var arr = value as Array;
                if (arr != null) return "array[" + arr.Length + "]{" + value.GetType().Name + "}";
                return truncate(SanitizeOneLine(Convert.ToString(value, CultureInfo.InvariantCulture), 240), 240);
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
                    else sb.Append('"').Append(SanitizeOneLine(a, 160)).Append('"');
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
            return truncate(value, max);
        }

        private static string truncate(string value, int max)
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
    /// Preserves the severity reported by CryptoExchange.Net logs.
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
                else if (value != '\r')
                {
                    _buffer.Append(value);
                    if (_buffer.Length > 4000) FlushLineLocked();
                }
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
            string safe = RtdLog.SanitizeOneLine(line, 2000);
            int level = DetectLevel(line);
            try
            {
                switch (level)
                {
                    case 0: _logger.Trace(safe); break;
                    case 1: _logger.Debug(safe); break;
                    case 3: _logger.Warn(safe); break;
                    case 4: _logger.Error(safe); break;
                    case 5: _logger.Fatal(safe); break;
                    default: _logger.Info(safe); break;
                }
            }
            catch { }
        }

        // 0=Trace, 1=Debug, 2=Info, 3=Warn, 4=Error, 5=Fatal
        private static int DetectLevel(string line)
        {
            if (string.IsNullOrEmpty(line)) return 2;
            string[] parts = line.Split(new[] { '|' }, StringSplitOptions.None);
            if (parts.Length >= 2)
            {
                string token = parts[1].Trim().ToUpperInvariant();
                if (token.StartsWith("TRACE") || token.StartsWith("VERBOSE")) return 0;
                if (token.StartsWith("DEBUG")) return 1;
                if (token.StartsWith("WARN")) return 3;
                if (token.StartsWith("ERROR")) return 4;
                if (token.StartsWith("FATAL") || token.StartsWith("CRITICAL")) return 5;
                if (token.StartsWith("INFO")) return 2;
            }
            string upper = line.ToUpperInvariant();
            if (upper.Contains("| ERROR |") || upper.Contains("| FATAL |")) return 4;
            if (upper.Contains("| WARN |") || upper.Contains("| WARNING |")) return 3;
            if (upper.Contains("| DEBUG |")) return 1;
            if (upper.Contains("| TRACE |")) return 0;
            if (upper.Contains("ERROR") && upper.Contains("EXCEPTION")) return 4;
            return 2;
        }
    }
}
