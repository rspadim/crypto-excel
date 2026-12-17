using System;
using System.Collections.Generic;

namespace CryptoRtdXll
{
    /// <summary>
    /// Small thread-safe time-window throttle for repetitive WARN/ERROR logs
    /// (invalid-cell storms, WebSocket outages/rate limits). Keys are pruned and
    /// the dictionary is bounded so bursty user input cannot grow it indefinitely.
    /// </summary>
    internal static class LogThrottle
    {
        sealed class Slot
        {
            public DateTime NextUtc;
            public DateTime LastUtc;
        }

        const int MaxKeys = 256;
        static readonly object Sync = new object();
        static readonly Dictionary<string, Slot> Slots = new Dictionary<string, Slot>(StringComparer.Ordinal);

        internal static bool Allow(string key, int windowMs)
        {
            if (string.IsNullOrEmpty(key)) key = "default";
            if (windowMs < 1) windowMs = 1000;
            lock (Sync)
            {
                DateTime now = DateTime.UtcNow;
                Slot slot;
                if (Slots.TryGetValue(key, out slot) && now < slot.NextUtc)
                {
                    slot.LastUtc = now;
                    return false;
                }
                if (!Slots.ContainsKey(key) && Slots.Count >= MaxKeys)
                {
                    var expired = new List<string>();
                    foreach (var pair in Slots)
                    {
                        if (now >= pair.Value.NextUtc) expired.Add(pair.Key);
                    }
                    foreach (var k in expired) Slots.Remove(k);
                    if (!Slots.ContainsKey(key) && Slots.Count >= MaxKeys)
                    {
                        string oldestKey = null;
                        DateTime oldest = DateTime.MaxValue;
                        foreach (var pair in Slots)
                        {
                            if (pair.Value.LastUtc < oldest)
                            {
                                oldest = pair.Value.LastUtc;
                                oldestKey = pair.Key;
                            }
                        }
                        if (oldestKey != null) Slots.Remove(oldestKey);
                    }
                }
                Slots[key] = new Slot { NextUtc = now.AddMilliseconds(windowMs), LastUtc = now };
                return true;
            }
        }

        internal static void ResetForTests()
        {
            lock (Sync) { Slots.Clear(); }
        }
    }
}
