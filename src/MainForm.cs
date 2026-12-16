using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace RDP4me
{
    sealed class MainForm : Form
    {
        public static readonly Color Accent = Color.FromArgb(214, 64, 46);

        readonly Label _hostStatus, _viewStatus;
        readonly TextBox _target;
        readonly Button _connect, _cancel;
        readonly ListView _history;
        readonly Button _hConnect, _hRename, _hRemove;
        readonly ManualResetEvent _stop = new ManualResetEvent(false);
        volatile bool _closing;
        volatile TcpClient _ctrl;

        string _ctrlText = "Pripájam sa k serveru…";
        Color _ctrlColor = Color.Gray;

        HostSession _session;
        SessionIndicator _indicator;
        ClipboardSync _hostClip;

        volatile SecureChannel _pending;
        volatile bool _cancelled;

        public MainForm()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9.75F);
            Text = "RDP4me – vzdialená správa";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(660, 520);
            BackColor = Color.White;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // --- hlavička ---
            var header = new Panel { Dock = DockStyle.Top, Height = 50, BackColor = Accent };
            header.Controls.Add(new Label
            {
                Text = "RDP4me",
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 16F),
                AutoSize = true,
                Location = new Point(16, 9)
            });

            // --- obsah: dva stĺpce ---
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(16, 14, 16, 8) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var left = Column();
            left.Controls.Add(Caption("TOTO PRACOVISKO"));
            left.Controls.Add(Hint("Nadiktujte toto číslo technikovi:"));
            left.Controls.Add(new Label
            {
                Text = Config.FormatId(Config.MachineId),
                Font = new Font("Segoe UI", 28F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 30, 30),
                AutoSize = true,
                Margin = new Padding(0, 2, 0, 2)
            });
            var copy = new LinkLabel { Text = "Kopírovať ID", AutoSize = true, LinkColor = Accent, Margin = new Padding(2, 0, 0, 0) };
            copy.LinkClicked += (s, e) => { try { Clipboard.SetText(Config.MachineId); } catch { } };
            left.Controls.Add(copy);
            _hostStatus = new Label { AutoSize = true, MaximumSize = new Size(290, 0), Margin = new Padding(0, 14, 0, 0) };
            left.Controls.Add(_hostStatus);

            var right = Column();
            right.Controls.Add(Caption("OVLÁDAŤ VZDIALENÉ PC"));
            right.Controls.Add(Hint("ID vzdialeného PC:"));
            _target = new TextBox { Font = new Font("Segoe UI", 18F), Width = 230, MaxLength = 9, Margin = new Padding(0, 4, 0, 0) };
            _target.KeyPress += (s, e) =>
            {
                if (!char.IsControl(e.KeyChar) && (e.KeyChar < '0' || e.KeyChar > '9') && e.KeyChar != ' ') e.Handled = true;
            };
            right.Controls.Add(_target);

            _connect = new Button
            {
                Text = "Pripojiť",
                Size = new Size(120, 36),
                BackColor = Accent,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI Semibold", 10F),
                Margin = new Padding(0, 0, 8, 0)
            };
            _connect.FlatAppearance.BorderSize = 0;
            _connect.Click += (s, e) => OnConnect();
            _cancel = new Button { Text = "Zrušiť", Size = new Size(100, 36), Visible = false, FlatStyle = FlatStyle.System };
            _cancel.Click += (s, e) => { _cancelled = true; _pending?.Close(); };
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 10, 0, 0) };
            buttons.Controls.Add(_connect);
            buttons.Controls.Add(_cancel);
            right.Controls.Add(buttons);

            _viewStatus = new Label { AutoSize = true, MaximumSize = new Size(290, 0), Margin = new Padding(0, 10, 0, 0) };
            right.Controls.Add(_viewStatus);

            grid.Controls.Add(left, 0, 0);
            grid.Controls.Add(right, 1, 0);

            // --- päta ---
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 30,
                ColumnCount = 2,
                BackColor = Color.FromArgb(244, 244, 244),
                Padding = new Padding(12, 0, 12, 0)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.Controls.Add(new Label
            {
                Text = "Server: " + Config.ServerHost + ":" + Config.ServerPort,
                ForeColor = Color.Gray,
                AutoSize = true,
                Anchor = AnchorStyles.Left
            }, 0, 0);
            if (!IsAdmin())
            {
                var elevate = new LinkLabel { Text = "Spustiť ako správca", AutoSize = true, Anchor = AnchorStyles.Right, LinkColor = Accent };
                elevate.LinkClicked += (s, e) => RestartElevated();
                new ToolTip().SetToolTip(elevate, "Bez práv správcu technik nemôže ovládať okná spustené ako správca (napr. inštalátory).");
                footer.Controls.Add(elevate, 1, 0);
            }

            // --- história pripojení ---
            var hist = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 236,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(16, 0, 16, 10)
            };
            hist.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            hist.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            hist.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            hist.Controls.Add(Caption("POSLEDNÉ PRIPOJENIA"), 0, 0);

            _history = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                HideSelection = false,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                Margin = new Padding(0)
            };
            _history.Columns.Add("Názov", 300);
            _history.Columns.Add("ID", 110);
            _history.Columns.Add("Naposledy", 175);
            _history.SelectedIndexChanged += (s, e) =>
            {
                string id = SelectedHistoryId();
                bool sel = id != null;
                _hConnect.Enabled = _hRename.Enabled = _hRemove.Enabled = sel;
                if (sel) _target.Text = Config.FormatId(id);   // Enter / Pripojiť potom pripojí vybrané PC
            };
            _history.DoubleClick += (s, e) => ConnectSelected();
            _history.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.F2) { RenameSelected(); e.Handled = true; }
                else if (e.KeyCode == Keys.Delete) { RemoveSelected(); e.Handled = true; }
            };
            var menu = new ContextMenuStrip();
            menu.Items.Add("Pripojiť", null, (s, e) => ConnectSelected());
            menu.Items.Add("Premenovať…  (F2)", null, (s, e) => RenameSelected());
            menu.Items.Add("Odstrániť zo zoznamu  (Del)", null, (s, e) => RemoveSelected());
            menu.Opening += (s, e) => e.Cancel = SelectedHistoryId() == null;
            _history.ContextMenuStrip = menu;
            hist.Controls.Add(_history, 0, 1);

            _hConnect = new Button { Text = "Pripojiť", Size = new Size(100, 30), Enabled = false, Margin = new Padding(0, 8, 8, 0) };
            _hConnect.Click += (s, e) => ConnectSelected();
            _hRename = new Button { Text = "Premenovať…", Size = new Size(110, 30), Enabled = false, Margin = new Padding(0, 8, 8, 0) };
            _hRename.Click += (s, e) => RenameSelected();
            _hRemove = new Button { Text = "Odstrániť", Size = new Size(100, 30), Enabled = false, Margin = new Padding(0, 8, 0, 0) };
            _hRemove.Click += (s, e) => RemoveSelected();
            var hButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            hButtons.Controls.AddRange(new Control[] { _hConnect, _hRename, _hRemove });
            hist.Controls.Add(hButtons, 0, 2);

            // Poradie pridania určuje dokovanie: päta úplne dole, nad ňou história, zvyšok vyplní obsah.
            Controls.Add(grid);
            Controls.Add(hist);
            Controls.Add(header);
            Controls.Add(footer);
            grid.BringToFront();
            RefreshHistory();
            AcceptButton = _connect;
            ResumeLayout(false);
            PerformLayout();

            UpdateHostStatus();
        }

        static FlowLayoutPanel Column() => new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = new Padding(0)
        };

        static Label Caption(string t) => new Label
        {
            Text = t,
            AutoSize = true,
            ForeColor = Accent,
            Font = new Font("Segoe UI Semibold", 9F),
            Margin = new Padding(0, 0, 0, 6)
        };

        static Label Hint(string t) => new Label { Text = t, AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0) };

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            new Thread(ControlLoop) { IsBackground = true, Name = "RDP4me-control" }.Start();
            _target.Focus();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _closing = true;
            _stop.Set();
            try { _ctrl?.Close(); } catch { }
            _session?.Stop();
            _pending?.Close();
            base.OnFormClosing(e);
        }

        void UI(Action a)
        {
            if (IsDisposed) return;
            try { BeginInvoke(a); } catch { }
        }

        // ================= Spravované PC: spojenie so serverom =================

        void ControlLoop()
        {
            while (!_closing)
            {
                TcpClient c = null;
                System.Threading.Timer ping = null;
                try
                {
                    SetCtrl("Pripájam sa k serveru…", Color.Gray);
                    c = Wire.Connect(Config.ServerHost, Config.ServerPort);
                    _ctrl = c;
                    c.ReceiveTimeout = 15000;
                    var s = c.GetStream();
                    Wire.WriteLine(s, "HELLO " + Config.MachineId + " " + Config.MachineKey);
                    string r = Wire.ReadLine(s);
                    if (r == "ERR collision")
                    {
                        SetCtrl("Toto ID už na serveri používa iný počítač. Kontaktujte správcu.", Color.Firebrick);
                        c.Close();
                        _stop.WaitOne(60000);
                        continue;
                    }
                    if (r != "OK") throw new IOException(r ?? "spojenie prerušené");

                    SetCtrl("● Pripravené – čakám na pripojenie technika.", Color.SeaGreen);
                    var wl = new object();
                    ping = new System.Threading.Timer(_ =>
                    {
                        try { lock (wl) Wire.WriteLine(s, "PING"); } catch { }
                    }, null, 25000, 25000);
                    c.ReceiveTimeout = 70000;

                    while (!_closing)
                    {
                        string line = Wire.ReadLine(s);
                        if (line == null) break;
                        if (line.StartsWith("REQ "))
                        {
                            var p = line.Split(' ');
                            if (p.Length >= 3 && Config.IsValidId(p[2])) HostSession.Begin(p[1], p[2], this);
                        }
                    }
                }
                catch { }
                finally
                {
                    ping?.Dispose();
                    try { c?.Close(); } catch { }
                    _ctrl = null;
                }
                if (_closing) break;
                SetCtrl("● Server nie je dostupný – skúšam znova…", Color.Firebrick);
                _stop.WaitOne(5000);
            }
        }

        void SetCtrl(string text, Color color)
        {
            _ctrlText = text;
            _ctrlColor = color;
            UI(UpdateHostStatus);
        }

        void UpdateHostStatus()
        {
            if (_session != null)
            {
                _hostStatus.Text = "● Tento počítač ovláda PC " + Config.FormatId(_session.ViewerId) + ".";
                _hostStatus.ForeColor = Accent;
            }
            else
            {
                _hostStatus.Text = _ctrlText;
                _hostStatus.ForeColor = _ctrlColor;
            }
        }

        /// <summary>Zobrazí žiadosť o súhlas (volá sa z vlákna relácie, blokuje do rozhodnutia).</summary>
        public bool AskConsent(HostSession s)
        {
            try
            {
                return (bool)Invoke((Func<bool>)(() =>
                {
                    if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                    using (var f = new ConsentForm(s.ViewerId, s.VerifyCode))
                    {
                        s.ConsentCancel = () =>
                        {
                            try { f.BeginInvoke((Action)(() => f.DialogResult = DialogResult.Cancel)); } catch { }
                        };
                        if (!s.IsRunning) return false;
                        bool ok = f.ShowDialog() == DialogResult.Yes;
                        s.ConsentCancel = null;
                        return ok && s.IsRunning;
                    }
                }));
            }
            catch { return false; }
        }

        public void OnSessionStarted(HostSession s) => UI(() =>
        {
            _session = s;
            _indicator = new SessionIndicator(s.ViewerId, s.Stop);
            _indicator.Show();
            _hostClip = new ClipboardSync(this, s.Send, () => s.PendingBytes, false, null);
            UpdateHostStatus();
        });

        public void OnSessionEnded(HostSession s) => UI(() =>
        {
            if (_session != s) return;
            _session = null;
            _hostClip?.Dispose();
            _hostClip = null;
            if (_indicator != null) { _indicator.Close(); _indicator.Dispose(); _indicator = null; }
            UpdateHostStatus();
        });

        public void OnClipboardMessage(byte type, byte[] data) => _hostClip?.OnMessage(type, data);

        // ================= Technik: pripojenie na vzdialené PC =================

        void OnConnect()
        {
            string id = Config.NormalizeId(_target.Text);
            if (!Config.IsValidId(id)) { SetView("Zadajte 7-miestne ID vzdialeného PC.", Color.Firebrick); return; }
            if (id == Config.MachineId) { SetView("Nemôžete sa pripojiť na vlastný počítač.", Color.Firebrick); return; }

            _target.Text = Config.FormatId(id);
            _connect.Enabled = false;
            _cancelled = false;
            SetView("Pripájam sa…", Color.Gray);
            string desc = History.Describe(id);
            new Thread(() => ViewerConnect(id, desc)) { IsBackground = true, Name = "RDP4me-connect" }.Start();
        }

        // ================= História pripojení =================

        void RefreshHistory()
        {
            string selected = SelectedHistoryId();
            _history.BeginUpdate();
            _history.Items.Clear();
            foreach (var e in History.Items)
            {
                var item = new ListViewItem(e.Name.Length > 0 ? e.Name : "(bez názvu – F2 premenuje)") { Tag = e.Id };
                if (e.Name.Length == 0) item.ForeColor = Color.Gray;
                item.SubItems.Add(Config.FormatId(e.Id));
                item.SubItems.Add(e.LastUtc.Ticks == 0 ? "" : e.LastUtc.ToLocalTime().ToString("d. M. yyyy  HH:mm"));
                _history.Items.Add(item);
                if (e.Id == selected) item.Selected = true;
            }
            _history.EndUpdate();
        }

        string SelectedHistoryId() =>
            _history.SelectedItems.Count > 0 ? _history.SelectedItems[0].Tag as string : null;

        void ConnectSelected()
        {
            string id = SelectedHistoryId();
            if (id == null || !_connect.Enabled) return;
            _target.Text = Config.FormatId(id);
            OnConnect();
        }

        void RenameSelected()
        {
            string id = SelectedHistoryId();
            if (id == null) return;
            using (var dlg = new NameDialog(id, History.Find(id)?.Name ?? ""))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                History.Rename(id, dlg.Value);
            }
            RefreshHistory();
        }

        void RemoveSelected()
        {
            string id = SelectedHistoryId();
            if (id == null) return;
            if (MessageBox.Show(this, "Odstrániť " + History.Describe(id) + " zo zoznamu?", "RDP4me",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            History.Remove(id);
            RefreshHistory();
        }

        void ViewerConnect(string id, string fid)
        {
            TcpClient tcp = null;
            SecureChannel ch = null;
            bool handedOff = false;
            try
            {
                tcp = Wire.Connect(Config.ServerHost, Config.ServerPort);
                tcp.ReceiveTimeout = 30000;
                var s = tcp.GetStream();
                Wire.WriteLine(s, "CONNECT " + Config.MachineId + " " + id + " " + Config.MachineKey);
                string r = Wire.ReadLine(s);
                if (r == "ERR unauthorized")
                {
                    Done("Tento počítač nemá oprávnenie ovládať iné PC cez server " + Config.ServerHost +
                         ". Požiadajte správcu servera, aby pridal technika s ID " + Config.FormatId(Config.MachineId) + ".");
                    return;
                }
                if (r == "ERR offline") { Done(fid + " nie je online (RDP4me na ňom nebeží)."); return; }
                if (r == "ERR timeout") { Done(fid + " neodpovedá."); return; }
                if (r != "OK") { Done("Server odmietol pripojenie (" + (r ?? "spojenie prerušené") + ")."); return; }

                ch = new SecureChannel(tcp, false);
                tcp.ReceiveTimeout = 0;
                var chLocal = ch;
                UI(() =>
                {
                    _pending = chLocal;
                    _cancel.Visible = true;
                    SetView("Čakám, kým používateľ " + fid + " pripojenie potvrdí…\r\n\r\nKód overenia: " + chLocal.VerifyCode,
                        Color.FromArgb(40, 40, 40));
                });

                byte[] d = ch.Receive(out byte type);
                if (type == Msg.Denied) { Done(Wire.Utf8(d)); return; }
                if (type != Msg.Accepted || d.Length < 8) throw new IOException("Neočakávaná odpoveď.");

                int w = BitConverter.ToInt32(d, 0), h = BitConverter.ToInt32(d, 4);
                handedOff = true;
                var chv = ch;
                UI(() =>
                {
                    _pending = null;
                    _cancel.Visible = false;
                    _connect.Enabled = true;
                    SetView("Pripojené: " + fid + ".", Color.SeaGreen);
                    History.Touch(id);
                    RefreshHistory();
                    new ViewerForm(chv, id, History.Describe(id), w, h).Show();
                });
            }
            catch (SocketException) { Done("Server " + Config.ServerHost + " nie je dostupný."); }
            catch (Exception ex) { Done(_cancelled ? "Pripájanie zrušené." : "Pripojenie zlyhalo: " + ex.Message); }
            finally
            {
                if (!handedOff)
                {
                    if (ch != null) ch.Close();
                    else try { tcp?.Close(); } catch { }
                }
            }
        }

        void Done(string message) => UI(() =>
        {
            _pending = null;
            _cancel.Visible = false;
            _connect.Enabled = true;
            SetView(message, Color.Firebrick);
        });

        void SetView(string text, Color color)
        {
            _viewStatus.Text = text;
            _viewStatus.ForeColor = color;
        }

        // ================= Práva správcu =================

        static bool IsAdmin()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        void RestartElevated()
        {
            if (_session != null)
            {
                MessageBox.Show(this, "Najprv ukončite prebiehajúcu reláciu.", "RDP4me");
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--restarted") { Verb = "runas", UseShellExecute = true });
            }
            catch (Win32Exception) { return; } // používateľ UAC zrušil
            Program.ReleaseSingleInstance();
            Close();
        }
    }
}
