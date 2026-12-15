using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;

namespace RDP4me
{
    /// <summary>
    /// Sprostredkovateľský server: drží zoznam online PC podľa ID a prepája technika s klientom.
    /// Prenášané dáta sú šifrované end-to-end, server ich len preposiela.
    ///
    /// Protokol (textové riadky, potom surové dáta):
    ///   klient:  HELLO &lt;id&gt; &lt;kľúč&gt;        -> OK | ERR collision     (trvalé spojenie, PING/PONG)
    ///   technik: CONNECT &lt;mojeId&gt; &lt;cieľ&gt;  -> OK | ERR offline | ERR timeout
    ///            server pošle klientovi:  REQ &lt;token&gt; &lt;idTechnika&gt;
    ///   klient:  ACCEPT &lt;token&gt;            -> OK   a server prepojí obe spojenia
    /// </summary>
    static class RelayServer
    {
        sealed class Ctrl
        {
            public string Id, Key;
            public TcpClient Tcp;
            public Stream S;
            public readonly object WriteLock = new object();
        }

        sealed class Pending
        {
            public TcpClient Host;
            public readonly ManualResetEvent Ready = new ManualResetEvent(false);
        }

        static readonly Dictionary<string, Ctrl> Online = new Dictionary<string, Ctrl>();
        static readonly Dictionary<string, Pending> Waiting = new Dictionary<string, Pending>();
        static readonly object Sync = new object();
        static readonly object LogLock = new object();

        public static int Run(int port)
        {
            try { Console.Title = "RDP4me relay server"; } catch { }
            TcpListener listener;
            try
            {
                listener = new TcpListener(IPAddress.IPv6Any, port);
                listener.Server.DualMode = true;
                listener.Start();
            }
            catch
            {
                try
                {
                    listener = new TcpListener(IPAddress.Any, port);
                    listener.Start();
                }
                catch (Exception ex)
                {
                    Log("Nepodarilo sa otvoriť port " + port + ": " + ex.Message);
                    Console.ReadLine();
                    return 1;
                }
            }

            Log("RDP4me relay server beží na TCP porte " + port + ". Ukončenie: Ctrl+C");
            while (true)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch (Exception ex) { Log("Accept zlyhal: " + ex.Message); Thread.Sleep(200); continue; }
                new Thread(() => Handle(c)) { IsBackground = true }.Start();
            }
        }

        static void Handle(TcpClient c)
        {
            string ep = "?";
            try
            {
                ep = c.Client.RemoteEndPoint?.ToString() ?? "?";
                Wire.Tune(c);
                c.ReceiveTimeout = 15000;
                var s = c.GetStream();
                string line = Wire.ReadLine(s);
                string[] p = line?.Split(' ') ?? new string[0];
                switch (p.Length > 0 ? p[0] : "")
                {
                    case "HELLO": HandleControl(c, s, p, ep); return;
                    case "CONNECT": HandleConnect(c, s, p, ep); return;
                    case "ACCEPT": HandleAccept(c, p); return;
                }
            }
            catch { }
            try { c.Close(); } catch { }
        }

        // Trvalé spojenie spravovaného PC – čaká na žiadosti o pripojenie.
        static void HandleControl(TcpClient c, Stream s, string[] p, string ep)
        {
            if (p.Length < 3 || !Wire.IsValidId(p[1]) || p[2].Length < 8)
            {
                TrySend(s, "ERR invalid");
                c.Close();
                return;
            }

            var me = new Ctrl { Id = p[1], Key = p[2], Tcp = c, S = s };
            Ctrl old;
            lock (Sync)
            {
                if (Online.TryGetValue(me.Id, out old) && old.Key != me.Key)
                {
                    TrySend(s, "ERR collision");
                    c.Close();
                    Log("ID " + me.Id + " odmietnuté – kolízia s iným PC (" + ep + ")");
                    return;
                }
                Online[me.Id] = me;
            }
            if (old != null) try { old.Tcp.Close(); } catch { }

            Send(me, "OK");
            Log("ONLINE  " + me.Id + "  " + ep);
            try
            {
                c.ReceiveTimeout = 90000;
                while (true)
                {
                    string line = Wire.ReadLine(s);
                    if (line == null) break;
                    if (line == "PING") Send(me, "PONG");
                }
            }
            catch { }
            finally
            {
                bool removed = false;
                lock (Sync)
                {
                    if (Online.TryGetValue(me.Id, out var cur) && cur == me) { Online.Remove(me.Id); removed = true; }
                }
                try { c.Close(); } catch { }
                if (removed) Log("OFFLINE " + me.Id);
            }
        }

        // Technik sa chce pripojiť na PC s daným ID.
        static void HandleConnect(TcpClient viewer, Stream s, string[] p, string ep)
        {
            if (p.Length < 3 || !Wire.IsValidId(p[1]) || !Wire.IsValidId(p[2]))
            {
                TrySend(s, "ERR invalid");
                viewer.Close();
                return;
            }
            string from = p[1], to = p[2];

            Ctrl target;
            lock (Sync) Online.TryGetValue(to, out target);
            if (target == null)
            {
                TrySend(s, "ERR offline");
                viewer.Close();
                Log("CONNECT " + from + " -> " + to + " : PC nie je online");
                return;
            }

            byte[] rnd = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(rnd);
            string token = BitConverter.ToString(rnd).Replace("-", "");
            var pend = new Pending();
            lock (Sync) Waiting[token] = pend;

            bool sent;
            try { Send(target, "REQ " + token + " " + from); sent = true; } catch { sent = false; }

            bool ok = sent && pend.Ready.WaitOne(20000);
            TcpClient host;
            lock (Sync) { Waiting.Remove(token); host = pend.Host; }
            if (!ok && host == null)
            {
                TrySend(s, sent ? "ERR timeout" : "ERR offline");
                viewer.Close();
                Log("CONNECT " + from + " -> " + to + " : PC neodpovedalo");
                return;
            }

            try
            {
                viewer.ReceiveTimeout = 0;
                host.ReceiveTimeout = 0;
                Wire.WriteLine(s, "OK");
                Wire.WriteLine(host.GetStream(), "OK");
            }
            catch
            {
                try { viewer.Close(); } catch { }
                try { host.Close(); } catch { }
                return;
            }

            Log("RELÁCIA " + from + " -> " + to + " začala (" + ep + ")");
            Pipe(viewer, host);
            Log("RELÁCIA " + from + " -> " + to + " skončila");
        }

        // Spravované PC otvorilo dátové spojenie pre konkrétnu žiadosť.
        static void HandleAccept(TcpClient host, string[] p)
        {
            Pending pend = null;
            if (p.Length >= 2)
            {
                lock (Sync)
                {
                    if (Waiting.TryGetValue(p[1], out pend) && pend.Host == null) { pend.Host = host; Waiting.Remove(p[1]); }
                    else pend = null;
                }
            }
            if (pend == null) { try { host.Close(); } catch { } return; }
            pend.Ready.Set(); // spojenie odteraz vlastní vlákno technika
        }

        static void Pipe(TcpClient a, TcpClient b)
        {
            var t = new Thread(() => Copy(a, b)) { IsBackground = true };
            t.Start();
            Copy(b, a);
            t.Join();
        }

        static void Copy(TcpClient from, TcpClient to)
        {
            var buf = new byte[64 * 1024];
            try
            {
                var fs = from.GetStream();
                var ts = to.GetStream();
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0) ts.Write(buf, 0, n);
            }
            catch { }
            try { from.Close(); } catch { }
            try { to.Close(); } catch { }
        }

        static void Send(Ctrl c, string line)
        {
            lock (c.WriteLock) Wire.WriteLine(c.S, line);
        }

        static void TrySend(Stream s, string line)
        {
            try { Wire.WriteLine(s, line); } catch { }
        }

        static void Log(string msg)
        {
            lock (LogLock) Console.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg);
        }
    }
}
