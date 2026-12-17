using System;
using System.Globalization;
using System.IO;
using System.Threading;
using ExcelDna.Integration;
using CryptoRtdXll;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static void TestLiveNetwork()
        {
            Console.WriteLine("=== LIVE optional tests (Binance network) ===");
            try
            {
                string cfgDir = NewTempDir("live-cfg");
                string cfg = Path.Combine(cfgDir, "config.json");
                WriteConfig(cfg, ConfigJson(Path.Combine(cfgDir, "logs"), "Info", null, null, 5));
                ApplyRtdLogConfig(cfg);
                SetAdapterConfig(cfg);
                CryptoFunctions.FetchOverrideForTests = null;
                CryptoFunctions.UtcNowForTests = null;
                CryptoFunctions.ResetCacheForTests();
                var oldCulture = Thread.CurrentThread.CurrentCulture;
                Thread.CurrentThread.CurrentCulture = new CultureInfo("pt-BR");
                object result = null;
                try
                {
                    result = CryptoFunctions.CRYPTORTD_HISTORY("BTCUSDT", 2);
                }
                catch { }
                Thread.CurrentThread.CurrentCulture = oldCulture;
                var matrix = result as object[,];
                if (matrix == null)
                {
                    Skip("live CRYPTORTD_HISTORY network", "offline or Binance API unavailable (result=" + (result == null ? "null" : result.ToString()) + ")");
                    return;
                }
                Check("live CRYPTORTD_HISTORY returns table header/types/rows",
                    matrix.GetLength(0) >= 2 && matrix.GetLength(1) == 7 &&
                    (string)matrix[0, 0] == "SYMBOL" && (string)matrix[0, 1] == "TRADE_ID" &&
                    (string)matrix[0, 2] == "PRICE" && (string)matrix[0, 3] == "QUANTITY" &&
                    isNum(matrix[1, 2]) && isNum(matrix[1, 3]),
                    "rows=" + matrix.GetLength(0) + " price=" + matrix[1, 2]);
                long before = CryptoFunctions.RequestCount;
                var again = CryptoFunctions.CRYPTORTD_HISTORY_VOLATILE("BTCUSDT", 2);
                Check("live CRYPTORTD_HISTORY_VOLATILE shares cooldown cache",
                    again is object[,] && CryptoFunctions.RequestCount == before,
                    "reqBefore=" + before + " reqAfter=" + CryptoFunctions.RequestCount);
            }
            catch (Exception ex)
            {
                Skip("live network test", "exception: " + RtdLog.ErrorText(ex));
            }
        }

        static bool isNum(object value)
        {
            return value is decimal || value is double || value is int || value is long;
        }
    }
}
