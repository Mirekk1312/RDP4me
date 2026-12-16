using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace RDP4me
{
    /// <summary>Okno technika: zobrazuje vzdialenú obrazovku a posiela myš, klávesnicu a schránku.</summary>
    sealed class ViewerForm : Form
    {
        readonly SecureChannel _ch;
        readonly string _targetId;
        readonly RemoteView _view;
        readonly Button _fsButton;
        readonly object _lock = new object();
        readonly Dictionary<int, (int scan, bool ext)> _down = new Dictionary<int, (int, bool)>();

        Bitmap _remote;
        volatile int _rw, _rh;
        KeyboardHook _hook;
        ClipboardSync _clip;
        IntPtr _hwnd;
        volatile bool _userClosing;
        bool _fullscreen;
        FormWindowState _prevState;
        int _lastX = -1, _lastY = -1;
        Label _info, _clipInfo;
        string _infoText;
        volatile string _byeReason;
        readonly System.Diagnostics.Stopwatch _sinceInput = System.Diagnostics.Stopwatch.StartNew();
        readonly System.Windows.Forms.Timer _idleTimer = new System.Windows.Forms.Timer { Interval = 1000 };

        public ViewerForm(SecureChannel ch, string targetId, string description, int width, int height)
        {
            _ch = ch;
            _targetId = targetId;
            _rw = width;
            _rh = height;

            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9.5F);
            Text = description + " – RDP4me";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1280, 800);
            WindowState = FormWindowState.Maximized;
            BackColor = Color.FromArgb(28, 28, 28);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            _view = new RemoteView(this) { Dock = DockStyle.Fill };

            var bar = new Panel { Dock = DockStyle.Top, Height = 36, BackColor = Color.FromArgb(45, 45, 48) };
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(0, 3, 6, 0)
            };
            _fsButton = BarButton("Celá obrazovka");
            _fsButton.Click += (s, e) => ToggleFullscreen();
            var disconnect = BarButton("Odpojiť");
            disconnect.BackColor = MainForm.Accent;
            disconnect.Click += (s, e) => Close();
            buttons.Controls.Add(_fsButton);
            buttons.Controls.Add(disconnect);
            _info = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = Color.Gainsboro,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 0, 0, 0),
                Text = _infoText = "Ovládate: " + description + "     ·     kód overenia " + ch.VerifyCode
            };
            _clipInfo = new Label
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                ForeColor = Color.LightSkyBlue,
                TextAlign = ContentAlignment.MiddleRight,
                Padding = new Padding(0, 0, 8, 0)
            };
            bar.Controls.Add(_info);
            bar.Controls.Add(_clipInfo);
            bar.Controls.Add(buttons);
            _info.BringToFront();

            Controls.Add(_view);
            Controls.Add(bar);
            _view.BringToFront();
            ResumeLayout(false);
        }

        static Button BarButton(string text)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(70, 70, 74),
                Margin = new Padding(4, 0, 0, 0),
                TabStop = false
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _hwnd = Handle;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _hook = new KeyboardHook(() => Native.GetForegroundWindow() == _hwnd, OnLocalKey);
            _clip = new ClipboardSync(this, (t, d) => _ch.Send(t, d), () => _ch.PendingBytes, true, s => _clipInfo.Text = s);
            _idleTimer.Tick += (s, a) => UpdateIdleWarning();
            _idleTimer.Start();
            new Thread(ReaderLoop) { IsBackground = true, Name = "RDP4me-view-recv" }.Start();
            _view.Focus();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            ReleaseKeys();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _userClosing = true;
            _idleTimer.Stop();
            _hook?.Dispose();
            _hook = null;
            _clip?.Dispose();
            _clip = null;
            ReleaseKeys();
            _ch.Send(Msg.Bye);
            _ch.Shutdown();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            lock (_lock) { _remote?.Dispose(); _remote = null; }
        }

        // ---------------- príjem ----------------

        void ReaderLoop()
        {
            try
            {
                while (true)
                {
                    byte[] d = _ch.Receive(out byte t);
                    if (t == Msg.Frame) ApplyFrame(d);
                    else if (t >= Msg.Clipboard && t <= Msg.ClipCancel) _clip?.OnMessage(t, d);
                    else if (t == Msg.Bye) { _byeReason = Wire.Utf8(d); break; }
                }
            }
            catch { }
            finally
            {
                _ch.Close();
                if (!_userClosing)
                {
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            if (IsDisposed || _userClosing) return;
                            ReleaseKeys();
                            string why = string.IsNullOrWhiteSpace(_byeReason) ? "" : "\r\n\r\n" + _byeReason;
                            MessageBox.Show(this, "Spojenie s PC " + Config.FormatId(_targetId) + " bolo ukončené." + why,
                                "RDP4me", MessageBoxButtons.OK, MessageBoxIcon.Information);
                            Close();
                        }));
                    }
                    catch { }
                }
            }
        }

        void ApplyFrame(byte[] d)
        {
            int w = BitConverter.ToInt32(d, 0), h = BitConverter.ToInt32(d, 4), n = BitConverter.ToInt32(d, 8);
            int p = 12;
            var tiles = new List<(int x, int y, Image img)>(n);
            try
            {
                for (int i = 0; i < n; i++)
                {
                    int x = BitConverter.ToInt32(d, p), y = BitConverter.ToInt32(d, p + 4), len = BitConverter.ToInt32(d, p + 8);
                    p += 12;
                    if (len <= 0 || p + len > d.Length) throw new InvalidDataException();
                    tiles.Add((x, y, Image.FromStream(new MemoryStream(d, p, len))));
                    p += len;
                }

                lock (_lock)
                {
                    if (_userClosing) return;
                    if (_remote == null || _remote.Width != w || _remote.Height != h)
                    {
                        _remote?.Dispose();
                        _remote = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                        _rw = w;
                        _rh = h;
                    }
                    using (var g = Graphics.FromImage(_remote))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        foreach (var t in tiles)
                            g.DrawImage(t.img, new Rectangle(t.x, t.y, t.img.Width, t.img.Height));
                    }
                }
            }
            finally
            {
                foreach (var t in tiles) t.img.Dispose();
            }

            _ch.Send(Msg.FrameAck);
            try { _view.BeginInvoke((Action)(() => _view.Invalidate())); } catch { }
        }

        // ---------------- odosielanie vstupu ----------------

        void OnLocalKey(int vk, int scan, bool ext, bool up)
        {
            if (up) _down.Remove(vk); else _down[vk] = (scan, ext);
            SendKey(vk, scan, ext, up);
        }

        // V poslednej minúte pred odpojením pre nečinnosť ukazuje na lište odpočítavanie.
        void UpdateIdleWarning()
        {
            var left = HostSession.IdleTimeout - _sinceInput.Elapsed;
            if (left > TimeSpan.FromMinutes(1))
            {
                if (_info.Text != _infoText) { _info.Text = _infoText; _info.ForeColor = Color.Gainsboro; }
                return;
            }
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            _info.Text = _infoText + "     ·     odpojenie pre nečinnosť o " + (int)left.TotalMinutes + ":" + left.Seconds.ToString("00") + " – pohnite myšou";
            _info.ForeColor = Color.Orange;
        }

        void SendKey(int vk, int scan, bool ext, bool up)
        {
            _sinceInput.Restart();
            SendKeyRaw(vk, scan, ext, up);
        }

        void SendKeyRaw(int vk, int scan, bool ext, bool up) =>
            _ch.Send(Msg.Key, Wire.Pack(w =>
            {
                w.Write(vk);
                w.Write(scan);
                w.Write((byte)(ext ? 1 : 0));
                w.Write((byte)(up ? 1 : 0));
            }));

        // Pri prepnutí z okna pustíme klávesy, ktoré zostali stlačené na vzdialenom PC.
        void ReleaseKeys()
        {
            foreach (var kv in _down) SendKey(kv.Key, kv.Value.scan, kv.Value.ext, true);
            _down.Clear();
        }

        void SendMove(int x, int y)
        {
            if (x == _lastX && y == _lastY) return;
            _lastX = x;
            _lastY = y;
            _sinceInput.Restart();
            _ch.Send(Msg.MouseMove, Wire.Pack(w => { w.Write(x); w.Write(y); }));
        }

        void SendButton(MouseButtons b, bool down, int x, int y)
        {
            byte code;
            switch (b)
            {
                case MouseButtons.Left: code = 1; break;
                case MouseButtons.Right: code = 2; break;
                case MouseButtons.Middle: code = 3; break;
                case MouseButtons.XButton1: code = 4; break;
                case MouseButtons.XButton2: code = 5; break;
                default: return;
            }
            _lastX = x;
            _lastY = y;
            _sinceInput.Restart();
            _ch.Send(Msg.MouseButton, Wire.Pack(w =>
            {
                w.Write(code);
                w.Write((byte)(down ? 1 : 0));
                w.Write(x);
                w.Write(y);
            }));
        }

        void SendWheel(int delta)
        {
            _sinceInput.Restart();
            SendWheelRaw(delta);
        }

        void SendWheelRaw(int delta) =>
            _ch.Send(Msg.MouseWheel, Wire.Pack(w => { w.Write(delta); w.Write((byte)0); }));

        void ToggleFullscreen()
        {
            if (!_fullscreen)
            {
                _prevState = WindowState;
                WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Maximized;
                _fsButton.Text = "Okno";
            }
            else
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                WindowState = _prevState;
                _fsButton.Text = "Celá obrazovka";
            }
            _fullscreen = !_fullscreen;
            _view.Focus();
        }

        // ---------------- plocha so vzdialeným obrazom ----------------

        sealed class RemoteView : Control
        {
            readonly ViewerForm _o;

            public RemoteView(ViewerForm owner)
            {
                _o = owner;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.UserPaint | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
                BackColor = Color.FromArgb(28, 28, 28);
                TabStop = true;
            }

            Rectangle Dest(int rw, int rh)
            {
                double s = Math.Min(1.0, Math.Min(Width / (double)rw, Height / (double)rh));
                int dw = Math.Max(1, (int)(rw * s)), dh = Math.Max(1, (int)(rh * s));
                return new Rectangle((Width - dw) / 2, (Height - dh) / 2, dw, dh);
            }

            bool Map(Point p, out int x, out int y)
            {
                int rw = _o._rw, rh = _o._rh;
                x = y = 0;
                if (rw <= 0 || rh <= 0 || Width <= 0 || Height <= 0) return false;
                var r = Dest(rw, rh);
                x = (int)((p.X - r.X) * (double)rw / r.Width);
                y = (int)((p.Y - r.Y) * (double)rh / r.Height);
                x = Math.Max(0, Math.Min(rw - 1, x));
                y = Math.Max(0, Math.Min(rh - 1, y));
                return true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                lock (_o._lock)
                {
                    var bmp = _o._remote;
                    if (bmp == null)
                    {
                        TextRenderer.DrawText(g, "Načítavam obraz…", Font, ClientRectangle, Color.Gray,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                        return;
                    }
                    var r = Dest(bmp.Width, bmp.Height);
                    if (r.Width == bmp.Width && r.Height == bmp.Height)
                    {
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                    }
                    else
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    }
                    g.DrawImage(bmp, r);
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (Map(e.Location, out int x, out int y)) _o.SendMove(x, y);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                Focus();
                base.OnMouseDown(e);
                if (Map(e.Location, out int x, out int y)) _o.SendButton(e.Button, true, x, y);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (Map(e.Location, out int x, out int y)) _o.SendButton(e.Button, false, x, y);
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                _o.SendWheel(e.Delta);
            }

            protected override bool IsInputKey(Keys keyData) => true;
        }
    }
}
