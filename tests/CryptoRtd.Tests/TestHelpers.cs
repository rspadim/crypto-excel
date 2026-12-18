using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Binance.Net;
using CryptoExchange.Net.Interfaces;
using CryptoExchange.Net.Logging;
using CryptoRtdXll;
using ExcelDna.Integration;
using Newtonsoft.Json.Linq;

namespace CryptoRtd.Tests
{
    public static partial class Program
    {
        static int _failures;
        static int _passes;
        static int _skips;
        static string _baseDir;

        public static void Check(string name, bool condition, string detail = "")
        {
            if (condition)
            {
                _passes++;
                Console.WriteLine("PASS " + name + (detail.Length > 0 ? " :: " + detail : ""));
            }
            else
            {
                _failures++;
                Console.WriteLine("FAIL " + name + (detail.Length > 0 ? " :: " + detail : ""));
            }
        }

        public static void Skip(string name, string reason)
        {
            _skips++;
            Console.WriteLine("SKIP " + name + " :: " + reason);
        }

        static object Field(object o, string name)
        {
            var f = o.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f == null) throw new InvalidOperationException("field not found: " + name);
            return f.GetValue(o);
        }

        static object StaticField(Type t, string name)
        {
            var f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (f == null) throw new InvalidOperationException("static field not found: " + name);
            return f.GetValue(null);
        }

        static object Prop(object o, string name)
        {
            var p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p == null) throw new InvalidOperationException("property not found: " + name);
            return p.GetValue(o, null);
        }

        static object Call(object o, string method, params object[] args)
        {
            var mi = o.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == method && m.GetParameters().Length == args.Length);
            if (mi == null) throw new InvalidOperationException("method not found: " + method + "/" + args.Length);
            try { return mi.Invoke(o, args); }
            catch (TargetInvocationException tie) { throw tie.InnerException; }
        }

        static object CallStatic(Type t, string method, params object[] args)
        {
            var mi = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == method && m.GetParameters().Length == args.Length);
            if (mi == null) throw new InvalidOperationException("static method not found: " + method + "/" + args.Length);
            try { return mi.Invoke(null, args); }
            catch (TargetInvocationException tie) { throw tie.InnerException; }
        }

        static bool WaitUntil(Func<bool> condition, int timeoutMs = 3000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (condition()) return true;
                Thread.Sleep(20);
            }
            return condition();
        }

        static string NewTempDir(string name)
        {
            string dir = Path.Combine(_baseDir, name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void WriteConfig(string path, string json)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, json, new System.Text.UTF8Encoding(false));
        }

        static void ApplyRtdLogConfig(string configPath)
        {
            RtdLog.SetConfigPathForTests(configPath);
            RtdLog.Shutdown();
        }

        static void SetAdapterConfig(string path)
        {
            CryptoConfig.SetConfigPathForTests(path);
            CryptoConfig.Reset();
        }

        static string InitialConfigPath()
        {
            return Path.Combine(_baseDir, "main-config", "config.json");
        }

        static int Sub(Object mgr, int id, string origin, string instrument, string field, int? num = null)
        {
            if (num.HasValue)
                Call(mgr, "Subscribe", id, origin, "", instrument, field, num.Value);
            else
                Call(mgr, "Subscribe", id, origin, "", instrument, field);
            return id;
        }

        static object PathValue(object mgr, string path)
        {
            var dict = (IDictionary)Field(mgr, "_subByPath");
            if (!dict.Contains(path)) return null;
            var list = (IEnumerable)dict[path];
            object first = null;
            foreach (var s in list) { first = s; break; }
            return first != null ? Prop(first, "Value") : null;
        }

        static Dictionary<string, object> SnapshotSubs(object mgr)
        {
            var dict = (IDictionary)Field(mgr, "_subByPath");
            var result = new Dictionary<string, object>();
            foreach (DictionaryEntry e in dict)
            {
                var list = (IEnumerable)e.Value;
                object first = null;
                foreach (var s in list) { first = s; break; }
                result[(string)e.Key] = first != null ? Prop(first, "Value") : null;
            }
            return result;
        }

        static object MakeUpdate(int id, object value)
        {
            return new CryptoRtdXll.UpdatedValue(id, value).Value;
        }
    }

#pragma warning disable 0067
    public class FakeSocket : IWebsocket
    {
        public static int CreatedTotal;
        public static int DisposedTotal;
        public static ManualResetEventSlim Gate;
        public readonly List<bool> ConnectOutcomes = new List<bool>();
        public Action<FakeSocket, int> AfterConnectHook;
        public int Connects;
        public int Closes;
        public DateTime ConnectUtc;
        public bool Disposed;
        public FakeSocket()
        {
            Interlocked.Increment(ref CreatedTotal);
        }
        public void SetEnabledSslProtocols(System.Security.Authentication.SslProtocols protocols) { }
        public event Action OnClose;
        public event Action<string> OnMessage;
        public event Action<Exception> OnError;
        public event Action OnOpen;
        public bool IsClosed { get; private set; }
        public bool IsOpen { get; private set; }
        public bool PingConnection { get; set; }
        public TimeSpan PingInterval { get; set; }
        public Task<bool> Connect()
        {
            int attempt = Interlocked.Increment(ref Connects);
            if (Gate != null) Gate.Wait();
            ConnectUtc = DateTime.UtcNow;
            bool result = true;
            if (attempt <= ConnectOutcomes.Count) result = ConnectOutcomes[attempt - 1];
            IsOpen = result; IsClosed = !result;
            if (result && AfterConnectHook != null)
            {
                try { AfterConnectHook(this, attempt); } catch { }
            }
            if (result)
            {
                try { OnOpen?.Invoke(); } catch { }
            }
            else
            {
                try { OnError?.Invoke(new Exception("fake socket connect failed")); } catch { }
            }
            return Task.FromResult(result);
        }
        public void EmitMessage(string message)
        {
            try { OnMessage?.Invoke(message); } catch { }
        }
        public void RaiseCloseEvent()
        {
            try { OnClose?.Invoke(); } catch { }
        }
        public void Send(string data) { }
        public Task Close()
        {
            Interlocked.Increment(ref Closes);
            IsOpen = false; IsClosed = true;
            try { OnClose?.Invoke(); } catch { }
            return Task.FromResult(0);
        }
        public void SetProxy(string host, int port) { }
        public void Dispose()
        {
            if (Disposed) return;
            Disposed = true;
            Interlocked.Increment(ref DisposedTotal);
            IsOpen = false; IsClosed = true;
        }
    }

    public class FakeSocketFactory : IWebsocketFactory
    {
        public readonly List<FakeSocket> Created = new List<FakeSocket>();
        public readonly List<bool> ConnectOutcomes = new List<bool>();
        public Action<FakeSocket, int> ConfigureSocket;
        public IWebsocket CreateWebsocket(Log log, string url)
        {
            var s = new FakeSocket();
            lock (Created)
            {
                int index = Created.Count;
                Created.Add(s);
                if (index < ConnectOutcomes.Count)
                    s.ConnectOutcomes.Add(ConnectOutcomes[index]);
                if (ConfigureSocket != null) ConfigureSocket(s, index);
            }
            return s;
        }
    }
#pragma warning restore 0067
}
