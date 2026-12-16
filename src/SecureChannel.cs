using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace RDP4me
{
    /// <summary>
    /// End-to-end šifrovaný kanál medzi technikom a klientom (relay server obsah nevidí).
    /// ECDH P-256 výmena kľúčov, AES-256-CBC + HMAC-SHA256 (encrypt-then-MAC) s poradovým číslom správy.
    /// Obe strany zobrazia rovnaký 6-miestny kód overenia – ak sa zhoduje, nikto nesedí v strede spojenia.
    /// </summary>
    sealed class SecureChannel : IDisposable
    {
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("RDP4me/1");
        const int MaxFrame = 64 * 1024 * 1024;

        readonly TcpClient _tcp;
        readonly NetworkStream _s;
        readonly BlockingCollection<byte[]> _out = new BlockingCollection<byte[]>();
        Aes _enc;
        byte[] _decKey;
        HMACSHA256 _macOut, _macIn;
        long _seqOut, _seqIn;
        int _closed;
        long _pending;

        /// <summary>Koľko bajtov je zaradených, ale ešte neodoslaných.</summary>
        public long PendingBytes => Interlocked.Read(ref _pending);

        public string VerifyCode { get; private set; }
        public bool IsClosed => _closed != 0;

        public SecureChannel(TcpClient tcp, bool isHost)
        {
            _tcp = tcp;
            _s = tcp.GetStream();
            Handshake(isHost);
            new Thread(WriterLoop) { IsBackground = true, Name = "RDP4me-send" }.Start();
        }

        void Handshake(bool isHost)
        {
            using (var ecdh = new ECDiffieHellmanCng(256))
            {
                ecdh.KeyDerivationFunction = ECDiffieHellmanKeyDerivationFunction.Hash;
                ecdh.HashAlgorithm = CngAlgorithm.Sha256;
                byte[] mine = ecdh.PublicKey.ToByteArray();

                WriteBlock(Concat(Magic, mine));
                byte[] msg = ReadBlock(1024);
                if (msg.Length <= Magic.Length || !StartsWith(msg, Magic))
                    throw new IOException("Druhá strana používa nekompatibilnú verziu RDP4me.");
                byte[] theirs = new byte[msg.Length - Magic.Length];
                Buffer.BlockCopy(msg, Magic.Length, theirs, 0, theirs.Length);

                byte[] secret;
                using (var pk = ECDiffieHellmanCngPublicKey.FromByteArray(theirs, CngKeyBlobFormat.EccPublicBlob))
                    secret = ecdh.DeriveKeyMaterial(pk);

                byte[] transcript = isHost ? Concat(mine, theirs) : Concat(theirs, mine);
                Func<string, byte[]> kdf = label =>
                {
                    using (var h = new HMACSHA256(secret))
                        return h.ComputeHash(Concat(Encoding.ASCII.GetBytes(label), transcript));
                };

                byte[] h2vEnc = kdf("h2v-enc"), h2vMac = kdf("h2v-mac");
                byte[] v2hEnc = kdf("v2h-enc"), v2hMac = kdf("v2h-mac");

                _enc = Aes.Create();
                _enc.Mode = CipherMode.CBC;
                _enc.Padding = PaddingMode.PKCS7;
                _enc.Key = isHost ? h2vEnc : v2hEnc;
                _decKey = isHost ? v2hEnc : h2vEnc;
                _macOut = new HMACSHA256(isHost ? h2vMac : v2hMac);
                _macIn = new HMACSHA256(isHost ? v2hMac : h2vMac);

                uint code = BitConverter.ToUInt32(kdf("verify"), 0) % 1000000u;
                string c = code.ToString("D6");
                VerifyCode = c.Substring(0, 3) + " " + c.Substring(3);
            }
        }

        /// <summary>Zaradí správu na odoslanie (neblokuje).</summary>
        public void Send(byte type, byte[] data = null)
        {
            if (_closed != 0) return;
            int n = data?.Length ?? 0;
            var m = new byte[1 + n];
            m[0] = type;
            if (n > 0) Buffer.BlockCopy(data, 0, m, 1, n);
            Interlocked.Add(ref _pending, m.Length);
            try { _out.Add(m); }
            catch (InvalidOperationException) { Interlocked.Add(ref _pending, -m.Length); } // kanál sa práve zatvára
        }

        /// <summary>Odošle ešte zaradené správy a potom spojenie zatvorí.</summary>
        public void Shutdown()
        {
            try { _out.CompleteAdding(); } catch { }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            try { _out.CompleteAdding(); } catch { }
            try { _tcp.Close(); } catch { }
        }

        public void Dispose() => Close();

        void WriterLoop()
        {
            try
            {
                foreach (var plain in _out.GetConsumingEnumerable())
                {
                    byte[] frame = Seal(plain);
                    _s.Write(frame, 0, frame.Length);
                    Interlocked.Add(ref _pending, -plain.Length);
                }
            }
            catch { }
            finally { Close(); }
        }

        byte[] Seal(byte[] plain)
        {
            _enc.GenerateIV();
            byte[] iv = _enc.IV, ct;
            using (var e = _enc.CreateEncryptor()) ct = e.TransformFinalBlock(plain, 0, plain.Length);

            int body = 16 + ct.Length + 32;
            var f = new byte[4 + body];
            BitConverter.GetBytes(body).CopyTo(f, 0);
            Buffer.BlockCopy(iv, 0, f, 4, 16);
            Buffer.BlockCopy(ct, 0, f, 20, ct.Length);
            byte[] mac = Mac(_macOut, _seqOut++, f, 4, 16 + ct.Length);
            Buffer.BlockCopy(mac, 0, f, 20 + ct.Length, 32);
            return f;
        }

        /// <summary>Prijme ďalšiu správu (blokuje). Pri chybe alebo zatvorení vyhodí výnimku.</summary>
        public byte[] Receive(out byte type)
        {
            var hdr = new byte[4];
            Wire.ReadExactly(_s, hdr, 0, 4);
            int body = BitConverter.ToInt32(hdr, 0);
            if (body < 16 + 16 + 32 || body > MaxFrame || (body - 48) % 16 != 0)
                throw new IOException("Neplatná správa.");
            var b = new byte[body];
            Wire.ReadExactly(_s, b, 0, body);

            int ctLen = body - 48;
            byte[] mac = Mac(_macIn, _seqIn++, b, 0, 16 + ctLen);
            int diff = 0;
            for (int i = 0; i < 32; i++) diff |= mac[i] ^ b[16 + ctLen + i];
            if (diff != 0) throw new CryptographicException("Overenie integrity správy zlyhalo.");

            var iv = new byte[16];
            Buffer.BlockCopy(b, 0, iv, 0, 16);
            byte[] plain;
            using (var aes = Aes.Create())
            using (var d = aes.CreateDecryptor(_decKey, iv))
                plain = d.TransformFinalBlock(b, 16, ctLen);
            if (plain.Length < 1) throw new IOException("Prázdna správa.");

            type = plain[0];
            var data = new byte[plain.Length - 1];
            Buffer.BlockCopy(plain, 1, data, 0, data.Length);
            return data;
        }

        static byte[] Mac(HMACSHA256 h, long seq, byte[] buf, int off, int len)
        {
            h.Initialize();
            byte[] sb = BitConverter.GetBytes(seq);
            h.TransformBlock(sb, 0, 8, null, 0);
            h.TransformFinalBlock(buf, off, len);
            return h.Hash;
        }

        void WriteBlock(byte[] data)
        {
            var f = new byte[4 + data.Length];
            BitConverter.GetBytes(data.Length).CopyTo(f, 0);
            Buffer.BlockCopy(data, 0, f, 4, data.Length);
            _s.Write(f, 0, f.Length);
        }

        byte[] ReadBlock(int max)
        {
            var hdr = new byte[4];
            Wire.ReadExactly(_s, hdr, 0, 4);
            int n = BitConverter.ToInt32(hdr, 0);
            if (n <= 0 || n > max) throw new IOException("Neplatná úvodná správa.");
            var b = new byte[n];
            Wire.ReadExactly(_s, b, 0, n);
            return b;
        }

        static byte[] Concat(byte[] a, byte[] b)
        {
            var r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }

        static bool StartsWith(byte[] a, byte[] prefix)
        {
            for (int i = 0; i < prefix.Length; i++) if (a[i] != prefix[i]) return false;
            return true;
        }
    }
}
