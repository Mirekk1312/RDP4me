using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace RDP4me
{
    static class Program
    {
        static Mutex _mutex;
        static bool _owned;

        [STAThread]
        static int Main(string[] args)
        {
            // Režim relay servera: RDP4me.exe --server [port] [súbor technikov]  (predvolene technici.txt vedľa exe)
            if (args.Length > 0 && (args[0] == "--server" || args[0] == "/server"))
            {
                int port = Config.DefaultPort;
                if (args.Length > 1 && !int.TryParse(args[1], out port)) port = Config.DefaultPort;
                Native.AllocConsole();
                string tech = args.Length > 2 ? args[2] : System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "technici.txt");
                return RelayServer.Run(port, tech);
            }

            Native.EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
                MessageBox.Show(e.Exception.Message, "RDP4me – chyba", MessageBoxButtons.OK, MessageBoxIcon.Error);

            // Na jednom PC smie bežať len jedna inštancia (ID je viazané na počítač).
            _mutex = new Mutex(false, @"Global\RDP4me-single-instance");
            bool restarted = args.Contains("--restarted");
            try { _owned = _mutex.WaitOne(restarted ? 15000 : 0); }
            catch (AbandonedMutexException) { _owned = true; }
            if (!_owned)
            {
                MessageBox.Show("RDP4me už na tomto počítači beží.", "RDP4me",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            try { Application.Run(new MainForm()); }
            finally { ReleaseSingleInstance(); }
            return 0;
        }

        public static void ReleaseSingleInstance()
        {
            if (!_owned) return;
            _owned = false;
            try { _mutex.ReleaseMutex(); } catch { }
        }
    }
}
