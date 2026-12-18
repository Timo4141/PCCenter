using System;
using System.Drawing;
using System.Threading;
using System.Windows;
using Forms = System.Windows.Forms;

namespace PCCenter
{
    public partial class App : Application
    {
        public static bool Quitting;
        /// <summary>--preview: runs next to the installed copy without touching it (own mutex, no tray, no autostart, no mode changes).</summary>
        public static bool Preview;
        /// <summary>Shows a Windows balloon notification from the tray icon (null in preview, where there is no tray).</summary>
        public static Action<string, string> NotifyHook;
        /// <summary>Balloon notification; clicking it runs the action.</summary>
        public static Action<string, string, Action> NotifyClick;
        Action _balloonAct;
        /// <summary>Updates the tray tooltip (null in preview).</summary>
        public static Action<string> TrayText;
        public static Action<int> TrayState;

        Mutex _mutex;
        EventWaitHandle _showSignal;
        Forms.NotifyIcon _tray;
        MainWindow _win;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            if (e.Args.Length > 0 && e.Args[0] == "--verify")
            {
                Environment.Exit(0);      // started elevated by the user's own UAC consent: exit code 0 proves it
                return;
            }
            if (e.Args.Length > 0 && e.Args[0] == "--report")
            {
                Environment.Exit(Report.Run(e.Args));
                return;
            }

            if (e.Args.Length > 0 && e.Args[0] == "--helper")
            {
                Elevation.RunHelper(e.Args);      // elevated helper: no window, no tray, no single-instance lock
                Environment.Exit(0);
                return;
            }

            Preview = Array.IndexOf(e.Args, "--preview") >= 0;
            string id = Preview ? "PCCenter.Preview" : "PCCenter";

            bool first;
            _mutex = new Mutex(true, @"Local\" + id + ".SingleInstance", out first);
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + id + ".Show");
            if (!first)
            {
                // Already running: ask the first copy to show its window, then quit.
                _showSignal.Set();
                Quitting = true;
                Shutdown();
                return;
            }

            if (!Preview) PCCenter.MainWindow.HealAutoStartAndLog(e.Args);

            var waiter = new Thread(() =>
            {
                while (_showSignal.WaitOne()) Dispatcher.Invoke(ShowWindow);
            }) { IsBackground = true };
            waiter.Start();

            var accent = WindowTheme.SystemAccent();
            if (accent.HasValue) Resources["Accent"] = new System.Windows.Media.SolidColorBrush(accent.Value);

            _win = new MainWindow();
            if (!Preview) BuildTray();

            bool toTray = !Preview && Array.IndexOf(e.Args, "--tray") >= 0;
            if (!toTray) ShowWindow();
        }

        void BuildTray()
        {
            Icon icon;
            try { icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath); }
            catch { icon = SystemIcons.Application; }

            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open PC Center", null, (s, a) => ShowWindow());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("About", null, (s, a) => _win.ShowAbout());
            menu.Items.Add("Exit", null, (s, a) => Quit());
            menu.RightToLeft = Forms.RightToLeft.No;

            _tray = new Forms.NotifyIcon
            {
                Icon = icon,
                Text = "PC Center",
                Visible = true,
                ContextMenuStrip = menu
            };
            _tray.MouseClick += (s, a) => { if (a.Button == Forms.MouseButtons.Left) ShowWindow(); };
            TrayText = t => _tray.Text = t.Length > 60 ? t.Substring(0, 60) : t;
            // tray icon changes colour while elevated rights are active: amber = extended rights, red = SUPER POWER
            Icon Badge(System.Drawing.Color c)
            {
                using (var bmp = new Bitmap(icon.ToBitmap(), 32, 32))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.FillEllipse(Brushes.White, 13, 13, 19, 19);
                    using (var br = new SolidBrush(c)) g.FillEllipse(br, 15, 15, 15, 15);
                    return Icon.FromHandle(bmp.GetHicon());
                }
            }
            Icon amber = null, red = null;
            try { amber = Badge(System.Drawing.Color.FromArgb(0xE7, 0xB2, 0x4C)); red = Badge(System.Drawing.Color.FromArgb(0xE5, 0x5B, 0x5B)); } catch { }
            TrayState = s => { try { _tray.Icon = s == 2 && red != null ? red : s == 1 && amber != null ? amber : icon; } catch { } };
            NotifyHook = (title, text) => _tray.ShowBalloonTip(6000, title, text, Forms.ToolTipIcon.Warning);
            _tray.BalloonTipClicked += (s, a) => { var act = _balloonAct; _balloonAct = null; act?.Invoke(); };
            NotifyClick = (title, text, act) => { _balloonAct = act; _tray.ShowBalloonTip(10000, title, text, Forms.ToolTipIcon.Info); };
            menu.Items.Insert(1, new Forms.ToolStripMenuItem("Morning Brief", null, (s, a) => { ShowWindow(); _win.ShowBrief(null); }));
        }

        void ShowWindow()
        {
            _win.Show();
            if (_win.WindowState == WindowState.Minimized) _win.WindowState = WindowState.Normal;
            _win.Activate();
        }

        void Quit()
        {
            Quitting = true;
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            base.OnExit(e);
        }
    }
}
