using Binance.Net;
using Binance.Net.Objects;
using CryptoExchange.Net;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using CryptoRtdXll;
using NLog;

namespace CryptoRtd
{
    class BinanceAdapter
    {
        static readonly ILogger Log = RtdLog.For("Binance");
        public const string BINANCE = "BINANCE";
        public const string BINANCE_24H = "BINANCE_24H";
        public const string BINANCE_CANDLE = "BINANCE_CANDLE";
        public const string BINANCE_DEPTH = "BINANCE_DEPTH";
        public const string BINANCE_TRADE = "BINANCE_TRADE";
        public const string BINANCE_HISTORY = "BINANCE_HISTORY";

        private SubscriptionManager _subMgr;

        BinanceSocketClient socketClient;
        private Dictionary<string, bool> SubscribedTick = new Dictionary<string, bool>();
        private Dictionary<string, bool> SubscribedDepth = new Dictionary<string, bool>();
        private Dictionary<string, bool> SubscribedTrade = new Dictionary<string, bool>();
        private Dictionary<string, bool> SubscribedCandle = new Dictionary<string, bool>();
        private Dictionary<string, bool> SubscribedHistoricTrades = new Dictionary<string, bool>();

        private Dictionary<string, BinanceStreamTick> TickCache = new Dictionary<string, BinanceStreamTick>();
        private Dictionary<string, BinanceStreamOrderBook> DepthCache = new Dictionary<string, BinanceStreamOrderBook>();
        private Dictionary<string, BinanceStreamAggregatedTrade> TradeCache = new Dictionary<string, BinanceStreamAggregatedTrade>();
        private Dictionary<string, BinanceStreamKlineData> CandleCache = new Dictionary<string, BinanceStreamKlineData>();
        private Dictionary<string, BinanceRecentTrade[]> HistoricTradesCache = new Dictionary<string, BinanceRecentTrade[]>();

        public BinanceAdapter(SubscriptionManager subMgr)
        {
            _subMgr = subMgr;

            string BINANCE_API_KEY = Environment.GetEnvironmentVariable("BINANCE_API_KEY");
            string BINANCE_SECRET = Environment.GetEnvironmentVariable("BINANCE_SECRET");
            CryptoExchange.Net.Authentication.ApiCredentials credentials = null;
            if (!string.IsNullOrEmpty(BINANCE_API_KEY) && !string.IsNullOrEmpty(BINANCE_SECRET))
                credentials = new CryptoExchange.Net.Authentication.ApiCredentials(BINANCE_API_KEY, BINANCE_SECRET);

            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var logWriter = new RtdLogTextWriter("BinanceNet");
            BinanceSocketClient.SetDefaultOptions(new BinanceSocketClientOptions()
            {
                ApiCredentials = credentials,
                LogVerbosity = CryptoExchange.Net.Logging.LogVerbosity.Warning,
                LogWriters = { logWriter }
            });

            BinanceClient.SetDefaultOptions(new BinanceClientOptions()
            {
                ApiCredentials = credentials,
                LogVerbosity = CryptoExchange.Net.Logging.LogVerbosity.Warning,
                LogWriters = { logWriter }
            });

            socketClient = new BinanceSocketClient();
            Log.Info("Binance adapter initialized (credentials={0})", credentials != null ? "configured" : "public");
        }

        internal void UnsubscribeAllStreams()
        {
            // BinanceSocketClient.UnsubscribeAllStreams() blocks on Close().Wait() for
            // each socket (can take ~10+ seconds and hang Excel shutdown). Dispose()
            // closes the sockets immediately without waiting for close handshakes.
            Log.Info("Closing all Binance streams");
            try { socketClient.Dispose(); }
            catch (Exception ex) { Log.Warn(ex, "Binance socket client dispose failed"); }
        }

        private object CacheResult(string origin, string instrument, string field, object value)
        {
            lock (_subMgr)
            {
                _subMgr.Set(SubscriptionManager.FormatPath(origin, string.Empty, instrument, field), value);
            }

            return value;
        }
        private object CacheResult(string origin, string instrument, string field, int depth, object value)
        {
            lock (_subMgr)
            {
                _subMgr.Set(SubscriptionManager.FormatPath(origin, string.Empty, instrument, field, depth), value);
            }

            return value;
        }

        public object Subscribe(string origin, string instrument, string field, int num)
        {
            Log.Debug("Subscribe origin={0} instrument={1} field={2} num={3}", origin, instrument, field, num);
            switch (origin)
            {
                case BINANCE:
                    if (field.Equals(RtdFields.DRIFT))
                        return SubscribeDrift(instrument);
                    else 
                        return SubscribeTick(instrument, field);

                case BINANCE_24H:
                    Get24HPriceAsync(instrument, field);
                    return SubscriptionManager.UninitializedValue;

                case BINANCE_CANDLE:
                    return SubscribeCandle(instrument, field, num);

                case BINANCE_DEPTH:
                    return SubscribeOrderBook(instrument, field, num);

                case BINANCE_TRADE:
                    return SubscribeTrade(instrument, field);

                case BINANCE_HISTORY:
                    GetHistoricalTradesAsync(instrument, field, num);
                    return CacheResult(BINANCE_HISTORY, instrument, field, num, SubscriptionManager.UninitializedValue);

                default:
                    return "Unsupported origin: " + origin;
            }
        }

        [Obsolete]
        private object GetPrice(string instrument, string field)
        {
            GetPriceAsync(instrument, field);
            return SubscriptionManager.UninitializedValue;
        }

        [Obsolete]
        private async void GetPriceAsync(string instrument, string field)
        {
            try
            {
                using (var client = new BinanceClient())
                {
                    CallResult<BinancePrice> result = await client.GetPriceAsync(instrument);

                    if (result.Success)
                    {
                        var data = result.Data;
                        switch (field)
                        {
                            case RtdFields.PRICE: CacheResult(BINANCE, instrument, field, data.Price); break;
                            case RtdFields.SYMBOL: CacheResult(BINANCE, instrument, field, data.Symbol); break;
                            default:
                                CacheResult(BINANCE, instrument, field, SubscriptionManager.UnsupportedField); break;
                        }
                    }
                    else
                    {
                        Log.Warn("GetPrice failed instrument={0} error={1}", instrument, result.Error != null ? result.Error.Message : "<null>");
                        CacheResult(BINANCE, instrument, field, result.Error != null ? result.Error.Message : "ERROR");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "GetPrice exception instrument={0}", instrument);
            }
        }

        private TimeSpan SubscribeDrift(string instrument)
        {
            using (var client = new BinanceClient())
            {
                var result = client.GetServerTime();
                DateTime server = result.Data.ToLocalTime();
                DateTime after = DateTime.Now.ToLocalTime();
                TimeSpan drift = after.Subtract(server);
                CacheResult(BINANCE, instrument, RtdFields.DRIFT, drift);

                return drift;
            }
        }

        private async void Get24HPriceAsync(string instrument, string field)
        {
            try
            {
                using (var client = new BinanceClient())
                {
                    CallResult<Binance24HPrice> result = await client.Get24HPriceAsync(instrument);
                    if (!result.Success)
                        Log.Warn("Get24HPrice failed instrument={0} error={1}", instrument,
                            result.Error != null ? result.Error.Message : "<null>");

                    if (result.Success)
                {
                    var data = result.Data;
                    switch (field)
                    {
                        case RtdFields.FIRST_ID: CacheResult(BINANCE_24H, instrument, field, data.FirstId); break;
                        case RtdFields.LAST_ID: CacheResult(BINANCE_24H, instrument, field, data.LastId); break;
                        case RtdFields.QUOTE_VOL: CacheResult(BINANCE_24H, instrument, field, data.QuoteVolume); break;
                        case RtdFields.VOL: CacheResult(BINANCE_24H, instrument, field, data.Volume); break;

                        case RtdFields.ASK: CacheResult(BINANCE_24H, instrument, field, data.AskPrice); break;
                        case RtdFields.ASK_SIZE: CacheResult(BINANCE_24H, instrument, field, data.AskQuantity); break;
                        case RtdFields.BID: CacheResult(BINANCE_24H, instrument, field, data.BidPrice); break;
                        case RtdFields.BID_SIZE: CacheResult(BINANCE_24H, instrument, field, data.BidQuantity); break;

                        case RtdFields.LOW: CacheResult(BINANCE_24H, instrument, field, data.LowPrice); break;
                        case RtdFields.HIGH: CacheResult(BINANCE_24H, instrument, field, data.HighPrice); break;
                        case RtdFields.LAST: CacheResult(BINANCE_24H, instrument, field, data.LastPrice); break;
                        case RtdFields.LAST_SIZE: CacheResult(BINANCE_24H, instrument, field, data.LastQuantity); break;
                        case RtdFields.OPEN: CacheResult(BINANCE_24H, instrument, field, data.OpenPrice); break;
                        case RtdFields.OPEN_TIME: CacheResult(BINANCE_24H, instrument, field, data.OpenTime); break;
                        case RtdFields.CLOSE: CacheResult(BINANCE_24H, instrument, field, data.PreviousClosePrice); break;
                        case RtdFields.CLOSE_TIME: CacheResult(BINANCE_24H, instrument, field, data.CloseTime); break;

                        case RtdFields.VWAP: CacheResult(BINANCE_24H, instrument, field, data.WeightedAveragePrice); break;
                        case RtdFields.PRICE_PCT: CacheResult(BINANCE_24H, instrument, field, data.PriceChangePercent / 100); break;
                        case RtdFields.PRICE_CHG: CacheResult(BINANCE_24H, instrument, field, data.PriceChange); break;
                        case RtdFields.TRADES: CacheResult(BINANCE_24H, instrument, field, data.Trades); break;

                        case RtdFields.SPREAD: CacheResult(BINANCE_24H, instrument, field, data.AskPrice - data.BidPrice); break;
                        default:
                            CacheResult(BINANCE_24H, instrument, field, SubscriptionManager.UnsupportedField); break;
                    }
                    }
                    else
                        CacheResult(BINANCE_24H, instrument, field, result.Error != null ? result.Error.Message : "ERROR");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Get24HPrice exception instrument={0}", instrument);
            }
        }

        private void CacheTick(BinanceStreamTick data)
        {
            var instrument = data.Symbol;
            CacheResult( BINANCE, instrument, RtdFields.SYMBOL, data.Symbol);
            CacheResult( BINANCE, instrument, RtdFields.FIRST_ID, data.FirstTradeId);
            CacheResult( BINANCE, instrument, RtdFields.LAST_ID, data.LastTradeId);
            CacheResult( BINANCE, instrument, RtdFields.QUOTE_VOL, data.TotalTradedQuoteAssetVolume);
            CacheResult( BINANCE, instrument, RtdFields.VOL, data.TotalTradedBaseAssetVolume);

            CacheResult( BINANCE, instrument, RtdFields.ASK, data.BestAskPrice);
            CacheResult( BINANCE, instrument, RtdFields.ASK_SIZE, data.BestAskQuantity);
            CacheResult( BINANCE, instrument, RtdFields.BID, data.BestBidPrice);
            CacheResult( BINANCE, instrument, RtdFields.BID_SIZE, data.BestBidQuantity);

            CacheResult( BINANCE, instrument, RtdFields.LOW, data.LowPrice);
            CacheResult( BINANCE, instrument, RtdFields.HIGH, data.HighPrice);
            CacheResult( BINANCE, instrument, RtdFields.LAST, data.CurrentDayClosePrice);
            CacheResult( BINANCE, instrument, RtdFields.PRICE, data.CurrentDayClosePrice);
            CacheResult( BINANCE, instrument, RtdFields.LAST_SIZE, data.CloseTradesQuantity);
            CacheResult( BINANCE, instrument, RtdFields.OPEN, data.OpenPrice);
            CacheResult( BINANCE, instrument, RtdFields.OPEN_TIME, data.StatisticsOpenTime.ToLocalTime());
            CacheResult( BINANCE, instrument, RtdFields.CLOSE, data.CurrentDayClosePrice);
            CacheResult( BINANCE, instrument, RtdFields.CLOSE_TIME, data.StatisticsCloseTime.ToLocalTime());

            CacheResult( BINANCE, instrument, RtdFields.VWAP, data.WeightedAverage);
            CacheResult( BINANCE, instrument, RtdFields.PRICE_PCT, data.PriceChangePercentage / 100);
            CacheResult( BINANCE, instrument, RtdFields.PRICE_CHG, data.PriceChange);
            CacheResult( BINANCE, instrument, RtdFields.TRADES, data.TotalTrades);

            CacheResult( BINANCE, instrument, RtdFields.SPREAD, data.BestAskPrice - data.BestBidPrice);
        }

        private object DecodeTick(BinanceStreamTick data, string field)
        {
            var instrument = data.Symbol;
            switch (field)
            {
                case RtdFields.SYMBOL: return data.Symbol;
                case RtdFields.FIRST_ID: return data.FirstTradeId;
                case RtdFields.LAST_ID: return data.LastTradeId;
                case RtdFields.QUOTE_VOL: return data.TotalTradedQuoteAssetVolume;
                case RtdFields.VOL: return data.TotalTradedBaseAssetVolume;

                case RtdFields.ASK: return data.BestAskPrice;
                case RtdFields.ASK_SIZE: return data.BestAskQuantity;
                case RtdFields.BID: return data.BestBidPrice;
                case RtdFields.BID_SIZE: return data.BestBidQuantity;

                case RtdFields.LOW: return data.LowPrice;
                case RtdFields.HIGH: return data.HighPrice;
                case RtdFields.LAST: return data.CurrentDayClosePrice;
                case RtdFields.PRICE: return data.CurrentDayClosePrice;
                case RtdFields.LAST_SIZE: return data.CloseTradesQuantity;
                case RtdFields.OPEN: return data.OpenPrice;
                case RtdFields.OPEN_TIME: return data.StatisticsOpenTime.ToLocalTime();
                case RtdFields.CLOSE: return data.CurrentDayClosePrice;
                case RtdFields.CLOSE_TIME: return data.StatisticsCloseTime.ToLocalTime();

                case RtdFields.VWAP: return data.WeightedAverage;
                case RtdFields.PRICE_PCT: return data.PriceChangePercentage / 100;
                case RtdFields.PRICE_CHG: return data.PriceChange;
                case RtdFields.TRADES: return data.TotalTrades;

                case RtdFields.SPREAD: return data.BestAskPrice - data.BestBidPrice;
                default:
                    return SubscriptionManager.UnsupportedField;
            }
        }

        private object SubscribeTick(string instrument, string field)
        {
            var key = instrument;

            if (SubscribedTick.ContainsKey(key)) { 

                BinanceStreamTick tick;
                if (TickCache.TryGetValue(key, out tick))
                    return DecodeTick(tick, field);
                else
                    return SubscriptionManager.UninitializedValue;
            }
            else
            {
                SubscribedTick.Add(instrument, true);
                Log.Info("Subscribing Binance ticker instrument={0}", instrument);
                var successSymbol = socketClient.SubscribeToSymbolTicker(instrument, (BinanceStreamTick data) =>
                {
                    try
                    {
                        TickCache[key] = data;
                        CacheTick(data);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Error processing Binance ticker instrument={0}", instrument);
                    }
                });
                LogSubscribeResult("ticker", instrument, successSymbol);
                return SubscriptionManager.UninitializedValue;
            }
        }
        // Order Book
        private void CacheOrderBook(BinanceStreamOrderBook stream)
        {
            var instrument = stream.Symbol;
            var bidCount = stream.Bids.Count;
            var askCount = stream.Asks.Count;


            for(int depth = 0; depth < bidCount; depth++)
            {
                CacheResult(BINANCE_DEPTH, instrument, RtdFields.BID_DEPTH, depth, stream.Bids[depth].Price);
                CacheResult(BINANCE_DEPTH, instrument, RtdFields.BID_DEPTH_SIZE, depth, stream.Bids[depth].Quantity);
            }
            //for (int depth = bidCount; depth < 10; depth++)
            //{
            //    CacheResult(BINANCE, instrument, RtdFields.BID_DEPTH, depth, SubscriptionManager.UninitializedValue);
            //    CacheResult(BINANCE, instrument, RtdFields.BID_DEPTH_SIZE, depth, SubscriptionManager.UninitializedValue);
            //}

            for (int depth = 0; depth < askCount; depth++)
            {
                CacheResult(BINANCE_DEPTH, instrument, RtdFields.ASK_DEPTH, depth, stream.Asks[depth].Price);
                CacheResult(BINANCE_DEPTH, instrument, RtdFields.ASK_DEPTH_SIZE, depth, stream.Asks[depth].Quantity);
            }
            //for (int depth = askCount; depth < 10; depth++)
            //{
            //    CacheResult(BINANCE, instrument, RtdFields.ASK_DEPTH, depth, SubscriptionManager.UninitializedValue);
            //    CacheResult(BINANCE, instrument, RtdFields.ASK_DEPTH_SIZE, depth, SubscriptionManager.UninitializedValue);
            //}
        }
        private object DecodeOrderBook(BinanceStreamOrderBook stream, string field, int depth)
        {
            int askCount = stream.Asks.Count;
            int bidCount = stream.Bids.Count;

            switch (field)
            {
                case RtdFields.ASK_DEPTH:
                    if (depth >= askCount)
                        return SubscriptionManager.UninitializedValue;

                    return stream.Asks[depth].Price;

                case RtdFields.ASK_DEPTH_SIZE:
                    if (depth >= askCount)
                        return SubscriptionManager.UninitializedValue;

                    return stream.Asks[depth].Quantity;

                case RtdFields.BID_DEPTH:
                    if (depth >= bidCount)
                        return SubscriptionManager.UninitializedValue;

                    return stream.Bids[depth].Price;

                case RtdFields.BID_DEPTH_SIZE:
                    if (depth >= bidCount)
                        return SubscriptionManager.UninitializedValue;

                    return stream.Bids[depth].Quantity;
            }
            return SubscriptionManager.UninitializedValue;
        }
        private object SubscribeOrderBook(string instrument, string field, int depth)
        {
            var key = instrument;// + "|" + field;

            if (SubscribedDepth.ContainsKey(key))
            {
                BinanceStreamOrderBook stream;
                if (DepthCache.TryGetValue(key, out stream))
                    return DecodeOrderBook(stream, field, depth);
                else
                    return SubscriptionManager.UninitializedValue;
            }
            else
            {
                SubscribedDepth.Add(key, true);
                Log.Info("Subscribing Binance depth instrument={0}", instrument);
                Task.Run(() =>
                {
                    try
                    {
                        var result = socketClient.SubscribeToPartialBookDepthStream(instrument, 10, (BinanceStreamOrderBook stream) =>
                        {
                            try
                            {
                                DepthCache[key] = stream;
                                CacheOrderBook(stream);
                            }
                            catch (Exception ex)
                            {
                                Log.Error(ex, "Error processing Binance depth instrument={0}", instrument);
                            }
                        });
                        LogSubscribeResult("depth", instrument, result);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Failed to subscribe Binance depth instrument={0}", instrument);
                    }
                });
                return SubscriptionManager.UninitializedValue;
            }
        }
        // Trade
        private void CacheTrade(BinanceStreamAggregatedTrade stream)
        {
            var instrument = stream.Symbol;
            CacheResult(BINANCE_TRADE, instrument, RtdFields.SYMBOL, stream.Symbol);
            //CacheResult(BINANCE_TRADE, instrument, RtdFields.TRADE_ID, stream.TradeId);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.TRADE_ID, stream.AggregatedTradeId);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.PRICE, stream.Price);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.QUANTITY, stream.Quantity);
            //CacheResult(BINANCE_TRADE, instrument, RtdFields.BUYER_ORDER_ID, stream.BuyerOrderId);
            //CacheResult(BINANCE_TRADE, instrument, RtdFields.SELLER_ORDER_ID, stream.SellerOrderId);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.FIRST_ID, stream.FirstTradeId);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.LAST_ID, stream.LastTradeId);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.TRADE_TIME, stream.TradeTime.ToLocalTime());
            CacheResult(BINANCE_TRADE, instrument, RtdFields.BUYER_IS_MAKER, stream.BuyerIsMaker);
            CacheResult(BINANCE_TRADE, instrument, RtdFields.IGNORE, stream.Ignore);
        }
        private object DecodeTrade(BinanceStreamAggregatedTrade stream, string field)
        {
            switch (field)
            {
                case RtdFields.SYMBOL: return stream.Symbol;
                //case RtdFields.TRADE_ID: return stream.TradeId;
                case RtdFields.PRICE: return stream.Price;
                case RtdFields.QUANTITY: return stream.Quantity;

                //case RtdFields.BUYER_ORDER_ID: return stream.BuyerOrderId;
                //case RtdFields.SELLER_ORDER_ID: return stream.SellerOrderId;
                case RtdFields.FIRST_ID: return stream.FirstTradeId;
                case RtdFields.LAST_ID: return stream.LastTradeId;
                case RtdFields.TRADE_TIME: return stream.TradeTime.ToLocalTime();

                case RtdFields.BUYER_IS_MAKER: return stream.BuyerIsMaker;
                case RtdFields.IGNORE: return stream.Ignore;
            }
            return SubscriptionManager.UnsupportedField;
        }
        private object SubscribeTrade(string instrument, string field)
        {
            var key = instrument;// + "|" + field;

            if (SubscribedTrade.ContainsKey(key))
            {
                BinanceStreamAggregatedTrade stream;
                if (TradeCache.TryGetValue(key, out stream))
                    return DecodeTrade(stream, field);
                else
                    return SubscriptionManager.UninitializedValue;
            }
            else
            {
                SubscribedTrade.Add(key, true);
                Log.Info("Subscribing Binance trade instrument={0}", instrument);
                Task.Run(() =>
                {
                    try
                    {
                        var result = socketClient.SubscribeToAggregatedTradesStream(instrument, (BinanceStreamAggregatedTrade stream) =>
                        {
                            try
                            {
                                TradeCache[key] = stream;
                                CacheTrade(stream);
                            }
                            catch (Exception ex)
                            {
                                Log.Error(ex, "Error processing Binance trade instrument={0}", instrument);
                            }
                        });
                        LogSubscribeResult("aggTrade", instrument, result);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Failed to subscribe Binance trade instrument={0}", instrument);
                    }
                });
                return SubscriptionManager.UninitializedValue;
            }
        }
        // Candlestick
        private void CacheCandle(BinanceStreamKlineData stream, int interval)
        {
            var instrument = stream.Symbol;
            var data = stream.Data;
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.SYMBOL, interval, stream.Symbol);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.EVENT, interval,stream.Event);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.EVENT_TIME, interval, stream.EventTime.ToLocalTime());

            CacheResult(BINANCE_CANDLE, instrument, RtdFields.FIRST_ID, interval, data.FirstTrade);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.LAST_ID, interval, data.LastTrade);

            CacheResult(BINANCE_CANDLE, instrument, RtdFields.HIGH, interval, data.High);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.LOW, interval, data.Low);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.OPEN_TIME, interval, data.OpenTime.ToLocalTime());
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.OPEN, interval, data.Open);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.CLOSE_TIME, interval, data.CloseTime.ToLocalTime());
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.CLOSE, interval, data.Close);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.FINAL, interval, data.Final);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.INTERVAL, interval, data.Interval.ToString());

            CacheResult(BINANCE_CANDLE, instrument, RtdFields.TRADES, interval, data.TradeCount);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.QUOTE_VOL, interval, data.QuoteAssetVolume);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.VOL, interval, data.Volume);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.TAKE_BUY_VOL, interval, data.TakerBuyBaseAssetVolume);
            CacheResult(BINANCE_CANDLE, instrument, RtdFields.TAKE_BUY_QUOTE_VOL, interval, data.TakerBuyQuoteAssetVolume);
        }
        private void LogSubscribeResult(string kind, string instrument, CallResult<BinanceStreamSubscription> result)
        {
            if (result == null)
            {
                Log.Error("Binance {0} subscribe returned null instrument={1}", kind, instrument);
                return;
            }
            if (result.Success)
            {
                Log.Info("Binance {0} subscribed instrument={1}", kind, instrument);
            }
            else
            {
                Log.Error("Binance {0} subscribe failed instrument={1} error={2}", kind, instrument,
                    result.Error != null ? result.Error.Message : "<null>");
            }
        }

        private object DecodeCandle(BinanceStreamKlineData stream, string field)
        {
            var data = stream.Data;
            switch (field)
            {
                case RtdFields.SYMBOL: return stream.Symbol;
                case RtdFields.EVENT: return stream.Event;
                case RtdFields.EVENT_TIME: return stream.EventTime.ToLocalTime();

                case RtdFields.FIRST_ID: return data.FirstTrade;
                case RtdFields.LAST_ID: return data.LastTrade;

                case RtdFields.HIGH: return data.High;
                case RtdFields.LOW: return data.Low;
                case RtdFields.OPEN: return data.Open;
                case RtdFields.CLOSE: return data.Close;
                case RtdFields.OPEN_TIME: return data.OpenTime.ToLocalTime();
                case RtdFields.CLOSE_TIME: return data.CloseTime.ToLocalTime();
                case RtdFields.FINAL: return data.Final;
                case RtdFields.INTERVAL: return data.Interval.ToString();

                case RtdFields.TRADES: return data.TradeCount;
                case RtdFields.QUOTE_VOL: return data.QuoteAssetVolume;
                case RtdFields.VOL: return data.Volume;
                case RtdFields.TAKE_BUY_VOL: return data.TakerBuyBaseAssetVolume;
                case RtdFields.TAKE_BUY_QUOTE_VOL: return data.TakerBuyQuoteAssetVolume;
            }
            return SubscriptionManager.UnsupportedField;
        }
        private object SubscribeCandle(string instrument, string field, int interval)
        {
            var key = instrument+ "|" + interval;

            if (SubscribedCandle.ContainsKey(key))
            {
                BinanceStreamKlineData stream;
                if (CandleCache.TryGetValue(key, out stream))
                    return DecodeCandle(stream, field);
                else
                    return SubscriptionManager.UninitializedValue;
            }
            else
            {
                KlineInterval klineInterval = (KlineInterval)interval;

                SubscribedCandle.Add(key, true);
                Log.Info("Subscribing Binance candle instrument={0} interval={1}", instrument, interval);
                Task.Run(() =>
                {
                    try
                    {
                        var result = socketClient.SubscribeToKlineStream(instrument, klineInterval, (stream) =>
                        {
                            try
                            {
                                CandleCache[key] = stream;
                                CacheCandle(stream, interval);
                            }
                            catch (Exception ex)
                            {
                                Log.Error(ex, "Error processing Binance candle instrument={0} interval={1}", instrument, interval);
                            }
                        });
                        LogSubscribeResult("kline", instrument, result);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Failed to subscribe Binance candle instrument={0} interval={1}", instrument, interval);
                    }
                });
                return SubscriptionManager.UninitializedValue;
            }
        }
        // Historic Trades
        private object GetHistoricalTrades(string instrument, string field, int limit)
        {
            var key = instrument;
            if (SubscribedHistoricTrades.ContainsKey(key))
            {
                BinanceRecentTrade[] data;
                if (HistoricTradesCache.TryGetValue(key,out data))
                {
                    return DecodeHistoricTrade(instrument, data, field);
                }
                else
                    return CacheResult(BINANCE_HISTORY, instrument, field, SubscriptionManager.UninitializedValue);
            }
            else
            {
                GetHistoricalTradesAsync(instrument, field, limit);
                return CacheResult(BINANCE_HISTORY,instrument,field, SubscriptionManager.UninitializedValue);
            }
        }
        private void GetHistoricalTradesAsync(string instrument, string field, int limit)
        {
            var key = instrument;
            SubscribedHistoricTrades[key] = true;

            Task.Run(() =>
            {
                try
                {
                    using (var client = new BinanceClient())
                    {
                        var result = client.GetHistoricalTrades(instrument, limit);
                        SubscribedHistoricTrades.Remove(key);

                        if (result.Success)
                        {
                            HistoricTradesCache[key] = result.Data;
                            CacheHistoricTrades(instrument, field, limit, result.Data);
                        }
                        else
                        {
                            Log.Warn("GetHistoricalTrades failed instrument={0} error={1}", instrument,
                                result.Error != null ? result.Error.Message : "<null>");
                            CacheResult(BINANCE_HISTORY, instrument, field, limit,
                                result.Error != null ? result.Error.Message : "ERROR");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "GetHistoricalTrades exception instrument={0}", instrument);
                }
            });
        }
        private void CacheHistoricTrades(string instrument, string field, int limit, BinanceRecentTrade[] data)
        {
            CacheResult(BINANCE_HISTORY, instrument, field, limit, DecodeHistoricTrade(instrument, data, field));
        }

        private object DecodeHistoricTrade(string instrument, BinanceRecentTrade[] arr, string field)
        {
            object[,] result = new object[arr.Length + 1,7];

            result[0, 0] = RtdFields.SYMBOL;
            result[0, 1] = RtdFields.TRADE_ID;
            result[0, 2] = RtdFields.PRICE;
            result[0, 3] = RtdFields.QUANTITY;
            result[0, 4] = RtdFields.TRADE_TIME;
            result[0, 5] = RtdFields.IS_BEST_MATCH;
            result[0, 6] = RtdFields.BUYER_IS_MAKER;

            for (int i = 1; i < arr.Length+1; i++)
            {
                var data = arr[i-1];
                result[i, 0] = instrument;
                result[i, 1] = data.Id;
                result[i, 2] = data.Price;
                result[i, 3] = data.Quantity;
                result[i, 4] = data.Time.ToLocalTime();
                result[i, 5] = data.IsBestMatch;
                result[i, 6] = data.IsBuyerMaker;

            }
            return JsonConvert.SerializeObject(result);
        }
    }
}
