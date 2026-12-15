using System;
using System.Drawing;
using System.Media;
using System.Windows.Forms;

namespace RDP4me
{
    /// <summary>Žiadosť o povolenie vzdialeného ovládania – zobrazí sa používateľovi spravovaného PC.</summary>
    sealed class ConsentForm : Form
    {
        const int TimeoutSeconds = 60;

        readonly Timer _timer = new Timer { Interval = 1000 };
        readonly Label _countdown;
        int _left = TimeoutSeconds;

        public ConsentForm(string viewerId, string verifyCode)
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 10F);
            Text = "RDP4me – žiadosť o vzdialené ovládanie";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ShowInTaskbar = true;
            BackColor = Color.White;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(22, 18, 22, 16);

            var flow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                Location = new Point(22, 18)
            };

            flow.Controls.Add(new Label
            {
                Text = "Technik z PC " + Config.FormatId(viewerId) + " žiada o úplné ovládanie tohto počítača.",
                Font = new Font("Segoe UI Semibold", 12.5F),
                ForeColor = MainForm.Accent,
                AutoSize = true,
                MaximumSize = new Size(460, 0),
                Margin = new Padding(0, 0, 0, 10)
            });
            flow.Controls.Add(new Label
            {
                Text = "Po povolení uvidí vašu obrazovku a bude ovládať myš, klávesnicu aj schránku. " +
                       "Povoľte to iba osobe, ktorej dôverujete.\r\n\r\n" +
                       "Pripojenie môžete kedykoľvek ukončiť tlačidlom „Ukončiť“ v hornej časti obrazovky.",
                AutoSize = true,
                MaximumSize = new Size(460, 0),
                Margin = new Padding(0, 0, 0, 12)
            });
            flow.Controls.Add(new Label
            {
                Text = "Kód overenia (technik musí vidieť rovnaký):",
                AutoSize = true,
                ForeColor = Color.DimGray
            });
            flow.Controls.Add(new Label
            {
                Text = verifyCode,
                Font = new Font("Segoe UI", 20F, FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 8)
            });
            _countdown = new Label { AutoSize = true, ForeColor = Color.Gray, Margin = new Padding(0, 0, 0, 12) };
            flow.Controls.Add(_countdown);

            var allow = new Button
            {
                Text = "Povoliť",
                DialogResult = DialogResult.Yes,
                Size = new Size(130, 38),
                BackColor = Color.FromArgb(46, 139, 87),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI Semibold", 10F),
                Margin = new Padding(0, 0, 10, 0)
            };
            allow.FlatAppearance.BorderSize = 0;
            var deny = new Button
            {
                Text = "Odmietnuť",
                DialogResult = DialogResult.No,
                Size = new Size(130, 38),
                FlatStyle = FlatStyle.System
            };
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            buttons.Controls.Add(allow);
            buttons.Controls.Add(deny);
            flow.Controls.Add(buttons);

            Controls.Add(flow);
            CancelButton = deny;   // Esc = odmietnuť; Enter nič nepovolí omylom
            ActiveControl = deny;
            ResumeLayout(false);
            PerformLayout();

            UpdateCountdown();
            _timer.Tick += (s, e) =>
            {
                _left--;
                UpdateCountdown();
                if (_left <= 0) DialogResult = DialogResult.No;
            };
        }

        void UpdateCountdown() => _countdown.Text = "Žiadosť bude automaticky odmietnutá o " + _left + " s.";

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            BringToFront();
            try { SystemSounds.Exclamation.Play(); } catch { }
            Native.FlashWindow(Handle, true);
            _timer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Tenká lišta prilepená k hornému okraju obrazovky spravovaného PC počas relácie.
    /// Dá sa schovať na malú záložku (úplne zmiznúť nesmie – používateľ musí vždy vidieť, že je PC ovládané).
    /// </summary>
    sealed class SessionIndicator : Form
    {
        readonly FlowLayoutPanel _bar;
        readonly Panel _tab;
        readonly ToolTip _tip = new ToolTip();

        public SessionIndicator(string viewerId, Action stop)
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 8.25F);
            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = MainForm.Accent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(0);

            // rozbalená lišta: text · Ukončiť · ▲
            _bar = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0),
                Padding = new Padding(8, 1, 2, 1),
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Location = new Point(0, 0)
            };
            _bar.Controls.Add(new Label
            {
                Text = "Vzdialene ovládané z PC " + Config.FormatId(viewerId),
                ForeColor = Color.White,
                AutoSize = true,
                Margin = new Padding(0, 2, 10, 0)
            });
            var end = new LinkLabel
            {
                Text = "Ukončiť",
                AutoSize = true,
                Font = new Font("Segoe UI", 8.25F, FontStyle.Bold),
                LinkColor = Color.White,
                ActiveLinkColor = Color.Yellow,
                VisitedLinkColor = Color.White,
                LinkBehavior = LinkBehavior.HoverUnderline,
                Margin = new Padding(0, 2, 8, 0)
            };
            end.LinkClicked += (s, e) => { end.Enabled = false; stop(); };
            _bar.Controls.Add(end);
            var hide = new Label
            {
                Text = "▲",
                AutoSize = true,
                ForeColor = Color.White,
                Cursor = Cursors.Hand,
                Font = new Font("Segoe UI", 7F),
                Margin = new Padding(0, 3, 2, 0)
            };
            hide.Click += (s, e) => SetCollapsed(true);
            _tip.SetToolTip(hide, "Schovať lištu");
            _bar.Controls.Add(hide);

            // schovaná lišta: malá záložka, kliknutím sa rozbalí
            _tab = new Panel { Size = new Size(64, 7), Location = new Point(0, 0), Visible = false, Cursor = Cursors.Hand, Margin = new Padding(0) };
            _tab.Click += (s, e) => SetCollapsed(false);
            _tip.SetToolTip(_tab, "RDP4me – počítač je vzdialene ovládaný. Kliknutím zobrazíte lištu.");

            Controls.Add(_bar);
            Controls.Add(_tab);
            ResumeLayout(false);
            PerformLayout();
        }

        void SetCollapsed(bool collapsed)
        {
            SuspendLayout();
            _bar.Visible = !collapsed;
            _tab.Visible = collapsed;
            ResumeLayout(true);
            PlaceAtTop();
        }

        void PlaceAtTop()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (IsHandleCreated) PlaceAtTop();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            PlaceAtTop();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW – nezobrazí sa v Alt+Tab
                return cp;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }
    }
}
