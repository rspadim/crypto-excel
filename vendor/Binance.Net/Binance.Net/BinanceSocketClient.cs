using Binance.Net.Converters;
using Binance.Net.Objects;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using CryptoExchange.Net;
using CryptoExchange.Net.Authentication;
using CryptoExchange.Net.Implementation;
using CryptoExchange.Net.Interfaces;
using CryptoExchange.Net.Logging;

namespace Binance.Net
{
    /// <summary>
    /// Client providing access to the Binance websocket Api
    /// </summary>
    public class BinanceSocketClient : ExchangeClient
    {
        #region fields
        private static BinanceSocketClientOptions defaultOptions = new BinanceSocketClientOptions();

        private string baseWebsocketAddress;
        private string baseWebsocketCombinedAddress;
        private ReconnectBehaviour reconnectBehaviour;
        private TimeSpan reconnectInterval;
        private int maxReconnectAttempts = 5;
        private const int MinReconnectIntervalMs = 10;
        private const int MaxReconnectBackoffMs = 30000;

        private readonly List<BinanceStream> sockets = new List<BinanceStream>();
        private bool disposed;

        private int lastStreamId;
        private readonly object streamIdLock = new object();
        private SslProtocols protocols = SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls;

        private const string DepthStreamEndpoint = "@depth";
        private const string KlineStreamEndpoint = "@kline";
        private const string TradesStreamEndpoint = "@trade";
        private const string AggregatedTradesStreamEndpoint = "@aggTrade";
        private const string SymbolTickerStreamEndpoint = "@ticker";
        private const string AllSymbolTickerStreamEndpoint = "!ticker@arr";
        private const string PartialBookDepthStreamEndpoint = "@depth";

        private const string AccountUpdateEvent = "outboundAccountInfo";
        private const string ExecutionUpdateEvent = "executionReport";
        #endregion

        #region properties
        public IWebsocketFactory SocketFactory { get; set; } = new WebsocketFactory();
        #endregion

        #region constructor/destructor

        /// <summary>
        /// Create a new instance of BinanceSocketClient with default options
        /// </summary>
        public BinanceSocketClient() : this(defaultOptions)
        {
        }

        /// <summary>
        /// Create a new instance of BinanceSocketClient using provided options
        /// </summary>
        /// <param name="options">The options to use for this client</param>
        public BinanceSocketClient(BinanceSocketClientOptions options) : base(options, options.ApiCredentials == null ? null : new BinanceAuthenticationProvider(options.ApiCredentials))
        {
            Configure(options);
        }
        #endregion 

        #region methods
        /// <summary>
        /// Set the default options to be used when creating new socket clients
        /// </summary>
        /// <param name="options"></param>
        public static void SetDefaultOptions(BinanceSocketClientOptions options)
        {
            defaultOptions = options;
        }

        /// <summary>
        /// Set the API key and secret
        /// </summary>
        /// <param name="apiKey">The api key</param>
        /// <param name="apiSecret">The api secret</param>
        public void SetApiCredentials(string apiKey, string apiSecret)
        {
            SetAuthenticationProvider(new BinanceAuthenticationProvider(new ApiCredentials(apiKey, apiSecret)));
        }

        /// <summary>
        /// Synchronized version of the <see cref="SubscribeToKlineStreamAsync"/> method
        /// </summary>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToKlineStream(string symbol, KlineInterval interval, Action<BinanceStreamKlineData> onMessage) => SubscribeToKlineStreamAsync(symbol, interval, onMessage).Result;

        /// <summary>
        /// Subscribes to the candlestick update stream for the provided symbol
        /// </summary>
        /// <param name="symbol">The symbol</param>
        /// <param name="interval">The interval of the candlesticks</param>
        /// <param name="onMessage">The event handler for the received data</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToKlineStreamAsync(string symbol, KlineInterval interval, Action<BinanceStreamKlineData> onMessage) => await SubscribeToKlineStreamAsync(new string[] { symbol }, interval, onMessage).ConfigureAwait(false);


        /// <summary>
        /// Synchronized version of the <see cref="SubscribeToKlineStreamAsync"/> method
        /// </summary>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToKlineStream(string[] symbols, KlineInterval interval, Action<BinanceStreamKlineData> onMessage) => SubscribeToKlineStreamAsync(symbols, interval, onMessage).Result;

        /// <summary>
        /// Subscribes to the candlestick update stream for the provided symbols
        /// </summary>
        /// <param name="symbols">The symbols</param>
        /// <param name="interval">The interval of the candlesticks</param>
        /// <param name="onMessage">The event handler for the received data</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToKlineStreamAsync(string[] symbols, KlineInterval interval, Action<BinanceStreamKlineData> onMessage)
        {
            symbols = symbols.Select(a => Uri.EscapeDataString(a.ToLowerInvariant()) + KlineStreamEndpoint + "_" + JsonConvert.SerializeObject(interval, new KlineIntervalConverter(false))).ToArray();
            return await SubscribeCombined(String.Join("/", symbols), onMessage).ConfigureAwait(false);
        }

        /// <summary>
        /// Synchronized version of the <see cref="SubscribeToDepthStreamAsync"/> method
        /// </summary>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToDepthStream(string symbol, Action<BinanceStreamDepth> onMessage) => SubscribeToDepthStreamAsync(symbol, onMessage).Result;

        /// <summary>
        /// Subscribes to the depth update stream for the provided symbol
        /// </summary>
        /// <param name="symbol">The symbol</param>
        /// <param name="onMessage">The event handler for the received data</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToDepthStreamAsync(string symbol, Action<BinanceStreamDepth> onMessage) => await SubscribeToDepthStreamAsync(new string[] { symbol }, onMessage).ConfigureAwait(false);

        /// <summary>
        /// Synchronized version of the <see cref="SubscribeToDepthStreamAsync"/> method
        /// </summary>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToDepthStream(string[] symbol, Action<BinanceStreamDepth> onMessage) => SubscribeToDepthStreamAsync(symbol, onMessage).Result;

        /// <summary>
        /// Subscribes to the depth update stream for the provided symbols
        /// </summary>
        /// <param name="symbols">The symbols</param>
        /// <param name="onMessage">The event handler for the received data</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToDepthStreamAsync(string[] symbols, Action<BinanceStreamDepth> onMessage)
        {
            symbols = symbols.Select(a => Uri.EscapeDataString(a.ToLowerInvariant()) + DepthStreamEndpoint).ToArray();
            return await SubscribeCombined(String.Join("/", symbols), onMessage).ConfigureAwait(false);
        }

        /// <summary>
        /// Synchronized version of the <see cref="SubscribeToAggregatedTradesStreamAsync"/> method
        /// </summary>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToAggregatedTradesStream(string symbol, Action<BinanceStreamAggregatedTrade> onMessage) => SubscribeToAggregatedTradesStreamAsync(symbol, onMessage).Result;

        /// <summary>
        /// Subscribes to the aggregated trades update stream for the provided symbol
        /// </summary>
        /// <param name="symbol">The symbol</param>
        /// <param name="onMessage">The event handler for the received data</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToAggregatedTradesStreamAsync(string symbol, Action<BinanceStreamAggregatedTrade> onMessage) => await SubscribeToAggregatedTradesStreamAsync(new string[] { symbol }, onMessage).ConfigureAwait(false);

        /// <summary>
        /// Synchronized version of the <see cref="SubscribeToAggregatedTradesStreamAsync"/> method
        /// </summary>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToAggregatedTradesStream(string[] symbols, Action<BinanceStreamAggregatedTrade> onMessage) => SubscribeToAggregatedTradesStreamAsync(symbols, onMessage).Result;
        
        /// <summary>
        /// Subscribes to the aggregated trades update stream for the provided symbols
        /// </summary>
        /// <param name="symbols">The symbols</param>
        /// <param name="onMessage">The event handler for the received data</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToAggregatedTradesStreamAsync(string[] symbols, Action<BinanceStreamAggregatedTrade> onMessage)
        {
            symbols = symbols.Select(a => Uri.EscapeDataString(a.ToLowerInvariant()) + AggregatedTradesStreamEndpoint).ToArray();
            return await SubscribeCombined(String.Join("/", symbols), onMessage).ConfigureAwait(false);
        }

        /// <summary>
        /// Synchronized version of the <see cref="SubscribeToTradesStreamAsync"/> method
        /// </summary>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToTradesStream(string symbol, Action<BinanceStreamTrade> onMessage) => SubscribeToTradesStreamAsync(symbol, onMessage).Result;

        /// <summary>
        /// Subscribes to the trades update stream for the provided symbol
        /// </summary>
        /// <param name="symbol">The symbol</param>
        /// <param name="onMessage">The event handler for the received data</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToTradesStreamAsync(string symbol, Action<BinanceStreamTrade> onMessage) => await SubscribeToTradesStreamAsync(new string[] { symbol }, onMessage).ConfigureAwait(false);

        /// <summary>
        /// Synchronized version of the <see cref="SubscribeToCombinedTradesStreamAsync"/> method
        /// </summary>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToTradesStream(string[] symbols, Action<BinanceStreamTrade> onMessage) => SubscribeToTradesStreamAsync(symbols, onMessage).Result;

        /// <summary>
        /// Subscribes to the trades update stream for the provided symbols
        /// </summary>
        /// <param name="symbols">The symbols</param>
        /// <param name="onMessage">The event handler for the received data</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToTradesStreamAsync(string[] symbols, Action<BinanceStreamTrade> onMessage)
        {
            symbols = symbols.Select(a => Uri.EscapeDataString(a.ToLowerInvariant()) + TradesStreamEndpoint).ToArray();
            return await SubscribeCombined(String.Join("/", symbols), onMessage).ConfigureAwait(false);
        }

        /// <summary>
        /// Synchronized version of the <see cref="SubscribeToSymbolTickerAsync"/> method
        /// </summary>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToSymbolTicker(string symbol, Action<BinanceStreamTick> onMessage) => SubscribeToSymbolTickerAsync(symbol, onMessage).Result;

        /// <summary>
        /// Subscribes to ticker updates stream for a specific symbol
        /// </summary>
        /// <param name="symbol">The symbol to subscribe to</param>
        /// <param name="onMessage">The event handler for the received data</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToSymbolTickerAsync(string symbol, Action<BinanceStreamTick> onMessage)
        {
            symbol = symbol.ToLowerInvariant();
            return await Subscribe(baseWebsocketAddress + Uri.EscapeDataString(symbol) + SymbolTickerStreamEndpoint, onMessage).ConfigureAwait(false);
        }

        /// <summary>
        /// Synchronized version of the <see cref="SubscribeToAllSymbolTickerAsync"/> method
        /// </summary>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToAllSymbolTicker(Action<BinanceStreamTick[]> onMessage) => SubscribeToAllSymbolTickerAsync(onMessage).Result;

        /// <summary>
        /// Subscribes to ticker updates stream for all symbols
        /// </summary>
        /// <param name="onMessage">The event handler for the received data</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToAllSymbolTickerAsync(Action<BinanceStreamTick[]> onMessage)
        {
            return await Subscribe(baseWebsocketAddress + AllSymbolTickerStreamEndpoint, onMessage).ConfigureAwait(false);
        }

        /// <summary>
        /// Synchronized version of the <see cref="SubscribeToPartialBookDepthStreamAsync"/> method
        /// </summary>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToPartialBookDepthStream(string symbol, int levels, Action<BinanceStreamOrderBook> onMessage) => SubscribeToPartialBookDepthStreamAsync(symbol, levels, onMessage).Result;

        /// <summary>
        /// Subscribes to the depth updates for the provided symbol
        /// </summary>
        /// <param name="symbol">The symbol to subscribe on</param>
        /// <param name="levels">The amount of entries to be returned in the update</param>
        /// <param name="onMessage">The event handler for the received data</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToPartialBookDepthStreamAsync(string symbol, int levels, Action<BinanceStreamOrderBook> onMessage) => await SubscribeToPartialBookDepthStreamAsync(new string[] { symbol }, levels, onMessage).ConfigureAwait(false);

        /// <summary>
        /// Synchronized verion of the <see cref="SubscribeToCombinedPartialBookDepthStreamAsync(string[], int, Action{BinanceCombinedOrderBook})"/> method
        /// </summary>
        /// <param name="symbols"></param>
        /// <param name="levels"></param>
        /// <param name="onMessage"></param>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToPartialBookDepthStream(string[] symbols, int levels, Action<BinanceStreamOrderBook> onMessage) => SubscribeToPartialBookDepthStreamAsync(symbols, levels, onMessage).Result;

        /// <summary>
        /// Subscribes to the depth updates for the provided symbols
        /// </summary>
        /// <param name="symbols">The symbols to subscribe on</param>
        /// <param name="levels">The amount of entries to be returned in the update of each symbol</param>
        /// <param name="onMessage">The event handler for the received data</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToPartialBookDepthStreamAsync(string[] symbols, int levels, Action<BinanceStreamOrderBook> onMessage)
        {
            symbols = symbols.Select(a => Uri.EscapeDataString(a.ToLowerInvariant()) + PartialBookDepthStreamEndpoint + levels).ToArray();
            var socketResult = await CreateSocket(baseWebsocketCombinedAddress + "stream?streams=" + String.Join("/", symbols)).ConfigureAwait(false);
            if (!socketResult.Success)
                return new CallResult<BinanceStreamSubscription>(null, socketResult.Error);

            socketResult.Data.MessageHandler = (msg) =>
            {
                log.Write(LogVerbosity.Debug, $"Data received on sub of {typeof(BinanceStreamOrderBook)}: " + msg);
                if (TryReportErrorFrame(socketResult.Data, msg)) return;
                var result = Deserialize<BinanceCombinedStream<BinanceStreamOrderBook>>(msg, false);
                if (result.Success)
                {
                    var stream = result.Data.Stream;
                    var symbol = stream.Split(new[] { '@' })[0];
                    result.Data.Data.Symbol = symbol;
                    onMessage?.Invoke(result.Data.Data);
                }
                else
                    ReportProtocolError(socketResult.Data, $"Couldn't deserialize data received from combined stream of type {typeof(BinanceStreamOrderBook)}: " + result.Error);
            };

            log.Write(LogVerbosity.Info, "Started combined stream of type " + typeof(BinanceStreamOrderBook));
            return new CallResult<BinanceStreamSubscription>(socketResult.Data.StreamResult, null);
        }

        /// <summary>
        /// Synchronized version of the <see cref="SubscribeToUserStreamAsync"/> method
        /// </summary>
        /// <returns></returns>
        public CallResult<BinanceStreamSubscription> SubscribeToUserStream(string listenKey, Action<BinanceStreamAccountInfo> onAccountInfoMessage, Action<BinanceStreamOrderUpdate> onOrderUpdateMessage) => SubscribeToUserStreamAsync(listenKey, onAccountInfoMessage, onOrderUpdateMessage).Result;

        /// <summary>
        /// Subscribes to the account update stream. Prior to using this, the <see cref="BinanceClient.StartUserStream"/> method should be called.
        /// </summary>
        /// <param name="listenKey">Listen key retrieved by the StartUserStream method</param>
        /// <param name="onAccountInfoMessage">The event handler for whenever an account info update is received</param>
        /// <param name="onOrderUpdateMessage">The event handler for whenever an order status update is received</param>
        /// <returns>A stream subscription. This stream subscription can be used to be notified when the socket is closed and can close this specific stream 
        /// using the <see cref="UnsubscribeFromStream(BinanceStreamSubscription)"/> method</returns>
        public async Task<CallResult<BinanceStreamSubscription>> SubscribeToUserStreamAsync(string listenKey, Action<BinanceStreamAccountInfo> onAccountInfoMessage, Action<BinanceStreamOrderUpdate> onOrderUpdateMessage)
        {
            if (string.IsNullOrEmpty(listenKey))
                return new CallResult<BinanceStreamSubscription>(null, new ArgumentError("ListenKey must be provided"));

            return await CreateUserStream(listenKey, onAccountInfoMessage, onOrderUpdateMessage).ConfigureAwait(false);
        }

        /// <summary>
        /// Unsubscribes from a stream
        /// </summary>
        /// <param name="streamSubscription">The stream subscription received by subscribing</param>
        public void UnsubscribeFromStream(BinanceStreamSubscription streamSubscription)
        {
            if (streamSubscription == null)
                return;
            BinanceStream target;
            lock (sockets)
            {
                target = sockets.SingleOrDefault(s => s.StreamResult.StreamId == streamSubscription.StreamId);
                if (target != null)
                {
                    target.TryReconnect = false;
                    try { target.StopReconnect(); } catch { }
                    sockets.Remove(target);
                }
            }
            if (target != null)
            {
                Task.Run(async () =>
                {
                    try { await target.Socket.Close().ConfigureAwait(false); }
                    catch { }
                    finally
                    {
                        try { target.Socket.Dispose(); } catch { }
                    }
                });
            }
        }

        /// <summary>
        /// Unsubscribes from all streams
        /// </summary>
        public void UnsubscribeAllStreams()
        {
            Dispose();
        }

        /// <summary>
        /// Dispose this instance
        /// </summary>
        public override void Dispose()
        {
            log.Write(LogVerbosity.Info, "Disposing socket client, closing sockets");
            List<BinanceStream> list;
            lock (sockets)
            {
                disposed = true;
                list = sockets.ToList();
                sockets.Clear();
            }
            foreach (var s in list)
            {
                try { s.TryReconnect = false; } catch { }
                try { s.Reconnecting = false; } catch { }
                try { s.StopReconnect(); } catch { }
                try { s.Socket?.Dispose(); } catch { }
                try { s.StreamResult?.InvokeClosed(); } catch { }
            }
        }

        private async Task<CallResult<BinanceStreamSubscription>> Subscribe<T>(string url, Action<T> onMessage) where T: class
        {
            var socketResult = await CreateSocket(url).ConfigureAwait(false);
            if (!socketResult.Success)
                return new CallResult<BinanceStreamSubscription>(null, socketResult.Error);

            socketResult.Data.MessageHandler = (msg) =>
            {
                log.Write(LogVerbosity.Debug, $"Data received on sub of {typeof(T)}: " + msg);
                if (TryReportErrorFrame(socketResult.Data, msg)) return;
                var result = Deserialize<T>(msg, false);
                if (result.Success)
                    onMessage?.Invoke(result.Data);
                else
                    ReportProtocolError(socketResult.Data, $"Couldn't deserialize data received from {typeof(T)} stream: " + result.Error);
            };

            log.Write(LogVerbosity.Info, $"Started stream for {typeof(T)}");
            return new CallResult<BinanceStreamSubscription>(socketResult.Data.StreamResult, null);
        }

        private async Task<CallResult<BinanceStreamSubscription>> SubscribeCombined<T>(string streams, Action<T> onMessage)
        {
            var socketResult = await CreateSocket(baseWebsocketCombinedAddress + "stream?streams=" + streams).ConfigureAwait(false);
            if (!socketResult.Success)
                return new CallResult<BinanceStreamSubscription>(null, socketResult.Error);

            socketResult.Data.MessageHandler = (msg) =>
            {
                log.Write(LogVerbosity.Debug, $"Data received on sub of {typeof(T)}: " + msg);
                if (TryReportErrorFrame(socketResult.Data, msg)) return;
                var result = Deserialize<BinanceCombinedStream<T>>(msg, false);
                if (result.Success)
                    onMessage?.Invoke(result.Data.Data);
                else
                    ReportProtocolError(socketResult.Data, $"Couldn't deserialize data received from combined stream of type {typeof(T)}: " + result.Error);
            };

            log.Write(LogVerbosity.Info, "Started combined stream of type " + typeof(T));
            return new CallResult<BinanceStreamSubscription>(socketResult.Data.StreamResult, null);
        }

        private async Task<CallResult<BinanceStreamSubscription>> CreateUserStream(string listenKey, Action<BinanceStreamAccountInfo> onAccountInfoMessage, Action<BinanceStreamOrderUpdate> onOrderUpdateMessage)
        {
            var socketResult = await CreateSocket(baseWebsocketAddress + listenKey).ConfigureAwait(false);
            if (!socketResult.Success)
                return new CallResult<BinanceStreamSubscription>(null, socketResult.Error);

            socketResult.Data.MessageHandler = (msg) =>
            {
                if (TryReportErrorFrame(socketResult.Data, msg)) return;
                if (msg.Contains(AccountUpdateEvent))
                {
                    var result = Deserialize<BinanceStreamAccountInfo>(msg, false);
                    if (result.Success)
                        onAccountInfoMessage?.Invoke(result.Data);
                    else
                        ReportProtocolError(socketResult.Data, "Couldn't deserialize data received from account stream: " + result.Error);
                }
                else if (msg.Contains(ExecutionUpdateEvent))
                {
                    log.Write(LogVerbosity.Debug, msg);
                    var result = Deserialize<BinanceStreamOrderUpdate>(msg, false);
                    if (result.Success)
                        onOrderUpdateMessage?.Invoke(result.Data);
                    else
                        ReportProtocolError(socketResult.Data, "Couldn't deserialize data received from order stream: " + result.Error);
                }
            };

            log.Write(LogVerbosity.Info, "User stream started");
            return new CallResult<BinanceStreamSubscription>(socketResult.Data.StreamResult, null);
        }

        private async Task<CallResult<BinanceStream>> CreateSocket(string url)
        {
            try
            {
                lock (sockets)
                {
                    if (disposed)
                        return new CallResult<BinanceStream>(null, new CantConnectError());
                }
                var socket = SocketFactory.CreateWebsocket(log, url);
                var socketObject = new BinanceStream() { Url = url, StreamResult = new BinanceStreamSubscription() { StreamId = NextStreamId() } };
                AttachSocket(socketObject, socket);
                var connected = await socket.Connect().ConfigureAwait(false);
                if (!connected)
                {
                    log.Write(LogVerbosity.Error, "Couldn't open socket stream");
                    try { socket.Dispose(); } catch { }
                    return new CallResult<BinanceStream>(null, new CantConnectError());
                }

                log.Write(LogVerbosity.Debug, "Socket connection established");

                bool rejected = false;
                lock (sockets)
                {
                    if (disposed)
                        rejected = true;
                    else
                        sockets.Add(socketObject);
                }
                if (rejected)
                {
                    try { socketObject.TryReconnect = false; } catch { }
                    try { socketObject.StopReconnect(); } catch { }
                    try { socket.Dispose(); } catch { }
                    log.Write(LogVerbosity.Info, "Socket client disposed while connecting; socket closed");
                    return new CallResult<BinanceStream>(null, new CantConnectError());
                }
                return new CallResult<BinanceStream>(socketObject, null);
            }
            catch (Exception e)
            {
                var errorMessage = $"Couldn't open socket stream: {e.Message}";
                log.Write(LogVerbosity.Error, errorMessage);
                return new CallResult<BinanceStream>(null, new CantConnectError());
            }
        }

        private void Configure(BinanceSocketClientOptions options)
        {
            baseWebsocketAddress = options.BaseSocketAddress;
            baseWebsocketCombinedAddress = options.BaseSocketCombinedAddress;
            reconnectBehaviour = options.ReconnectTryBehaviour;
            reconnectInterval = options.ReconnectTryInterval;
            maxReconnectAttempts = options.MaxReconnectAttempts;
        }

        private void Socket_OnOpen()
        {
            log.Write(LogVerbosity.Debug, "Socket opened");
        }

        private void Socket_OnError(Exception e)
        {
            log.Write(LogVerbosity.Error, $"Socket error {e?.Message}");
        }

        private void AttachSocket(BinanceStream stream, IWebsocket socket)
        {
            stream.Socket = socket;
            socket.SetEnabledSslProtocols(protocols);
            socket.OnClose += () => Socket_OnClose(stream, socket);
            socket.OnError += Socket_OnError;
            socket.OnError += ex => { try { stream.StreamResult?.InvokeError(ex); } catch { } };
            socket.OnOpen += Socket_OnOpen;
            socket.OnMessage += msg =>
            {
                try
                {
                    var handler = stream.MessageHandler;
                    if (handler != null) handler(msg);
                }
                catch (Exception ex)
                {
                    log.Write(LogVerbosity.Error, "Error handling websocket message: " + ex.Message);
                }
            };
        }

        private bool TryReportErrorFrame(BinanceStream stream, string msg)
        {
            try
            {
                var obj = JObject.Parse(msg);
                if (obj["code"] == null && obj["error"] == null) return false;
                string detail = (string)obj["msg"] ?? (string)obj["m"] ?? (string)obj["error"] ?? msg;
                ReportProtocolError(stream, "Stream error frame: " + detail);
                return true;
            }
            catch { return false; }
        }

        private void ReportProtocolError(BinanceStream stream, string message)
        {
            log.Write(LogVerbosity.Warning, message);
            try { stream.StreamResult?.InvokeError(new BinanceStreamException(message)); } catch { }
        }

        private void Socket_OnClose(BinanceStream con, IWebsocket closedSocket)
        {
            bool startReconnect = false;
            bool invokeClosed = false;
            lock (sockets)
            {
                // Ignore stale close events from a socket replaced by a newer
                // reconnect attempt.
                if (!ReferenceEquals(con.Socket, closedSocket))
                    return;
                con.CloseVersion++;
                if (con.Reconnecting)
                {
                    // A socket used by the reconnect loop closed/timed out; the
                    // loop compares CloseVersion/IsClosed after Connect and
                    // retries or emits the terminal error/closed itself.
                    return;
                }
                if (!disposed && reconnectBehaviour == ReconnectBehaviour.AutoReconnect && con.TryReconnect && sockets.Contains(con))
                {
                    con.Reconnecting = true;
                    startReconnect = true;
                }
                else
                {
                    invokeClosed = true;
                    sockets.Remove(con);
                }
            }
            if (startReconnect)
            {
                log.Write(LogVerbosity.Info, "Connection lost, going to try to reconnect");
                Task.Run(() => ReconnectLoop(con));
                return;
            }
            if (invokeClosed)
            {
                log.Write(LogVerbosity.Info, "Socket closed");
                try { con.StreamResult.InvokeClosed(); } catch { }
                try { con.Socket?.Dispose(); } catch { }
            }
        }

        private bool WaitReconnectDelay(BinanceStream con, int delayMs)
        {
            try
            {
                if (con.ReconnectCts.Token.WaitHandle.WaitOne(delayMs))
                    return false;
            }
            catch { }
            lock (sockets)
                return !disposed && con.TryReconnect && sockets.Contains(con);
        }

        private void ReconnectLoop(BinanceStream con)
        {
            int attempts = Math.Max(1, maxReconnectAttempts);
            int baseDelay = Math.Max(MinReconnectIntervalMs, (int)Math.Round(reconnectInterval.TotalMilliseconds));
            string lastError = "connect failed";
            try
            {
                for (int attempt = 1; attempt <= attempts; attempt++)
                {
                    long delay = (long)baseDelay * attempt;
                    if (delay > MaxReconnectBackoffMs) delay = MaxReconnectBackoffMs;
                    if (!WaitReconnectDelay(con, (int)delay))
                        return;

                    IWebsocket oldSocket = null;
                    IWebsocket attemptSocket = null;
                    int closeVersionBefore;
                    lock (sockets)
                    {
                        if (disposed || !con.TryReconnect || !sockets.Contains(con))
                            return;
                        oldSocket = con.Socket;
                        attemptSocket = SocketFactory.CreateWebsocket(log, con.Url);
                        AttachSocket(con, attemptSocket);
                        con.Socket = attemptSocket;
                        closeVersionBefore = con.CloseVersion;
                    }
                    try { oldSocket?.Dispose(); } catch { }

                    bool connected = false;
                    try
                    {
                        connected = attemptSocket.Connect().Result;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex.Message;
                    }
                    bool stop;
                    bool closedDuringConnect = false;
                    lock (sockets)
                    {
                        stop = disposed || !con.TryReconnect || !sockets.Contains(con) ||
                            !ReferenceEquals(con.Socket, attemptSocket);
                        if (!stop)
                        {
                            if (con.CloseVersion != closeVersionBefore)
                                closedDuringConnect = true;
                            if (!closedDuringConnect && (attemptSocket.IsClosed || !attemptSocket.IsOpen))
                                closedDuringConnect = true;
                            if (connected && !closedDuringConnect)
                            {
                                con.Reconnecting = false;
                                log.Write(LogVerbosity.Info, "Reconnected");
                            }
                        }
                    }
                    if (stop)
                    {
                        try { attemptSocket.Dispose(); } catch { }
                        return;
                    }
                    if (connected && !closedDuringConnect)
                        return;
                    if (connected)
                        lastError = "socket closed during connect";
                    else if (string.IsNullOrEmpty(lastError) || lastError == "connect failed")
                        lastError = "connect returned false";
                    try { attemptSocket.Dispose(); } catch { }
                    bool stopped;
                    lock (sockets)
                        stopped = disposed || !con.TryReconnect || !sockets.Contains(con) ||
                            !ReferenceEquals(con.Socket, attemptSocket);
                    if (stopped)
                        return;
                    log.Write(LogVerbosity.Debug, "Reconnect attempt " + attempt + "/" + attempts + " failed: " + lastError);
                }

                bool notify = false;
                lock (sockets)
                {
                    if (con.Reconnecting && !disposed && con.TryReconnect && sockets.Contains(con))
                    {
                        con.Reconnecting = false;
                        con.TryReconnect = false;
                        sockets.Remove(con);
                        notify = true;
                    }
                }
                if (notify)
                {
                    string msg = "Reconnect failed after " + attempts + " attempts: " + lastError;
                    log.Write(LogVerbosity.Warning, msg);
                    try { con.StreamResult.InvokeError(new BinanceStreamException(msg)); } catch { }
                    try { con.StreamResult.InvokeClosed(); } catch { }
                    try { con.Socket?.Dispose(); } catch { }
                }
            }
            catch (Exception ex)
            {
                bool notify = false;
                lock (sockets)
                {
                    if (con.Reconnecting)
                    {
                        con.Reconnecting = false;
                        if (!disposed && con.TryReconnect && sockets.Contains(con))
                        {
                            con.TryReconnect = false;
                            sockets.Remove(con);
                            notify = true;
                        }
                    }
                }
                if (notify)
                {
                    string msg = "Reconnect loop failed: " + ex.Message;
                    log.Write(LogVerbosity.Warning, msg);
                    try { con.StreamResult.InvokeError(new BinanceStreamException(msg, ex)); } catch { }
                    try { con.StreamResult.InvokeClosed(); } catch { }
                    try { con.Socket?.Dispose(); } catch { }
                }
            }
            finally
            {
                lock (sockets)
                {
                    if (con.Reconnecting) con.Reconnecting = false;
                }
            }
        }

        private int NextStreamId()
        {
            lock (streamIdLock)
            {
                lastStreamId++;
                return lastStreamId;
            }
        }
        #endregion
    }
}
