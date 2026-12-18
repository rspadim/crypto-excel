using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CryptoRtd.Tests
{
    /// <summary>
    /// Minimal local RFC6455 WebSocket server for deterministic offline Coinbase tests.
    /// Accepts subscribe/unsubscribe JSON messages and replies with a ticker for each subscribed product.
    /// </summary>
    public sealed class WsTestServer : IDisposable
    {
        readonly TcpListener _listener;
        readonly CancellationTokenSource _cts = new CancellationTokenSource();
        readonly List<TcpClient> _clients = new List<TcpClient>();
        readonly object _clientsLock = new object();
        int _connections;
        int _disconnects;
        int _subscribes;
        int _unsubscribes;
        int _priceSeq;
        int _rejectConnections;

        public readonly string Url;
        public bool CloseOnConnect { get; set; }
        public bool SendTickersOnSubscribe { get; set; } = true;
        public int BurstCountOnConnect { get; set; }
        public string BurstMessage = "{\"e\":\"bookTicker\",\"s\":\"BTCUSDT\",\"b\":\"1\",\"a\":\"2\"}";

        public int Connections { get { return Volatile.Read(ref _connections); } }
        public int Disconnects { get { return Volatile.Read(ref _disconnects); } }
        public int Subscribes { get { return Volatile.Read(ref _subscribes); } }
        public int Unsubscribes { get { return Volatile.Read(ref _unsubscribes); } }
        public string OnConnectMessage { get; set; }
        public int RejectNextConnections { get { return Volatile.Read(ref _rejectConnections); } set { Volatile.Write(ref _rejectConnections, value); } }

        public WsTestServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Url = "ws://127.0.0.1:" + port + "/";
            var ignored = Task.Run(() => AcceptLoop());
        }

        async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { break; }
                lock (_clientsLock) _clients.Add(client);
                Interlocked.Increment(ref _connections);
                var ignored = Task.Run(() => HandleClient(client));
            }
        }

        async Task HandleClient(TcpClient client)
        {
            NetworkStream stream = null;
            try
            {
                bool reject;
                lock (_clientsLock)
                {
                    reject = _rejectConnections > 0;
                    if (reject) _rejectConnections--;
                }
                if (reject) return;
                stream = client.GetStream();
                string headers = await ReadHeaders(stream).ConfigureAwait(false);
                if (headers == null) return;
                string key = null;
                foreach (string line in headers.Split(new[] { "\r\n" }, StringSplitOptions.None))
                {
                    int idx = line.IndexOf(':');
                    if (idx > 0 && line.Substring(0, idx).Trim().Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
                        key = line.Substring(idx + 1).Trim();
                }
                if (string.IsNullOrEmpty(key)) return;
                string accept;
                using (var sha = SHA1.Create())
                    accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                string response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                    "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
                byte[] rb = Encoding.ASCII.GetBytes(response);
                await stream.WriteAsync(rb, 0, rb.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                if (BurstCountOnConnect > 0)
                {
                    for (int i = 0; i < BurstCountOnConnect; i++)
                        await SendText(stream, BurstMessage).ConfigureAwait(false);
                    await Task.Delay(350).ConfigureAwait(false);
                    return;
                }
                if (CloseOnConnect)
                {
                    byte[] reason = Encoding.UTF8.GetBytes("policy violation");
                    byte[] close = new byte[2 + reason.Length];
                    close[0] = (byte)(1008 >> 8);
                    close[1] = (byte)(1008 & 0xFF);
                    Buffer.BlockCopy(reason, 0, close, 2, reason.Length);
                    await SendFrame(stream, 0x8, close).ConfigureAwait(false);
                    await Task.Delay(100).ConfigureAwait(false);
                    return;
                }
                string onConnect = OnConnectMessage;
                if (!string.IsNullOrEmpty(onConnect))
                    await SendText(stream, onConnect).ConfigureAwait(false);

                while (!_cts.IsCancellationRequested)
                {
                    byte[] header = await ReadExact(stream, 2).ConfigureAwait(false);
                    if (header == null) break;
                    int opcode = header[0] & 0x0F;
                    bool masked = (header[1] & 0x80) != 0;
                    long len = header[1] & 0x7F;
                    if (len == 126)
                    {
                        byte[] ext = await ReadExact(stream, 2).ConfigureAwait(false);
                        if (ext == null) break;
                        len = ((long)ext[0] << 8) | ext[1];
                    }
                    else if (len == 127)
                    {
                        byte[] ext = await ReadExact(stream, 8).ConfigureAwait(false);
                        if (ext == null) break;
                        len = 0;
                        for (int i = 0; i < 8; i++) len = (len << 8) | ext[i];
                    }
                    if (len < 0 || len > 1024 * 1024) break;
                    byte[] mask = masked ? await ReadExact(stream, 4).ConfigureAwait(false) : null;
                    if (masked && mask == null) break;
                    byte[] payload = len > 0 ? await ReadExact(stream, (int)len).ConfigureAwait(false) : new byte[0];
                    if (payload == null) break;
                    if (masked)
                    {
                        for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i % 4];
                    }
                    if (opcode == 8) break;
                    if (opcode == 9)
                    {
                        await SendFrame(stream, 0xA, payload).ConfigureAwait(false);
                        continue;
                    }
                    if (opcode != 1) continue;

                    JObject msg;
                    try { msg = JObject.Parse(Encoding.UTF8.GetString(payload)); }
                    catch { continue; }
                    string type = (string)msg["type"] ?? string.Empty;
                    JArray ids = msg["product_ids"] as JArray;
                    if (type == "subscribe")
                    {
                        Interlocked.Increment(ref _subscribes);
                        if (ids != null)
                        {
                            foreach (var token in ids)
                            {
                                string product = (string)token;
                                if (string.IsNullOrEmpty(product)) continue;
                                var sub = new JObject();
                                sub["type"] = "subscriptions";
                                sub["channels"] = new JArray();
                                await SendText(stream, sub.ToString(Formatting.None)).ConfigureAwait(false);
                                if (!SendTickersOnSubscribe) continue;

                                long n = Interlocked.Increment(ref _priceSeq);
                                decimal px = 10000m + n;
                                var ticker = new JObject();
                                ticker["type"] = "ticker";
                                ticker["product_id"] = product;
                                ticker["price"] = px.ToString("0.00", CultureInfo.InvariantCulture);
                                ticker["best_bid"] = (px - 0.5m).ToString("0.00", CultureInfo.InvariantCulture);
                                ticker["best_ask"] = (px + 0.5m).ToString("0.00", CultureInfo.InvariantCulture);
                                ticker["best_bid_size"] = "1.25";
                                ticker["best_ask_size"] = "2.5";
                                ticker["last_size"] = "0.1";
                                ticker["time"] = "2026-12-17T02:00:00Z";
                                await SendText(stream, ticker.ToString(Formatting.None)).ConfigureAwait(false);
                            }
                        }
                    }
                    else if (type == "unsubscribe")
                    {
                        Interlocked.Increment(ref _unsubscribes);
                    }
                }
            }
            catch { }
            finally
            {
                try { if (stream != null) stream.Dispose(); } catch { }
                try { client.Close(); } catch { }
                Interlocked.Increment(ref _disconnects);
            }
        }

        static async Task<string> ReadHeaders(NetworkStream stream)
        {
            var sb = new StringBuilder();
            byte[] one = new byte[1];
            while (true)
            {
                int n = await stream.ReadAsync(one, 0, 1).ConfigureAwait(false);
                if (n <= 0) return null;
                sb.Append((char)one[0]);
                if (sb.Length >= 4 && sb[sb.Length - 4] == '\r' && sb[sb.Length - 3] == '\n' &&
                    sb[sb.Length - 2] == '\r' && sb[sb.Length - 1] == '\n')
                    return sb.ToString();
                if (sb.Length > 16384) return null;
            }
        }

        static async Task<byte[]> ReadExact(NetworkStream stream, int count)
        {
            byte[] buf = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int n = await stream.ReadAsync(buf, offset, count - offset).ConfigureAwait(false);
                if (n <= 0) return null;
                offset += n;
            }
            return buf;
        }

        static async Task SendText(NetworkStream stream, string text)
        {
            await SendFrame(stream, 0x1, Encoding.UTF8.GetBytes(text)).ConfigureAwait(false);
        }

        static async Task SendFrame(NetworkStream stream, int opcode, byte[] payload)
        {
            using (var ms = new MemoryStream())
            {
                ms.WriteByte((byte)(0x80 | opcode));
                if (payload.Length <= 125)
                {
                    ms.WriteByte((byte)payload.Length);
                }
                else if (payload.Length <= 65535)
                {
                    ms.WriteByte(126);
                    ms.WriteByte((byte)(payload.Length >> 8));
                    ms.WriteByte((byte)(payload.Length & 0xFF));
                }
                else
                {
                    ms.WriteByte(127);
                    for (int i = 7; i >= 0; i--)
                        ms.WriteByte((byte)((long)payload.Length >> (8 * i)));
                }
                ms.Write(payload, 0, payload.Length);
                byte[] frame = ms.ToArray();
                await stream.WriteAsync(frame, 0, frame.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
        }

        public int DropAllClients()
        {
            List<TcpClient> copy;
            lock (_clientsLock)
            {
                copy = new List<TcpClient>(_clients);
                _clients.Clear();
            }
            foreach (var c in copy)
            {
                try { c.Close(); } catch { }
            }
            return copy.Count;
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            List<TcpClient> copy;
            lock (_clientsLock)
            {
                copy = new List<TcpClient>(_clients);
                _clients.Clear();
            }
            foreach (var c in copy)
            {
                try { c.Close(); } catch { }
            }
        }
    }
}
