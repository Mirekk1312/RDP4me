using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace RDP4me
{
    /// <summary>Konfigurácia: adresa relay servera a trvalé 7-miestne ID tohto PC.</summary>
    static class Config
    {
        public const int DefaultPort = 21950;

        public static readonly string ServerHost;
        public static readonly int ServerPort;

        /// <summary>Trvalé 7-miestne ID počítača (odvodené z MachineGuid Windowsu).</summary>
        public static readonly string MachineId;

        /// <summary>Tajný kľúč počítača – server podľa neho rozlíši, že ID patrí stále tomu istému PC.</summary>
        public static readonly string MachineKey;

        static Config()
        {
            // Poradie: RDP4me.ini vedľa exe  >  adresa zabudovaná pri builde  >  localhost
            string server = ReadIni("server") ?? BuiltInServer() ?? ("127.0.0.1:" + DefaultPort);
            ParseServer(server, out ServerHost, out ServerPort);

            string guid = ReadMachineGuid();
            byte[] h = Sha256("RDP4me-id|" + guid);
            uint n = BitConverter.ToUInt32(h, 0) % 9000000u + 1000000u;
            MachineId = n.ToString();
            MachineKey = string.Concat(Sha256("RDP4me-key|" + guid).Take(16).Select(b => b.ToString("x2")));
        }

        public static string FormatId(string id) =>
            id != null && id.Length == 7 ? id.Substring(0, 3) + " " + id.Substring(3) : id;

        public static string NormalizeId(string s) =>
            new string((s ?? "").Where(c => c >= '0' && c <= '9').ToArray());

        public static bool IsValidId(string s) => Wire.IsValidId(s);

        static string ReadMachineGuid()
        {
            try
            {
                using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = hk.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                {
                    var v = k?.GetValue("MachineGuid") as string;
                    if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
                }
            }
            catch { }

            // Záloha: náhodné GUID uložené v ProgramData (ostáva rovnaké).
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RDP4me");
                string file = Path.Combine(dir, "machine.id");
                if (File.Exists(file)) return File.ReadAllText(file).Trim();
                Directory.CreateDirectory(dir);
                string g = Guid.NewGuid().ToString();
                File.WriteAllText(file, g);
                return g;
            }
            catch { return Environment.MachineName; }
        }

        static string BuiltInServer()
        {
            var attr = Assembly.GetExecutingAssembly()
                .GetCustomAttributes(typeof(AssemblyMetadataAttribute), false)
                .Cast<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "RelayServer");
            return string.IsNullOrWhiteSpace(attr?.Value) ? null : attr.Value.Trim();
        }

        static string ReadIni(string key)
        {
            try
            {
                string ini = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RDP4me.ini");
                if (!File.Exists(ini)) return null;
                foreach (var raw in File.ReadAllLines(ini))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    if (string.Equals(line.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                    {
                        string v = line.Substring(eq + 1).Trim();
                        return v.Length > 0 ? v : null;
                    }
                }
            }
            catch { }
            return null;
        }

        static void ParseServer(string s, out string host, out int port)
        {
            host = s; port = DefaultPort;
            if (s.StartsWith("["))                       // [IPv6]:port
            {
                int end = s.IndexOf(']');
                if (end > 0)
                {
                    host = s.Substring(1, end - 1);
                    if (end + 2 < s.Length && s[end + 1] == ':') int.TryParse(s.Substring(end + 2), out port);
                }
            }
            else if (s.Count(c => c == ':') == 1)        // host:port
            {
                int i = s.IndexOf(':');
                host = s.Substring(0, i);
                if (!int.TryParse(s.Substring(i + 1), out port)) port = DefaultPort;
            }
        }

        static byte[] Sha256(string s)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(Encoding.UTF8.GetBytes(s));
        }
    }
}
