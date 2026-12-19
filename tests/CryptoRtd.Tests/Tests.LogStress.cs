using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using CryptoRtdXll;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        /// <summary>
        /// Worker mode used by tests/Test-LogRotationStress.ps1. The worker uses
        /// the real RtdLog/NLog FileTarget configured by the shared JSON file and
        /// writes uniquely stamped INFO lines to force 10 MB multi-process rotation.
        /// Optional soakSeconds makes the worker write for that many seconds (up to
        /// the supplied lines cap) and report the actual written count.
        /// </summary>
        public static int RunLogStressWorker(string[] args)
        {
            try
            {
                if (args.Length < 5) return 2;
                string configPath = args[1];
                int workerId = int.Parse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture);
                int lines = int.Parse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture);
                int padBytes = int.Parse(args[4], NumberStyles.Integer, CultureInfo.InvariantCulture);
                int soakSeconds = args.Length >= 6 ? int.Parse(args[5], NumberStyles.Integer, CultureInfo.InvariantCulture) : 0;
                if (lines < 1 || padBytes < 1 || padBytes > 2000 || soakSeconds < 0) return 2;

                RtdLog.SetConfigPathForTests(configPath);
                var logger = RtdLog.For("Stress");
                string pad = new string((char)('A' + (workerId % 26)), padBytes);
                int written = 0;
                var sw = Stopwatch.StartNew();
                if (soakSeconds > 0)
                {
                    long limitMs = soakSeconds * 1000L;
                    while (sw.ElapsedMilliseconds < limitMs && written < lines)
                    {
                        written++;
                        logger.Info("STRESS|w={0}|seq={1:D6}|pad={2}", workerId, written, pad);
                        if ((written % 25) == 0) Thread.Sleep(1);
                    }
                }
                else
                {
                    for (int i = 1; i <= lines; i++)
                    {
                        written = i;
                        logger.Info("STRESS|w={0}|seq={1:D6}|pad={2}", workerId, i, pad);
                    }
                }
                RtdLog.Flush();
                string logFile = RtdLog.LogFile;
                RtdLog.Shutdown();
                sw.Stop();
                using (var p = Process.GetCurrentProcess())
                {
                    Console.WriteLine("LOG_STRESS_WORKER w={0} lines={1} pad={2} ms={3} pid={4} log={5} peakws={6} ws={7} handles={8}",
                        workerId, written, padBytes, sw.ElapsedMilliseconds, p.Id, logFile,
                        p.PeakWorkingSet64, p.WorkingSet64, p.HandleCount);
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("LOG_STRESS_WORKER_ERROR " + ex);
                return 1;
            }
        }
    }
}
