using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ExcelDna.Integration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CryptoRtdXll
{
    /// <summary>
    /// Runtime configuration loaded from config.json.
    /// Resolution order:
    ///   1. explicit path set only by tests (SetConfigPathForTests);
    ///   2. config.json next to the loaded XLL (if it exists);
    ///   3. %LOCALAPPDATA%\CryptoRtd\config.json.
    /// Missing file uses built-in defaults. Invalid JSON/types/values produce
    /// warnings (logged after logging is configured) and fall back to defaults.
    /// </summary>
    public sealed class CryptoConfig
    {
        public const string DefaultFileName = "config.json";
        public const int DefaultConflateMs = 500;
        public const int MinConflateMs = 0;
        public const int MaxConflateMs = 5000;
        public const bool DefaultAllowInvalidTls = false;

        static readonly object Sync = new object();
        static CryptoConfig _current;
        static string _testConfigPath;

        static readonly HashSet<string> KnownLoggers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AddIn", "Startup", "Server", "Rtd", "Subscription", "Timer",
            "Binance", "BinanceFutures", "Coinbase", "HistoryUdf", "WebSocket", "BinanceNet",
            "Config", "Unhandled", "UnobservedTask"
        };

        public string ConfigPath = string.Empty;
        public bool ConfigFileFound;
        public string LogLevelRaw = "Info";
        public readonly List<KeyValuePair<string, string>> LogLevelsRaw = new List<KeyValuePair<string, string>>();
        public string LogDirectoryRaw;
        public string NlogConfigRaw;
        public string BinanceApiKey = string.Empty;
        public string BinanceSecret = string.Empty;
        public int HistoryRefreshSec = 10;
        public int ConflateMs = DefaultConflateMs;
        public bool AllowInvalidTls = DefaultAllowInvalidTls;
        public readonly List<string> Warnings = new List<string>();

        public static CryptoConfig Current
        {
            get
            {
                lock (Sync)
                {
                    if (_current == null)
                        _current = Load();
                    return _current;
                }
            }
        }

        public static void Reset()
        {
            lock (Sync)
            {
                _current = null;
            }
        }

        internal static void SetConfigPathForTests(string path)
        {
            lock (Sync)
            {
                _testConfigPath = path;
                _current = null;
            }
        }

        internal static void ClearConfigPathOverrideForTests()
        {
            lock (Sync)
            {
                _testConfigPath = null;
                _current = null;
            }
        }

        public static string ResolveConfigPath()
        {
            string overridePath = _testConfigPath;
            if (!string.IsNullOrEmpty(overridePath))
                return overridePath;

            try
            {
                string xllPath = ExcelDnaUtil.XllPath;
                if (!string.IsNullOrWhiteSpace(xllPath))
                {
                    string dir = Path.GetDirectoryName(xllPath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        string beside = Path.Combine(dir, DefaultFileName);
                        if (File.Exists(beside))
                            return beside;
                    }
                }
            }
            catch { }

            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(local))
                    return Path.Combine(local, "CryptoRtd", DefaultFileName);
            }
            catch { }

            return DefaultFileName;
        }

        static string CleanKey(string s)
        {
            return RtdLog.SanitizeOneLine((s ?? string.Empty).Trim(), 120);
        }

        static void CheckKeys(JObject obj, string context, HashSet<string> allowed, List<string> warnings)
        {
            foreach (var prop in obj.Properties())
            {
                bool known = false;
                foreach (var a in allowed)
                {
                    if (string.Equals(a, prop.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        known = true;
                        break;
                    }
                }
                if (!known)
                    warnings.Add("Unknown key '" + CleanKey(prop.Name) + "' in " + context + " (ignored)");
            }
        }

        static void FindCaseInsensitiveDuplicates(JObject obj, string context, List<string> warnings)
        {
            var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string display = string.IsNullOrEmpty(context) ? "config.json" : context;
            foreach (var prop in obj.Properties())
            {
                string first;
                if (seen.TryGetValue(prop.Name, out first))
                {
                    warnings.Add("Duplicate key '" + CleanKey(prop.Name) + "' in " + CleanKey(display) +
                        " (case-insensitive duplicate of '" + CleanKey(first) + "'); using defaults");
                }
                else
                {
                    seen[prop.Name] = prop.Name;
                }

                string childContext = string.IsNullOrEmpty(context) ? prop.Name : context + "." + prop.Name;
                // Logger names in log.levels have their own case-insensitive last-wins handling.
                bool isLevelsObject = string.Equals(context, "log", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(prop.Name, "levels", StringComparison.OrdinalIgnoreCase);
                var childObj = prop.Value as JObject;
                if (childObj != null && !isLevelsObject)
                    FindCaseInsensitiveDuplicates(childObj, childContext, warnings);
                var childArray = prop.Value as JArray;
                if (childArray != null)
                {
                    foreach (var item in childArray)
                    {
                        var itemObj = item as JObject;
                        if (itemObj != null)
                            FindCaseInsensitiveDuplicates(itemObj, childContext + "[]", warnings);
                    }
                }
            }
        }

        static JObject GetObject(JObject parent, string name, string context, List<string> warnings)
        {
            JToken token;
            if (!TryGetProperty(parent, name, out token))
                return null;
            var obj = token as JObject;
            if (obj == null)
            {
                warnings.Add("Invalid '" + context + name + "' (expected JSON object); using defaults");
                return null;
            }
            return obj;
        }

        static bool TryGetProperty(JObject obj, string name, out JToken token)
        {
            JProperty found = null;
            foreach (var prop in obj.Properties())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    found = prop;
                    break;
                }
            }
            token = found != null ? found.Value : null;
            return found != null;
        }

        static string GetString(JObject parent, string name, string context, List<string> warnings, out bool present, out bool wrongType)
        {
            present = false;
            wrongType = false;
            JToken token;
            if (!TryGetProperty(parent, name, out token))
                return null;
            present = true;
            if (token == null || token.Type == JTokenType.Null)
                return string.Empty;
            if (token.Type != JTokenType.String)
            {
                wrongType = true;
                warnings.Add("Invalid '" + context + name + "' (expected string); using default");
                return null;
            }
            return (string)token;
        }

        static string NormalizePattern(string raw)
        {
            string pattern = (raw ?? string.Empty).Trim();
            if (pattern.Length == 0) return string.Empty;
            if (pattern == "*") return "*";
            if (pattern.StartsWith("CryptoRtd", StringComparison.OrdinalIgnoreCase))
                return "CryptoRtd" + pattern.Substring("CryptoRtd".Length);
            return "CryptoRtd." + pattern;
        }

        static CryptoConfig Load()
        {
            var result = new CryptoConfig();
            string path = ResolveConfigPath();
            result.ConfigPath = path;
            if (string.IsNullOrEmpty(path))
                return result;
            if (Directory.Exists(path))
            {
                result.Warnings.Add("Invalid config.json '" + RtdLog.SanitizeOneLine(path, 240) +
                    "': path is a directory; using defaults");
                return result;
            }
            if (!File.Exists(path))
                return result;
            result.ConfigFileFound = true;

            JObject root;
            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                using (var reader = new JsonTextReader(new StringReader(text)))
                {
                    reader.DateParseHandling = DateParseHandling.None;
                    var settings = new JsonLoadSettings
                    {
                        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                        CommentHandling = CommentHandling.Ignore,
                        LineInfoHandling = LineInfoHandling.Ignore
                    };
                    JToken token = JToken.ReadFrom(reader, settings);
                    root = token as JObject;
                    if (root == null)
                    {
                        result.Warnings.Add("Invalid config.json '" + RtdLog.SanitizeOneLine(path, 240) + "': root must be a JSON object; using defaults");
                        return result;
                    }
                }
            }
            catch (Exception ex)
            {
                result.Warnings.Add("Invalid config.json '" + RtdLog.SanitizeOneLine(path, 240) + "': " + RtdLog.ErrorText(ex) + "; using defaults");
                return result;
            }

            var duplicateWarnings = new List<string>();
            FindCaseInsensitiveDuplicates(root, "", duplicateWarnings);
            if (duplicateWarnings.Count > 0)
            {
                result.Warnings.AddRange(duplicateWarnings);
                return result;
            }

            CheckKeys(root, "config.json",
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "log", "binance", "historyRefreshSec", "conflateMs", "allowInvalidTls" }, result.Warnings);

            JToken refreshToken;
            if (TryGetProperty(root, "historyRefreshSec", out refreshToken))
            {
                bool valid = false;
                double number = 0;
                if (refreshToken != null &&
                    (refreshToken.Type == JTokenType.Integer || refreshToken.Type == JTokenType.Float) &&
                    double.TryParse(refreshToken.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
                    !double.IsNaN(number) && !double.IsInfinity(number) &&
                    number == Math.Floor(number) && number >= 1 && number <= 3600)
                {
                    result.HistoryRefreshSec = (int)number;
                    valid = true;
                }
                if (!valid)
                    result.Warnings.Add("Invalid 'historyRefreshSec' (expected integer 1..3600); using 10");
            }

            JToken conflateToken;
            if (TryGetProperty(root, "conflateMs", out conflateToken))
            {
                bool valid = false;
                double number = 0;
                if (conflateToken != null &&
                    (conflateToken.Type == JTokenType.Integer || conflateToken.Type == JTokenType.Float) &&
                    double.TryParse(conflateToken.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
                    !double.IsNaN(number) && !double.IsInfinity(number) &&
                    number == Math.Floor(number) && number >= MinConflateMs && number <= MaxConflateMs)
                {
                    result.ConflateMs = (int)number;
                    valid = true;
                }
                if (!valid)
                    result.Warnings.Add("Invalid 'conflateMs' (expected integer 0..5000); using 500");
            }

            JToken tlsToken;
            if (TryGetProperty(root, "allowInvalidTls", out tlsToken))
            {
                if (tlsToken != null && tlsToken.Type == JTokenType.Boolean)
                {
                    result.AllowInvalidTls = (bool)tlsToken;
                }
                else
                {
                    result.Warnings.Add("Invalid 'allowInvalidTls' (expected boolean true/false); using false");
                }
            }

            JObject log = GetObject(root, "log", "", result.Warnings);
            if (log != null)
            {
                CheckKeys(log, "log",
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "level", "levels", "directory", "nlogConfig" }, result.Warnings);

                bool present, wrongType;
                string level = GetString(log, "level", "log.", result.Warnings, out present, out wrongType);
                if (present && !wrongType)
                    result.LogLevelRaw = level ?? string.Empty;

                JToken levelsToken;
                if (TryGetProperty(log, "levels", out levelsToken))
                {
                    var levelsObj = levelsToken as JObject;
                    if (levelsObj == null)
                    {
                        result.Warnings.Add("Invalid 'log.levels' (expected JSON object); using defaults");
                    }
                    else
                    {
                        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        foreach (var prop in levelsObj.Properties())
                        {
                            string rawName = prop.Name;
                            if (string.IsNullOrWhiteSpace(rawName))
                            {
                                result.Warnings.Add("Invalid empty logger name in log.levels (ignored)");
                                continue;
                            }
                            if (prop.Value == null || prop.Value.Type != JTokenType.String)
                            {
                                result.Warnings.Add("Invalid level for logger '" + CleanKey(rawName) + "' in log.levels (expected string; ignored)");
                                continue;
                            }
                            string pattern = NormalizePattern(rawName);
                            if (pattern.Length == 0)
                            {
                                result.Warnings.Add("Invalid logger name '" + CleanKey(rawName) + "' in log.levels (ignored)");
                                continue;
                            }
                            if (!pattern.Equals("*", StringComparison.Ordinal) &&
                                pattern.IndexOf('*') < 0 && pattern.IndexOf('?') < 0)
                            {
                                bool known = false;
                                foreach (var k in KnownLoggers)
                                {
                                    if (string.Equals(pattern, "CryptoRtd." + k, StringComparison.OrdinalIgnoreCase))
                                    {
                                        known = true;
                                        break;
                                    }
                                }
                                if (!known)
                                    result.Warnings.Add("Unknown logger '" + CleanKey(rawName) + "' in log.levels (override applied anyway)");
                            }
                            int existing;
                            if (seen.TryGetValue(pattern, out existing))
                            {
                                result.Warnings.Add("Duplicate logger override '" + CleanKey(rawName) + "' in log.levels; last value wins");
                                result.LogLevelsRaw.RemoveAt(existing);
                                // Rebuild indices after removal
                                seen.Clear();
                                for (int i = 0; i < result.LogLevelsRaw.Count; i++)
                                    seen[result.LogLevelsRaw[i].Key] = i;
                            }
                            result.LogLevelsRaw.Add(new KeyValuePair<string, string>(pattern, (string)prop.Value));
                            seen[pattern] = result.LogLevelsRaw.Count - 1;
                        }
                    }
                }

                string dir = GetString(log, "directory", "log.", result.Warnings, out present, out wrongType);
                if (present && !wrongType)
                    result.LogDirectoryRaw = string.IsNullOrWhiteSpace(dir) ? null : dir.Trim();

                string nlog = GetString(log, "nlogConfig", "log.", result.Warnings, out present, out wrongType);
                if (present && !wrongType)
                    result.NlogConfigRaw = string.IsNullOrWhiteSpace(nlog) ? null : nlog.Trim();
            }

            JObject binance = GetObject(root, "binance", "", result.Warnings);
            if (binance != null)
            {
                CheckKeys(binance, "binance",
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "apiKey", "secret" }, result.Warnings);
                bool present, wrongType;
                string key = GetString(binance, "apiKey", "binance.", result.Warnings, out present, out wrongType);
                if (present && !wrongType)
                    result.BinanceApiKey = (key ?? string.Empty).Trim();
                string secret = GetString(binance, "secret", "binance.", result.Warnings, out present, out wrongType);
                if (present && !wrongType)
                    result.BinanceSecret = (secret ?? string.Empty).Trim();
                if ((result.BinanceApiKey.Length == 0) != (result.BinanceSecret.Length == 0))
                {
                    result.Warnings.Add("Incomplete binance credentials (apiKey/secret); credentials disabled");
                    result.BinanceApiKey = string.Empty;
                    result.BinanceSecret = string.Empty;
                }
            }

            return result;
        }
    }
}
