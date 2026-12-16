using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace RDP4me
{
    /// <summary>
    /// Synchronizácia schránky medzi technikom a vzdialeným PC: text aj súbory a priečinky
    /// (Kopírovať / Ctrl+C aj Vystrihnúť / Ctrl+X). Zmeny hlási priamo Windows (WM_CLIPBOARDUPDATE).
    /// Súbory sa po skopírovaní hneď prenesú do dočasného priečinka na druhej strane a až potom sa
    /// vložia do jej schránky – počas prenosu je schránka na druhej strane prázdna, aby sa omylom
    /// nevložil starý obsah.
    /// </summary>
    sealed class ClipboardSync : NativeWindow, IDisposable
    {
        public const long MaxFilesBytes = 2L * 1024 * 1024 * 1024;
        const int MaxEntries = 100000;
        const int MaxText = 1000000;
        const int Chunk = 256 * 1024;
        const int WM_CLIPBOARDUPDATE = 0x031D;
        const int DROPEFFECT_COPY = 1, DROPEFFECT_MOVE = 2;

        static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "RDP4me", "schranka");

        sealed class Entry
        {
            public string Rel;   // relatívna cesta (prvá časť = položka vložená do schránky)
            public bool Dir;
            public long Size;
            public string Src;   // len pri odosielaní
        }

        sealed class TooBigException : Exception
        {
            public TooBigException(string m) : base(m) { }
        }

        readonly Control _ui;
        readonly Action<byte, byte[]> _send;
        readonly Func<long> _pending;
        readonly Action<string> _status;
        readonly System.Windows.Forms.Timer _debounce = new System.Windows.Forms.Timer { Interval = 120 };
        readonly System.Windows.Forms.Timer _statusClear = new System.Windows.Forms.Timer { Interval = 6000 };
        string _last;        // podpis obsahu, ktorý už druhá strana pozná (aby sa neposielal späť)
        int _retries;
        int _txId;           // mení sa pri každej zmene schránky; bežiaci prenos so starým číslom skončí
        volatile bool _disposed;

        // príjem súborov (vlákno čítajúce zo siete)
        readonly object _rx = new object();
        int _rxId = -1;
        string _rxDir, _prevRxDir;
        List<Entry> _rxEntries;
        int _rxEffect, _rxIndex;
        long _rxWritten, _rxDone, _rxTotal;
        int _rxPct;
        FileStream _rxFile;

        /// <param name="send">odoslanie správy druhej strane</param>
        /// <param name="pending">koľko bajtov ešte čaká na odoslanie (spomalenie prenosu súborov, aby obraz nezamrzol)</param>
        /// <param name="sendInitial">hneď poslať aktuálny text zo schránky</param>
        /// <param name="status">zobrazenie stavu prenosu (môže byť null)</param>
        public ClipboardSync(Control ui, Action<byte, byte[]> send, Func<long> pending, bool sendInitial, Action<string> status)
        {
            _ui = ui;
            _send = send;
            _pending = pending;
            _status = status;
            _debounce.Tick += (s, e) => { _debounce.Stop(); OnChanged(); };
            _statusClear.Tick += (s, e) => { _statusClear.Stop(); _status?.Invoke(""); };

            CleanupOld();

            ReadClipboard(out string text, out string[] files, out _);
            _last = Signature(text, files);
            if (sendInitial && text != null && text.Length <= MaxText) _send(Msg.Clipboard, Wire.Utf8(text));

            CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
            Native.AddClipboardFormatListener(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_CLIPBOARDUPDATE && !_disposed)
            {
                // aplikácie často zapisujú do schránky viac formátov za sebou – chvíľu počkáme
                _retries = 0;
                _debounce.Stop();
                _debounce.Start();
            }
            base.WndProc(ref m);
        }

        // ================= odosielanie =================

        void OnChanged()
        {
            if (_disposed) return;
            if (!ReadClipboard(out string text, out string[] files, out int effect))
            {
                if (++_retries <= 10) _debounce.Start(); // schránku má práve otvorenú iná aplikácia
                return;
            }
            string sig = Signature(text, files);
            if (sig == null || sig == _last) return;
            _last = sig;
            int id = Interlocked.Increment(ref _txId);

            if (files != null)
                new Thread(() => SendFiles(id, files, effect)) { IsBackground = true, Name = "RDP4me-clip-send" }.Start();
            else if (text.Length <= MaxText)
                _send(Msg.Clipboard, Wire.Utf8(text));
        }

        void SendFiles(int id, string[] files, int effect)
        {
            bool started = false;
            try
            {
                Status("Schránka: pripravujem súbory…", false);
                var list = new List<Entry>();
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long total = 0;
                foreach (string f in files)
                {
                    if (Cancelled(id)) return;
                    string path = f.TrimEnd('\\', '/');
                    string name = Path.GetFileName(path);
                    if (string.IsNullOrEmpty(name)) throw new TooBigException("celé disky sa cez schránku neprenášajú");
                    name = Unique(name, used);
                    if (Directory.Exists(path)) AddDir(path, name, list, ref total, id);
                    else if (File.Exists(path)) AddFile(path, name, list, ref total);
                }
                if (list.Count == 0 || Cancelled(id)) return;

                int files_ = list.Count(e => !e.Dir);
                _send(Msg.ClipFiles, Wire.Pack(w =>
                {
                    w.Write(id);
                    w.Write(effect);
                    w.Write(total);
                    w.Write(list.Count);
                    foreach (var e in list)
                    {
                        w.Write(e.Rel);
                        w.Write(e.Dir);
                        w.Write(e.Size);
                    }
                }));
                started = true;

                long done = 0;
                int pct = -1;
                var buf = new byte[Chunk];
                for (int i = 0; i < list.Count; i++)
                {
                    var e = list[i];
                    if (e.Dir || e.Size == 0) continue;
                    using (var fs = new FileStream(e.Src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Chunk))
                    {
                        long left = e.Size;
                        while (left > 0)
                        {
                            while (_pending() > 4 * Chunk)
                            {
                                if (Cancelled(id)) { _send(Msg.ClipCancel, BitConverter.GetBytes(id)); return; }
                                Thread.Sleep(5);
                            }
                            if (Cancelled(id)) { _send(Msg.ClipCancel, BitConverter.GetBytes(id)); return; }
                            int n = fs.Read(buf, 0, (int)Math.Min(Chunk, left));
                            if (n <= 0) throw new IOException("súbor " + e.Rel + " sa počas prenosu zmenil");
                            int idx = i;
                            _send(Msg.ClipData, Wire.Pack(w => { w.Write(id); w.Write(idx); w.Write(buf, 0, n); }));
                            left -= n;
                            done += n;
                            int p = total > 0 ? (int)(done * 100 / total) : 100;
                            if (p != pct) { pct = p; Status("Schránka: odosielam súbory " + p + " % (" + Mb(done) + " / " + Mb(total) + ")", false); }
                        }
                    }
                }
                if (Cancelled(id)) { _send(Msg.ClipCancel, BitConverter.GetBytes(id)); return; }
                _send(Msg.ClipEnd, BitConverter.GetBytes(id));
                Status("Schránka: odoslané (" + Count(files_) + ", " + Mb(total) + ")", true);
            }
            catch (Exception ex)
            {
                if (started) _send(Msg.ClipCancel, BitConverter.GetBytes(id));
                if (!Cancelled(id)) Status("Schránka: súbory sa nepreniesli – " + ex.Message, true);
            }
        }

        void AddDir(string path, string rel, List<Entry> list, ref long total, int id)
        {
            if (Cancelled(id)) throw new OperationCanceledException();
            list.Add(new Entry { Rel = rel, Dir = true });
            CheckLimits(list, total);
            var di = new DirectoryInfo(path);
            foreach (var d in di.EnumerateDirectories())
            {
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue; // odkazy (junction) – ochrana pred slučkou
                AddDir(d.FullName, rel + "\\" + d.Name, list, ref total, id);
            }
            foreach (var f in di.EnumerateFiles())
                AddFile(f.FullName, rel + "\\" + f.Name, list, ref total);
        }

        static void AddFile(string path, string rel, List<Entry> list, ref long total)
        {
            long size = new FileInfo(path).Length;
            list.Add(new Entry { Rel = rel, Size = size, Src = path });
            total += size;
            CheckLimits(list, total);
        }

        static void CheckLimits(List<Entry> list, long total)
        {
            if (total > MaxFilesBytes) throw new TooBigException("spolu viac ako " + Mb(MaxFilesBytes));
            if (list.Count > MaxEntries) throw new TooBigException("viac ako " + MaxEntries + " položiek");
        }

        static string Unique(string name, HashSet<string> used)
        {
            string n = name;
            for (int i = 2; !used.Add(n); i++) n = Path.GetFileNameWithoutExtension(name) + " (" + i + ")" + Path.GetExtension(name);
            return n;
        }

        // ================= príjem (volá sa z vlákna čítajúceho zo siete) =================

        public void OnMessage(byte t, byte[] d)
        {
            if (_disposed) return;
            try
            {
                switch (t)
                {
                    case Msg.Clipboard: OnText(Wire.Utf8(d)); break;
                    case Msg.ClipFiles: RxBegin(d); break;
                    case Msg.ClipData: RxData(d); break;
                    case Msg.ClipEnd: RxEnd(d); break;
                    case Msg.ClipCancel:
                        lock (_rx)
                            if (d.Length >= 4 && BitConverter.ToInt32(d, 0) == _rxId)
                            {
                                RxAbort();
                                Status("", false);
                            }
                        break;
                }
            }
            catch (Exception ex)
            {
                lock (_rx) RxAbort();
                Status("Schránka: súbory sa nepreniesli – " + ex.Message, true);
            }
        }

        void OnText(string text)
        {
            lock (_rx) RxAbort();
            if (string.IsNullOrEmpty(text)) return;
            UI(() =>
            {
                _last = Signature(text, null);
                try { Clipboard.SetText(text); } catch { }
            });
        }

        void RxBegin(byte[] d)
        {
            lock (_rx)
            {
                RxAbort();
                var list = new List<Entry>();
                int id, effect;
                long total;
                using (var r = new BinaryReader(new MemoryStream(d)))
                {
                    id = r.ReadInt32();
                    effect = r.ReadInt32();
                    total = r.ReadInt64();
                    int n = r.ReadInt32();
                    if (n <= 0 || n > MaxEntries || total < 0 || total > MaxFilesBytes) throw new InvalidDataException("neplatný zoznam súborov");
                    for (int i = 0; i < n; i++)
                    {
                        var e = new Entry { Rel = r.ReadString(), Dir = r.ReadBoolean(), Size = r.ReadInt64() };
                        if (e.Size < 0 || (e.Dir && e.Size != 0)) throw new InvalidDataException("neplatný zoznam súborov");
                        list.Add(e);
                    }
                }
                if (list.Where(e => !e.Dir).Sum(e => e.Size) != total) throw new InvalidDataException("neplatný zoznam súborov");

                string dir = Path.Combine(TempRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                Directory.CreateDirectory(dir);
                _rxDir = dir; // od tejto chvíle ho RxAbort zmaže
                string root = Path.GetFullPath(dir) + "\\";
                foreach (var e in list)
                {
                    string full = SafePath(root, e.Rel);
                    if (e.Dir) Directory.CreateDirectory(full);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(full));
                        File.Create(full).Dispose();
                    }
                }

                _rxId = id;
                _rxEntries = list;
                _rxEffect = effect;
                _rxIndex = -1;
                _rxWritten = _rxDone = 0;
                _rxTotal = total;
                _rxPct = -1;
            }
            // starý obsah schránky preč, aby sa počas prenosu omylom nevložil
            UI(() =>
            {
                _last = null;
                try { Clipboard.Clear(); } catch { }
            });
            Status("Schránka: prijímam súbory…", false);
        }

        static string SafePath(string root, string rel)
        {
            if (string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel) || rel.IndexOf(':') >= 0 ||
                rel.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                throw new InvalidDataException("neplatný názov súboru");
            foreach (string part in rel.Split('\\', '/'))
                if (part.Length == 0 || part == "." || part == ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("neplatný názov súboru");
            string full = Path.GetFullPath(Path.Combine(root, rel));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("neplatný názov súboru");
            return full;
        }

        void RxData(byte[] d)
        {
            lock (_rx)
            {
                if (d.Length < 8 || BitConverter.ToInt32(d, 0) != _rxId || _rxEntries == null) return;
                int idx = BitConverter.ToInt32(d, 4);
                int len = d.Length - 8;
                if (idx < 0 || idx >= _rxEntries.Count || idx < _rxIndex) throw new InvalidDataException("neplatné dáta");
                var e = _rxEntries[idx];
                if (e.Dir) throw new InvalidDataException("neplatné dáta");
                if (idx != _rxIndex)
                {
                    _rxFile?.Dispose();
                    _rxFile = null;
                    _rxIndex = idx;
                    _rxWritten = 0;
                    _rxFile = new FileStream(Path.Combine(_rxDir, e.Rel), FileMode.Create, FileAccess.Write, FileShare.Read, Chunk);
                }
                if (_rxWritten + len > e.Size) throw new InvalidDataException("neplatné dáta");
                _rxFile.Write(d, 8, len);
                _rxWritten += len;
                _rxDone += len;
                int p = _rxTotal > 0 ? (int)(_rxDone * 100 / _rxTotal) : 100;
                if (p != _rxPct)
                {
                    _rxPct = p;
                    Status("Schránka: prijímam súbory " + p + " % (" + Mb(_rxDone) + " / " + Mb(_rxTotal) + ")", false);
                }
            }
        }

        void RxEnd(byte[] d)
        {
            string[] tops;
            int effect, count;
            long total;
            lock (_rx)
            {
                if (d.Length < 4 || BitConverter.ToInt32(d, 0) != _rxId || _rxEntries == null) return;
                _rxFile?.Dispose();
                _rxFile = null;
                foreach (var e in _rxEntries)
                    if (!e.Dir && new FileInfo(Path.Combine(_rxDir, e.Rel)).Length != e.Size)
                        throw new IOException("prenos nebol úplný");

                tops = _rxEntries.Where(e => e.Rel.IndexOf('\\') < 0 && e.Rel.IndexOf('/') < 0)
                                 .Select(e => Path.Combine(_rxDir, e.Rel)).ToArray();
                effect = _rxEffect;
                count = _rxEntries.Count(e => !e.Dir);
                total = _rxTotal;

                // predchádzajúci prijatý balík už v schránke nie je – zmažeme ho
                string old = _prevRxDir;
                if (old != null) ThreadPool.QueueUserWorkItem(_ => TryDelete(old));
                _prevRxDir = _rxDir;
                _rxDir = null;
                _rxEntries = null;
                _rxId = -1;
            }

            UI(() =>
            {
                try
                {
                    var data = new DataObject();
                    var sc = new StringCollection();
                    sc.AddRange(tops);
                    data.SetFileDropList(sc);
                    // Vystrihnúť na druhej strane: súbor sa z dočasného priečinka pri vložení presunie.
                    // Pôvodný súbor na druhom PC zostáva (vzdialené mazanie z bezpečnostných dôvodov nerobíme).
                    int fx = (effect & DROPEFFECT_MOVE) != 0 && (effect & DROPEFFECT_COPY) == 0 ? DROPEFFECT_MOVE : DROPEFFECT_COPY;
                    data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(fx)));
                    _last = Signature(null, tops);
                    Clipboard.SetDataObject(data, true, 10, 100);
                }
                catch { }
            });
            Status("Schránka: " + Count(count) + " (" + Mb(total) + ") pripravené – vložte cez Ctrl+V", true);
        }

        // musí sa volať v lock(_rx)
        void RxAbort()
        {
            _rxFile?.Dispose();
            _rxFile = null;
            _rxEntries = null;
            _rxId = -1;
            string dir = _rxDir;
            _rxDir = null;
            if (dir != null) ThreadPool.QueueUserWorkItem(_ => TryDelete(dir));
        }

        // ================= pomocné =================

        static bool ReadClipboard(out string text, out string[] files, out int effect)
        {
            text = null;
            files = null;
            effect = DROPEFFECT_COPY;
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var list = Clipboard.GetFileDropList();
                    if (list.Count > 0)
                    {
                        files = list.Cast<string>().ToArray();
                        if (Clipboard.GetData("Preferred DropEffect") is MemoryStream ms && ms.Length >= 4)
                        {
                            var b = new byte[4];
                            ms.Read(b, 0, 4);
                            effect = BitConverter.ToInt32(b, 0);
                        }
                        return true;
                    }
                }
                if (Clipboard.ContainsText()) text = Clipboard.GetText();
                return true;
            }
            catch { return false; }
        }

        static string Signature(string text, string[] files)
        {
            if (files != null && files.Length > 0) return "F:" + string.Join("|", files);
            if (text != null) return "T:" + text;
            return null;
        }

        bool Cancelled(int id) => Volatile.Read(ref _txId) != id;

        static string Mb(long b) => b < 1024 * 1024 ? Math.Max(1, (b + 1023) / 1024) + " kB" : (b / (1024.0 * 1024)).ToString("0.#") + " MB";

        static string Count(int n) => n == 1 ? "1 súbor" : n >= 2 && n <= 4 ? n + " súbory" : n + " súborov";

        void UI(Action a)
        {
            try { _ui.BeginInvoke((Action)(() => { if (!_disposed) a(); })); } catch { }
        }

        void Status(string text, bool transient)
        {
            if (_status == null) return;
            UI(() =>
            {
                _statusClear.Stop();
                _status(text);
                if (transient && text.Length > 0) _statusClear.Start();
            });
        }

        static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        // pozostatky z predchádzajúcich spustení (staršie ako deň – mohli ešte byť v schránke)
        static void CleanupOld()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (!Directory.Exists(TempRoot)) return;
                    foreach (var d in new DirectoryInfo(TempRoot).GetDirectories())
                        if (d.CreationTime < DateTime.Now.AddDays(-1)) TryDelete(d.FullName);
                }
                catch { }
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Increment(ref _txId);
            try { Native.RemoveClipboardFormatListener(Handle); } catch { }
            DestroyHandle();
            _debounce.Dispose();
            _statusClear.Dispose();
            lock (_rx) RxAbort();
        }
    }
}
