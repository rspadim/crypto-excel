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
    /// NLog configuration shared by the add-in. Logs go to
    /// %LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log (rotated daily and at 10 MB,
    /// keeping 10 days / 10 archive files). All failures are swallowed so logging
    /// can never break RTD.
    /// </summary>
    public static class RtdLog
    {
        const long MaxFileBytes = 10L * 1024L * 1024L;
        const int MaxArchiveDays = 10;
        const int MaxArchiveFiles = 10;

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

        private static void Configure()
        {
            string dir = ResolveLogDirectory();
            if (string.IsNullOrEmpty(dir))
                return;

            _logDir = dir;
            _logFile = Path.Combine(dir, "cryptortd.log");

            var config = new LoggingConfiguration();
            var fileTarget = new FileTarget("cryptortd-file")
            {
                FileName = _logFile,
                ArchiveFileName = Path.Combine(dir, "archive", "cryptortd.{#}.log"),
                ArchiveEvery = FileArchivePeriod.Day,
                ArchiveAboveSize = MaxFileBytes,
                MaxArchiveDays = MaxArchiveDays,
                MaxArchiveFiles = MaxArchiveFiles,
                ArchiveNumbering = ArchiveNumberingMode.Sequence,
                KeepFileOpen = false,
                ConcurrentWrites = false,
                CreateDirs = true,
                Encoding = new UTF8Encoding(false),
                Layout = "${longdate}|${level:uppercase=true}|${threadid}|${logger}|${message}${onexception:inner= | ${exception:format=ToString}}"
            };
            config.AddTarget(fileTarget);

            LogLevel minLevel = LogLevel.Info;
            try
            {
                string level = Environment.GetEnvironmentVariable("CRYPTORTD_LOG_LEVEL");
                if (!string.IsNullOrWhiteSpace(level))
                {
                    switch (level.Trim().ToUpperInvariant())
                    {
                        case "TRACE": minLevel = LogLevel.Trace; break;
                        case "DEBUG": minLevel = LogLevel.Debug; break;
                        case "INFO": minLevel = LogLevel.Info; break;
                        case "WARN":
                        case "WARNING": minLevel = LogLevel.Warn; break;
                        case "ERROR": minLevel = LogLevel.Error; break;
                        case "FATAL": minLevel = LogLevel.Fatal; break;
                        case "OFF": minLevel = LogLevel.Off; break;
                    }
                }
            }
            catch { }

            config.AddRule(minLevel, LogLevel.Fatal, fileTarget);
            LogManager.ThrowConfigExceptions = false;
            LogManager.ThrowExceptions = false;
            LogManager.AutoShutdown = false;
            LogManager.Configuration = config;
            LogManager.ReconfigExistingLoggers();

            LogManager.GetLogger("CryptoRtd.Startup").Info(
                "Log initialized. file={0} level={1} rotation=10MB/day keep={2}days/{3}files",
                _logFile, minLevel, MaxArchiveDays, MaxArchiveFiles);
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
