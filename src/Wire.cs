using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace RDP4me
{
    /// <summary>Typy správ v šifrovanom kanáli medzi technikom (viewer) a klientom (host).</summary>
    static class Msg
    {
        public const byte Accepted = 1;     // host -> viewer: int šírka, int výška
        public const byte Denied = 2;       // host -> viewer: dôvod (UTF-8)
        public const byte Frame = 10;       // host -> viewer: zmenené dlaždice obrazovky (JPEG)
        public const byte FrameAck = 11;    // viewer -> host
        public const byte Clipboard = 20;   // oboma smermi: text (UTF-8)
        public const byte ClipFiles = 21;   // oboma smermi: int id, int efekt, long spolu, int počet, [string cesta, bool priečinok, long veľkosť]
        public const byte ClipData = 22;    // int id, int index položky, bajty
        public const byte ClipEnd = 23;     // int id
        public const byte ClipCancel = 24;  // int id
        public const byte MouseMove = 30;   // int x, int y
        public const byte MouseButton = 31; // byte tlačidlo, byte stlačené, int x, int y
        public const byte MouseWheel = 32;  // int delta, byte horizontálne
        public const byte Key = 40;         // int vk, int scan, byte extended, byte up
        public const byte Bye = 99;
    }

    static class Wire
    {
        public static string ReadLine(Stream s)
        {
            var sb = new StringBuilder();
            while (true)
            {
                int b = s.ReadByte();
                if (b < 0) return null;
                if (b == '\n') return sb.ToString().TrimEnd('\r');
                if (sb.Length > 512) throw new IOException("Príliš dlhý riadok.");
                sb.Append((char)b);
            }
        }

        public static void WriteLine(Stream s, string line)
        {
            byte[] b = Encoding.ASCII.GetBytes(line + "\n");
            s.Write(b, 0, b.Length);
        }

        public static void ReadExactly(Stream s, byte[] buf, int off, int count)
        {
            while (count > 0)
            {
                int n = s.Read(buf, off, count);
                if (n <= 0) throw new EndOfStreamException("Spojenie bolo ukončené.");
                off += n; count -= n;
            }
        }

        public static TcpClient Connect(string host, int port, int timeoutMs = 10000)
        {
            IPAddress[] addrs = IPAddress.TryParse(host, out var ip) ? new[] { ip } : Dns.GetHostAddresses(host);
            Exception last = null;
            foreach (var a in addrs.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
            {
                var c = new TcpClient(a.AddressFamily);
                try
                {
                    var t = c.ConnectAsync(a, port);
                    if (!t.Wait(timeoutMs)) throw new TimeoutException("Server neodpovedá.");
                    Tune(c);
                    return c;
                }
                catch (AggregateException ex) { last = ex.InnerException; c.Close(); }
                catch (Exception ex) { last = ex; c.Close(); }
            }
            throw last ?? new IOException("Server sa nenašiel.");
        }

        public static void Tune(TcpClient c)
        {
            c.NoDelay = true;
            try
            {
                var s = c.Client;
                s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
#if NETCOREAPP
                // Linux (relay v Dockeri)
                s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
                s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
                s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 6);
                return;
#endif
                byte[] v = new byte[12];
                BitConverter.GetBytes(1).CopyTo(v, 0);       // zapnuté
                BitConverter.GetBytes(30000).CopyTo(v, 4);   // po 30 s nečinnosti
                BitConverter.GetBytes(5000).CopyTo(v, 8);    // interval 5 s
                s.IOControl(IOControlCode.KeepAliveValues, v, null);
            }
            catch { }
        }

        public static byte[] Pack(Action<BinaryWriter> write)
        {
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms)) write(w);
                return ms.ToArray();
            }
        }

        /// <summary>Platné ID: 7 číslic, nezačína nulou.</summary>
        public static bool IsValidId(string s) =>
            s != null && s.Length == 7 && s[0] != '0' && s.All(c => c >= '0' && c <= '9');

        public static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s ?? "");
        public static string Utf8(byte[] b) => b == null ? "" : Encoding.UTF8.GetString(b);
    }
}
