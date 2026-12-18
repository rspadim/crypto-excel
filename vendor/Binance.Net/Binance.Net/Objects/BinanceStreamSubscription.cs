using System;

namespace Binance.Net.Objects
{
    /// <summary>
    /// Terminal/protocol error raised by the stream subscription. A local socket
    /// error that is still handled by the reconnect loop is forwarded as the
    /// original exception; deserialization/error frames and exhausted reconnect
    /// attempts use this exception type.
    /// </summary>
    public class BinanceStreamException : Exception
    {
        public BinanceStreamException(string message) : base(message) { }
        public BinanceStreamException(string message, Exception innerException) : base(message, innerException) { }
    }

    public class BinanceStreamSubscription
    {
        /// <summary>
        /// Event when the socket is closed
        /// </summary>
        public event Action Closed;

        /// <summary>
        /// Event when an error occures on the socket
        /// </summary>
        public event Action<Exception> Error;

        internal int StreamId { get; set; }

        internal void InvokeClosed()
        {
            try { Closed?.Invoke(); } catch { }
        }

        internal void InvokeError(Exception ex)
        {
            try { Error?.Invoke(ex); } catch { }
        }
    }
}
