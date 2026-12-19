using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using CryptoRtdXll;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        public static int Main(string[] args)
        {
            if (args.Length > 0 && string.Equals(args[0], "--log-stress-worker", StringComparison.OrdinalIgnoreCase))
                return RunLogStressWorker(args);
            bool live = args.Any(a => string.Equals(a, "--live", StringComparison.OrdinalIgnoreCase));
            bool offline = args.Any(a => string.Equals(a, "--offline", StringComparison.OrdinalIgnoreCase)) || !live;
            try
            {
                int minWorker, minIo;
                ThreadPool.GetMinThreads(out minWorker, out minIo);
                if (minWorker < 64 || minIo < 64)
                    ThreadPool.SetMinThreads(Math.Max(minWorker, 64), Math.Max(minIo, 64));
            }
            catch { }
            _baseDir = Path.Combine(Path.GetTempPath(), "CryptoRtdTests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(_baseDir);
            Console.WriteLine("Test work dir: " + _baseDir);

            // Isolated default config for all tests (never touch user's %LOCALAPPDATA%\CryptoRtd).
            string mainConfig = InitialConfigPath();
            string mainLogDir = Path.Combine(_baseDir, "main-logs");
            WriteConfig(mainConfig, ConfigJson(mainLogDir, "Info", null, null, 7));
            ApplyRtdLogConfig(mainConfig);
            SetAdapterConfig(mainConfig);

            try
            {
                if (offline)
                {
                    TestConfigParsing();
                    TestConflationAndTlsPolicy();
                    ApplyRtdLogConfig(mainConfig);
                    SetAdapterConfig(mainConfig);
                    TestRtdLogConfigAndReinit();
                    ApplyRtdLogConfig(mainConfig);
                    SetAdapterConfig(mainConfig);
                    TestUdfAttributesAndTable();
                    TestUdfContentionAndCache();
                    TestUdfCacheTtlPruneAndTimeout();
                    TestUdfGlobalFetchLimitsAndCompaction();
                    TestUdfBackpressureDoesNotPoisonCache();
                    TestNLogRotationSmoke();
                    TestSymbolValidationAsyncSingleFlightAndConcurrency();
                    TestCultureAndSubscriptionManager();
                    TestFuturesHandlers();
                    TestFuturesErrorCloseUnknownFrames();
                    TestSpotHandlersAndPartialPayloads();
                    TestLegacy24HPartialPayload();
                    TestCoinbaseHandlersAndErrors();
                    TestCoinbaseIdleDisconnectReconnectStress();
                    TestCoinbaseLazyAndAttempts();
                    TestStreamLimitsAndCircuit();
                    TestStreamShutdownWithPendingConnect();
                    TestServerValidationAndReuse();
                    TestClockIsolatedRefresh();
                    TestHistoryScalarDecode();
                    TestDriftPeriodicAndError();
                    TestSpotDedupAndNonexistentSymbol();
                    TestFuturesBookDepthAndRawThrottle();
                    TestVendorReconnectLoopAndShutdown();
                    TestVendorWsServerReconnect();
                    TestSpotAdapterReconnectAndTerminalErrors();
                    TestFuturesSilentStreamStaysPending();
                    TestSymbolValidationCacheTimeoutAndRetries();
                    TestUdfBuildTableInvariantAndMalformed();
                    TestUdfLimitNumericTypesAndHeaderOnly();
                    TestUdfHttpLoopback();
                    TestRtdLogSanitizationAndWriter();
                    TestNLogExternalWrappersRelativeFallback();
                    TestConfigEdgesAndThrottle();
                    TestUdfCacheErrorAndRateLimitEdges();
                    TestServerValidationEdges();
                    TestBaseSocketDisposeNonBlocking();
                    TestWebSocketConnectTimeoutAndPendingDisconnect();
                    TestWebSocketAndVendorDispose();
                }
                if (live)
                {
                    TestLiveNetwork();
                }
            }
            catch (Exception ex)
            {
                _failures++;
                Console.WriteLine("FAIL unhandled test exception: " + ex);
            }
            finally
            {
                try { RtdLog.Shutdown(); } catch { }
            }

            Console.WriteLine("SUMMARY PASS=" + _passes + " FAIL=" + _failures + " SKIP=" + _skips);
            try { Directory.Delete(_baseDir, true); } catch { }
            return _failures == 0 ? 0 : 1;
        }
    }
}
