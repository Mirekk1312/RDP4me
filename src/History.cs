using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace RDP4me
{
    /// <summary>
    /// História pripojení technika (PC, na ktoré sa úspešne pripojil) s vlastnými názvami.
    /// Uložená v %APPDATA%\RDP4me\history.txt – riadok: ID [tab] čas posledného pripojenia (UTC ticks) [tab] názov.
    /// </summary>
    static class History
    {
        public sealed class Entry
        {
            public string Id;
            public string Name = "";
            public DateTime LastUtc;
        }

        const int MaxEntries = 300;
        static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RDP4me");
        static readonly string FilePath = Path.Combine(Dir, "history.txt");
        static List<Entry> _items;

        public static IReadOnlyList<Entry> Items
        {
            get
            {
                if (_items == null) Load();
                return _items.OrderByDescending(e => e.LastUtc).ToList();
            }
        }

        public static Entry Find(string id)
        {
            if (_items == null) Load();
            return _items.FirstOrDefault(e => e.Id == id);
        }

        /// <summary>Popis pre zobrazenie: „Názov (123 4567)“ alebo „PC 123 4567“.</summary>
        public static string Describe(string id)
        {
            var e = Find(id);
            return e != null && e.Name.Length > 0
                ? e.Name + " (" + Config.FormatId(id) + ")"
                : "PC " + Config.FormatId(id);
        }

        /// <summary>Zaznamená úspešné pripojenie.</summary>
        public static void Touch(string id)
        {
            var e = Find(id);
            if (e == null) { e = new Entry { Id = id }; _items.Add(e); }
            e.LastUtc = DateTime.UtcNow;
            if (_items.Count > MaxEntries)
                _items = _items.OrderByDescending(x => x.LastUtc).Take(MaxEntries).ToList();
            Save();
        }

        public static void Rename(string id, string name)
        {
            var e = Find(id);
            if (e == null) return;
            e.Name = Clean(name);
            Save();
        }

        public static void Remove(string id)
        {
            if (_items == null) Load();
            _items.RemoveAll(e => e.Id == id);
            Save();
        }

        static string Clean(string s) =>
            new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();

        static void Load()
        {
            _items = new List<Entry>();
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    var p = line.Split(new[] { '\t' }, 3);
                    if (p.Length < 2 || !Config.IsValidId(p[0]) || _items.Any(e => e.Id == p[0])) continue;
                    long.TryParse(p[1], out long ticks);
                    if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks) ticks = 0;
                    _items.Add(new Entry
                    {
                        Id = p[0],
                        LastUtc = new DateTime(ticks, DateTimeKind.Utc),
                        Name = p.Length > 2 ? Clean(p[2]) : ""
                    });
                }
            }
            catch { }
        }

        static void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string tmp = FilePath + ".tmp";
                File.WriteAllLines(tmp, _items.Select(e => e.Id + "\t" + e.LastUtc.Ticks + "\t" + e.Name), new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                else File.Move(tmp, FilePath);
            }
            catch { }
        }
    }

    /// <summary>Malý dialóg na zadanie názvu pripojenia.</summary>
    sealed class NameDialog : Form
    {
        readonly TextBox _box;
        public string Value => _box.Text.Trim();

        public NameDialog(string id, string current)
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9.75F);
            Text = "Názov pripojenia";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(16, 14, 16, 12);

            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Location = new Point(16, 14) };
            flow.Controls.Add(new Label { Text = "Názov pre PC " + Config.FormatId(id) + ":", AutoSize = true });
            _box = new TextBox { Text = current, Width = 320, MaxLength = 60, Margin = new Padding(0, 4, 0, 4) };
            flow.Controls.Add(_box);
            flow.Controls.Add(new Label { Text = "napr. „Jana – účtovníctvo“ alebo „Firma XY, recepcia“", AutoSize = true, ForeColor = Color.Gray });

            var ok = new Button { Text = "Uložiť", DialogResult = DialogResult.OK, Size = new Size(100, 30), Margin = new Padding(0, 10, 8, 0) };
            var cancel = new Button { Text = "Zrušiť", DialogResult = DialogResult.Cancel, Size = new Size(100, 30), Margin = new Padding(0, 10, 0, 0) };
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);
            flow.Controls.Add(buttons);

            Controls.Add(flow);
            AcceptButton = ok;
            CancelButton = cancel;
            ResumeLayout(false);
            PerformLayout();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _box.SelectAll();
            _box.Focus();
        }
    }
}
