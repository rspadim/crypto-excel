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
using NLog.Targets.Wrappers;
using System.Text.RegularExpressions;

namespace CryptoRtdXll
{
    /// <summary>
    /// NLog configuration shared by the add-in.
    ///
    /// Default: %LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log, daily + 10 MB
    /// rotation, 10 days / 10 archive files.
    ///
    /// Runtime settings come exclusively from config.json (see README and
    /// config.example.json):
    ///   log.level        global level: Trace|Debug|Info|Warn|Error|Fatal|Off
    ///                    (aliases: Verbose, Warning, Critical, None, All, Information, Disabled; 0-6)
    ///   log.levels       per-logger overrides object, e.g. {"Rtd":"Debug","WebSocket":"Trace"}
    ///                    More specific patterns win over wildcards; matching is case-insensitive.
    ///   log.directory    alternate log directory
    ///   log.nlogConfig   path to a standard NLog.config XML file (must contain a FileTarget)
    ///   binance.apiKey   optional Binance API key
    ///   binance.secret   optional Binance API secret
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
        internal static string[] FallbackLogDirectoriesForTests;
        internal static string SafeWriteFallbackRootForTests;

        public static string LogDirectory { get { Initialize(); return _logDir; } }
        public static string LogFile { get { Initialize(); return _logFile; } }
        public static string ConfigPath { get { return CryptoConfig.ResolveConfigPath(); } }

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

        /// <summary>
        /// Flush, shut down NLog and reset internal state/config cache so a later
        /// Initialize()/For() reloads config.json and reconfigures NLog in the
        /// same process without losing subsequent log lines.
        /// </summary>
        public static void Shutdown()
        {
            try { CryptoFunctions.ClearCache(); } catch { }
            try { SymbolValidation.ClearCache(); } catch { }
            lock (InitLock)
            {
                try { LogManager.Flush(); } catch { }
                try { LogManager.Shutdown(); } catch { }
                CryptoConfig.Reset();
                _initialized = false;
                _logDir = null;
                _logFile = null;
            }
        }

        internal static void SetConfigPathForTests(string path)
        {
            CryptoConfig.SetConfigPathForTests(path);
        }

        internal static void ClearConfigPathOverrideForTests()
        {
            CryptoConfig.ClearConfigPathOverrideForTests();
        }

        static void SafeWriteFallback(string message)
        {
            try
            {
                string baseDir = !string.IsNullOrEmpty(SafeWriteFallbackRootForTests)
                    ? SafeWriteFallbackRootForTests : Path.GetTempPath();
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

        private static string ResolveLogDirectory(CryptoConfig config, List<string> warnings)
        {
            var candidates = new List<KeyValuePair<string, bool>>(); // path, configured
            if (!string.IsNullOrWhiteSpace(config.LogDirectoryRaw))
            {
                try
                {
                    string expanded = Environment.ExpandEnvironmentVariables(config.LogDirectoryRaw.Trim());
                    candidates.Add(new KeyValuePair<string, bool>(Path.GetFullPath(expanded), true));
                }
                catch (Exception ex)
                {
                    warnings.Add("Invalid log.directory '" + SanitizeOneLine(config.LogDirectoryRaw, 160) + "': " + ErrorText(ex));
                }
            }

            var fallbackOverride = FallbackLogDirectoriesForTests;
            if (fallbackOverride != null)
            {
                foreach (var path in fallbackOverride)
                {
                    if (!string.IsNullOrWhiteSpace(path))
                        candidates.Add(new KeyValuePair<string, bool>(path, false));
                }
            }
            else
            {
                try
                {
                    string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (!string.IsNullOrWhiteSpace(local))
                        candidates.Add(new KeyValuePair<string, bool>(Path.Combine(local, "CryptoRtd", "logs"), false));
                }
                catch { }

                try
                {
                    string temp = Path.GetTempPath();
                    if (!string.IsNullOrWhiteSpace(temp))
                        candidates.Add(new KeyValuePair<string, bool>(Path.Combine(temp, "CryptoRtd", "logs"), false));
                }
                catch { }
            }

            foreach (var candidate in candidates)
            {
                string probe = null;
                try
                {
                    string full = candidate.Key;
                    Directory.CreateDirectory(full);
                    // Unique probe name avoids races between Excel instances; always remove it.
                    probe = Path.Combine(full, ".write-test-" + Guid.NewGuid().ToString("N"));
                    File.WriteAllText(probe, "ok");
                    return full;
                }
                catch (Exception ex)
                {
                    if (candidate.Value)
                        warnings.Add("Cannot use log.directory '" + SanitizeOneLine(candidate.Key, 200) + "': " + ErrorText(ex) + "; trying fallback");
                }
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

        private static string ResolveExternalConfigPath(CryptoConfig config, List<string> warnings)
        {
            if (string.IsNullOrWhiteSpace(config.NlogConfigRaw))
                return null;
            string raw = config.NlogConfigRaw.Trim();
            if (raw.IndexOf('\0') >= 0)
            {
                warnings.Add("Invalid log.nlogConfig '" + SanitizeOneLine(raw, 160) + "': null character in path; using built-in logging");
                return null;
            }
            string full;
            try
            {
                full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(raw));
            }
            catch (Exception ex)
            {
                warnings.Add("Invalid log.nlogConfig '" + SanitizeOneLine(raw, 160) + "': " + ErrorText(ex) + "; using built-in logging");
                return null;
            }
            if (!File.Exists(full))
            {
                warnings.Add("log.nlogConfig not found: " + SanitizeOneLine(full, 240) + "; using built-in logging");
                return null;
            }
            return full;
        }

        private static int PatternSpecificity(string pattern)
        {
            int literal = 0, questions = 0, stars = 0;
            foreach (char c in pattern)
            {
                if (c == '?') questions++;
                else if (c == '*') stars++;
                else literal++;
            }
            // More literals always wins; with the same literal prefix a '?' is
            // strictly more specific than a '*' (independent of JSON order), and
            // an exact pattern beats a wildcard pattern.
            return literal * 10000 + questions * 100 - stars;
        }

        private static FileTarget FindFileTarget(Target target)
        {
            if (target == null) return null;
            var file = target as FileTarget;
            if (file != null) return file;
            var wrapper = target as WrapperTargetBase;
            if (wrapper != null) return FindFileTarget(wrapper.WrappedTarget);
            return null;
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
            var cfg = CryptoConfig.Current;
            var warnings = new List<string>();
            foreach (var w in cfg.Warnings)
            {
                if (!string.IsNullOrWhiteSpace(w) && !warnings.Contains(w))
                    warnings.Add(w);
            }

            string dir = ResolveLogDirectory(cfg, warnings);
            if (string.IsNullOrEmpty(dir))
            {
                // Still surface configuration warnings via temp fallback.
                foreach (var warning in warnings)
                    SafeWriteFallback(warning);
                return;
            }

            _logDir = dir;
            _logFile = Path.Combine(dir, "cryptortd.log");

            LogManager.ThrowConfigExceptions = false;
            LogManager.ThrowExceptions = false;
            LogManager.AutoShutdown = false;

            // 1) A standard NLog.config XML file takes precedence when configured.
            string externalConfig = ResolveExternalConfigPath(cfg, warnings);
            if (!string.IsNullOrEmpty(externalConfig))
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
                        var extFileTarget = FindFileTarget(target);
                        if (extFileTarget == null) continue;
                        try
                        {
                            string rendered = extFileTarget.FileName != null
                                ? extFileTarget.FileName.Render(LogEventInfo.CreateNullEvent())
                                : null;
                            if (string.IsNullOrWhiteSpace(rendered)) continue;
                            if (!Path.IsPathRooted(rendered))
                            {
                                // NLog resolves relative paths against the process
                                // base directory (often Program Files\Microsoft Office).
                                // Resolve against log.directory and update the target
                                // layout so the actual writer uses the same location.
                                string rawLayout = extFileTarget.FileName.ToString();
                                string template = string.IsNullOrWhiteSpace(rawLayout) ? rendered : rawLayout;
                                string combined = Path.IsPathRooted(template) ? template : Path.Combine(dir, template);
                                extFileTarget.FileName = combined;
                                rendered = extFileTarget.FileName.Render(LogEventInfo.CreateNullEvent());
                                if (string.IsNullOrWhiteSpace(rendered)) continue;
                            }
                            discoveredLogFile = Path.GetFullPath(rendered);
                            break;
                        }
                        catch { }
                    }
                    if (string.IsNullOrWhiteSpace(discoveredLogFile))
                        throw new InvalidOperationException("external NLog config has no FileTarget");
                    _logFile = discoveredLogFile;

                    LogManager.GetLogger("CryptoRtd.Startup").Info(
                        "Log initialized from NLog.config file={0} logDir={1} logFile={2} targets={3} configFile={4} configFound={5}",
                        SanitizeOneLine(externalConfig, 240), dir, _logFile, ruleTargets.Count,
                        SanitizeOneLine(cfg.ConfigPath, 240), cfg.ConfigFileFound);
                    foreach (var warning in warnings)
                    {
                        try { LogManager.GetLogger(ConfigLoggerName).Warn(warning); } catch { }
                        try { SafeWriteFallback(warning); } catch { }
                    }
                    return;
                }
                catch (Exception ex)
                {
                    LogManager.Configuration = new LoggingConfiguration();
                    warnings.Add("Failed to load NLog config '" + SanitizeOneLine(externalConfig, 240) + "': " + ErrorText(ex) + "; using built-in logging");
                }
            }

            // 2) Built-in programmatic configuration.
            LogLevel globalLevel = LogLevel.Info;
            string levelRaw = cfg.LogLevelRaw;
            if (!string.IsNullOrWhiteSpace(levelRaw))
            {
                LogLevel parsed;
                if (ParseLogLevel(levelRaw, out parsed))
                    globalLevel = parsed;
                else
                    warnings.Add("Invalid log.level='" + SanitizeOneLine(levelRaw.Trim(), 80) + "'; using Info");
            }
            else
            {
                warnings.Add("Invalid empty log.level; using Info");
            }

            var overrides = new List<LevelOverride>();
            int index = 0;
            foreach (var rawPair in cfg.LogLevelsRaw)
            {
                index++;
                LogLevel parsed;
                if (!ParseLogLevel(rawPair.Value, out parsed))
                {
                    warnings.Add("Invalid level '" + SanitizeOneLine(rawPair.Value, 60) + "' for logger '" + SanitizeOneLine(rawPair.Key, 80) + "'");
                    continue;
                }
                string pattern = rawPair.Key;
                overrides.Add(new LevelOverride { Pattern = pattern, Level = parsed, Index = index });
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
                    KeepFileOpen = true,
                    // Multiple Excel processes share this log file. NLog 5.4 with
                    // KeepFileOpen=true + ConcurrentWrites=true uses atomic file-end
                    // appends (FILE_APPEND_DATA) plus archive-watcher invalidation;
                    // validated by tests/Test-LogRotationStress.ps1 (3 writers/rotation).
                    // KeepFileOpen=false (RetryingMultiProcessFileAppender) can lose a
                    // line occasionally under sustained concurrent rotation.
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
                LogManager.GetLogger("CryptoRtd.Startup").Info(
                    "Log initialized. file={0} level={1} overrides=[{2}] rotation=10MB/day keep={3}days/{4}files config=built-in configFile={5} configFound={6}",
                    _logFile, globalLevel, overrideText, DefaultMaxArchiveDays, DefaultMaxArchiveFiles,
                    SanitizeOneLine(cfg.ConfigPath, 240), cfg.ConfigFileFound);
            }
        }

        internal static bool IsLineBreakOrControl(char c)
        {
            if (c == '\r' || c == '\n' || c == '\t' || c == '\u2028' || c == '\u2029' || c == '\u0085')
                return true;
            if (char.IsSurrogate(c)) return false;
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            return cat == UnicodeCategory.Control || cat == UnicodeCategory.LineSeparator ||
                cat == UnicodeCategory.ParagraphSeparator || cat == UnicodeCategory.Format;
        }

        public static string SanitizeOneLine(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            var sb = new StringBuilder(value.Length);
            int limit = max > 0 ? max : 240;
            bool truncated = false;
            int i = 0;
            while (i < value.Length)
            {
                char c = value[i];
                if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    if (sb.Length + 2 > limit) { truncated = true; break; }
                    sb.Append(c).Append(value[i + 1]);
                    i += 2;
                    continue;
                }
                if (char.IsSurrogate(c))
                {
                    if (sb.Length >= limit) { truncated = true; break; }
                    sb.Append(' ');
                    i++;
                    continue;
                }
                if (IsLineBreakOrControl(c))
                {
                    if (sb.Length >= limit) { truncated = true; break; }
                    sb.Append(' ');
                    i++;
                    continue;
                }
                if (sb.Length >= limit) { truncated = true; break; }
                sb.Append(c);
                i++;
            }
            if (truncated) sb.Append("...");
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
                return truncate(Convert.ToString(value, CultureInfo.InvariantCulture), 240);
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
            return SanitizeOneLine(value, max < 1 ? 1 : max);
        }

        private static string truncate(string value, int max)
        {
            return SanitizeOneLine(value, max < 1 ? 1 : max);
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
        readonly string _loggerName;
        readonly StringBuilder _buffer = new StringBuilder();
        readonly object _lock = new object();
        static readonly Regex VendorTimestampRegex = new Regex(
            @"^\d{4}[/-]\d{2}[/-]\d{2}[ T]\d{2}:\d{2}:\d{2}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public RtdLogTextWriter(string loggerName)
        {
            _loggerName = string.IsNullOrWhiteSpace(loggerName) ? "Vendor" : loggerName;
            _logger = RtdLog.For(_loggerName);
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
            int level;
            string payload;
            ParseVendorLine(line, out level, out payload);
            string throttleSection = RtdLog.SanitizeOneLine(
                !string.IsNullOrEmpty(payload) ? payload : safe, 240);
            string throttleKey = "vendor|" + _loggerName + "|" + level.ToString(CultureInfo.InvariantCulture) + "|" +
                StableHash(throttleSection);
            try
            {
                switch (level)
                {
                    case 0: _logger.Trace(safe); break;
                    case 1: _logger.Debug(safe); break;
                    case 3:
                        if (LogThrottle.Allow(throttleKey, 60000)) _logger.Warn(safe);
                        break;
                    case 4:
                        if (LogThrottle.Allow(throttleKey, 60000)) _logger.Error(safe);
                        break;
                    case 5:
                        if (LogThrottle.Allow(throttleKey, 60000)) _logger.Fatal(safe);
                        break;
                    default: _logger.Info(safe); break;
                }
            }
            catch { }
        }

        static string StableHash(string text)
        {
            uint hash = 2166136261u;
            for (int i = 0; i < text.Length; i++)
            {
                hash ^= text[i];
                hash *= 16777619u;
            }
            return hash.ToString("x8", CultureInfo.InvariantCulture);
        }

        // 0=Trace, 1=Debug, 2=Info, 3=Warn, 4=Error, 5=Fatal
        private static void ParseVendorLine(string line, out int level, out string payload)
        {
            level = 2;
            payload = null;
            if (string.IsNullOrEmpty(line)) return;
            string[] parts = line.Split(new[] { '|' }, StringSplitOptions.None);
            if (parts.Length < 2) return;
            // Only a leading vendor timestamp counts as a log header. Arbitrary
            // payloads containing "|warn|" or "|ERROR|" must stay Info.
            if (!VendorTimestampRegex.IsMatch(parts[0].Trim())) return;
            string token = parts[1].Trim().ToUpperInvariant();
            int parsed = -1;
            if (token == "TRACE" || token == "VERBOSE") parsed = 0;
            else if (token == "DEBUG") parsed = 1;
            else if (token == "INFO" || token == "INFORMATION") parsed = 2;
            else if (token == "WARN" || token == "WARNING") parsed = 3;
            else if (token == "ERROR") parsed = 4;
            else if (token == "FATAL" || token == "CRITICAL") parsed = 5;
            if (parsed < 0) return;
            level = parsed;
            if (parts.Length > 2)
            {
                var sb = new StringBuilder();
                for (int i = 2; i < parts.Length; i++)
                {
                    if (sb.Length > 0) sb.Append('|');
                    sb.Append(parts[i]);
                }
                payload = sb.ToString().Trim();
            }
            else payload = string.Empty;
        }
    }
}
