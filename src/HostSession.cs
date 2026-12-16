using System;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading;
using System.Windows.Forms;

namespace RDP4me
{
    /// <summary>
    /// Relácia na strane spravovaného PC: overenie súhlasu používateľa, posielanie obrazu, prijímanie vstupu.
    /// Kým používateľ nepotvrdí, žiadny vstup sa nevykoná a žiadny obraz neodíde.
    /// </summary>
    sealed class HostSession
    {
        static int _busy;

        readonly SecureChannel _ch;
        readonly MainForm _ui;
        readonly SemaphoreSlim _credits = new SemaphoreSlim(2, 2); // max. 2 rámce na ceste
        volatile bool _running = true;
        volatile bool _accepted;

        /// <summary>Po tomto čase bez myši a klávesnice od technika sa relácia sama ukončí.</summary>
        public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        long _lastInputMs;

        public readonly string ViewerId;
        public string VerifyCode => _ch.VerifyCode;
        public bool IsRunning => _running;

        /// <summary>Zavolá sa, ak technik odíde, kým je zobrazená žiadosť o súhlas.</summary>
        public volatile Action ConsentCancel;

        HostSession(SecureChannel ch, string viewerId, MainForm ui)
        {
            _ch = ch;
            ViewerId = viewerId;
            _ui = ui;
        }

        public static void Begin(string token, string viewerId, MainForm ui)
        {
            new Thread(() => Run(token, viewerId, ui)) { IsBackground = true, Name = "RDP4me-host" }.Start();
        }

        static void Run(string token, string viewerId, MainForm ui)
        {
            TcpClient tcp = null;
            SecureChannel ch = null;
            try
            {
                tcp = Wire.Connect(Config.ServerHost, Config.ServerPort);
                tcp.ReceiveTimeout = 30000;
                var s = tcp.GetStream();
                Wire.WriteLine(s, "ACCEPT " + token);
                if (Wire.ReadLine(s) != "OK") { tcp.Close(); return; }

                ch = new SecureChannel(tcp, true);
                tcp.ReceiveTimeout = 0;

                if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
                {
                    ch.Send(Msg.Denied, Wire.Utf8("Počítač je práve ovládaný v inej relácii."));
                    ch.Shutdown();
                    return;
                }
                new HostSession(ch, viewerId, ui).Start();
            }
            catch
            {
                if (ch != null) ch.Close();
                else tcp?.Close();
            }
        }

        void Start()
        {
            new Thread(ReaderLoop) { IsBackground = true, Name = "RDP4me-host-recv" }.Start();

            bool ok = _ui.AskConsent(this);
            if (!_running) return;
            if (!ok)
            {
                _ch.Send(Msg.Denied, Wire.Utf8("Používateľ vzdialeného PC pripojenie odmietol."));
                _ch.Shutdown();
                return;
            }

            var vs = SystemInformation.VirtualScreen;
            _accepted = true;
            Interlocked.Exchange(ref _lastInputMs, Clock.ElapsedMilliseconds);
            _ch.Send(Msg.Accepted, Wire.Pack(w => { w.Write(vs.Width); w.Write(vs.Height); }));
            _ui.OnSessionStarted(this);
            CaptureLoop();
        }

        /// <summary>Ukončenie relácie používateľom spravovaného PC.</summary>
        public void Stop()
        {
            _ch.Send(Msg.Bye);
            _ch.Shutdown();
        }

        public void Send(byte type, byte[] data) => _ch.Send(type, data);
        public long PendingBytes => _ch.PendingBytes;

        void ReaderLoop()
        {
            try
            {
                while (true)
                {
                    byte[] d = _ch.Receive(out byte t);
                    if (t == Msg.Bye) break;
                    if (_accepted) Handle(t, d);
                }
            }
            catch { }
            finally
            {
                _running = false;
                _ch.Close();
                ConsentCancel?.Invoke();
                if (_accepted) _ui.OnSessionEnded(this);
                Interlocked.Exchange(ref _busy, 0);
            }
        }

        void Handle(byte t, byte[] d)
        {
            try
            {
                switch (t)
                {
                    case Msg.FrameAck:
                        try { _credits.Release(); } catch (SemaphoreFullException) { }
                        break;
                    case Msg.MouseMove:
                        Touch();
                        if (d.Length >= 8) Injector.MoveTo(I(d, 0), I(d, 4));
                        break;
                    case Msg.MouseButton:
                        Touch();
                        if (d.Length >= 10) Injector.Button(d[0], d[1] != 0, I(d, 2), I(d, 6));
                        break;
                    case Msg.MouseWheel:
                        Touch();
                        if (d.Length >= 5) Injector.Wheel(I(d, 0), d[4] != 0);
                        break;
                    case Msg.Key:
                        Touch();
                        if (d.Length >= 10) Injector.Key(I(d, 0), I(d, 4), d[8] != 0, d[9] != 0);
                        break;
                    case Msg.Clipboard:
                    case Msg.ClipFiles:
                    case Msg.ClipData:
                    case Msg.ClipEnd:
                    case Msg.ClipCancel:
                        _ui.OnClipboardMessage(t, d);
                        break;
                }
            }
            catch { }
        }

        void Touch() => Interlocked.Exchange(ref _lastInputMs, Clock.ElapsedMilliseconds);

        // Ukončí reláciu, ak technik dlho nič nerobil. Technik dostane dôvod v správe Bye.
        bool IdleExpired()
        {
            if (Clock.ElapsedMilliseconds - Interlocked.Read(ref _lastInputMs) < (long)IdleTimeout.TotalMilliseconds) return false;
            if (_running)
            {
                _running = false;
                _ch.Send(Msg.Bye, Wire.Utf8("Spojenie bolo ukončené po " + (int)IdleTimeout.TotalMinutes + " minútach nečinnosti."));
                _ch.Shutdown();
            }
            return true;
        }

        void CaptureLoop()
        {
            var sw = Stopwatch.StartNew();
            using (var cap = new ScreenCapturer())
            {
                while (_running)
                {
                    if (IdleExpired()) break;
                    if (!_credits.Wait(300)) continue;

                    byte[] frame = null;
                    while (_running)
                    {
                        if (IdleExpired()) break;
                        long t0 = sw.ElapsedMilliseconds;
                        try { frame = cap.Capture(); }
                        catch { cap.ForceFull(); Thread.Sleep(500); continue; } // napr. zamknutá obrazovka / UAC
                        if (frame != null) break;
                        int wait = 40 - (int)(sw.ElapsedMilliseconds - t0);
                        if (wait > 0) Thread.Sleep(wait);
                    }
                    if (!_running) break;
                    _ch.Send(Msg.Frame, frame);
                    Thread.Sleep(15); // strop ~ 25–30 snímok/s
                }
            }
        }

        static int I(byte[] d, int off) => BitConverter.ToInt32(d, off);
    }
}
