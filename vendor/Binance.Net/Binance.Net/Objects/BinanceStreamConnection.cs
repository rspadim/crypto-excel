using System;
using System.Threading;
using System.Threading.Tasks;
using CryptoExchange.Net.Interfaces;

namespace Binance.Net.Objects
{
    internal class BinanceStream
    {
        internal bool TryReconnect { get; set; } = true;
        internal bool Reconnecting { get; set; }
        internal int CloseVersion { get; set; }
        internal string Url { get; set; }
        internal Action<string> MessageHandler { get; set; }
        internal CancellationTokenSource ReconnectCts { get; } = new CancellationTokenSource();
        public IWebsocket Socket { get; set; }
        public BinanceStreamSubscription StreamResult { get; set; }

        internal void StopReconnect()
        {
            try { ReconnectCts.Cancel(); } catch { }
        }

        public async Task Close()
        {
            TryReconnect = false;
            StopReconnect();
            await Socket.Close();
        }
    }
}
