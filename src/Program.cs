using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using YtmLyrics.Interop;
using YtmLyrics.Services;
using YtmLyrics.UI;
using Application = System.Windows.Application;

namespace YtmLyrics
{
    public class Program
    {
        private static Mutex _singleInstanceMutex;
        private static int _port = 41937;

        [STAThread]
        public static void Main(string[] args)
        {
            // Enable TLS 1.2 for LRCLIB HTTPS requests on .NET Framework 4.x
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;

            bool createdNew;
            _singleInstanceMutex = new Mutex(true, "Global\\Lyrica_SingleInstance_Mutex", out createdNew);
            if (!createdNew)
            {
                try
                {
                    using (WebClient wc = new WebClient())
                    {
                        wc.UploadString("http://127.0.0.1:" + _port + "/api/app/open", "POST", "{}");
                    }
                }
                catch { }
                return;
            }

            string assetRoot;
            string dataRoot;
            AppBootstrapper.Initialize(out assetRoot, out dataRoot);

            AppRunner.Run(args, assetRoot, dataRoot, _singleInstanceMutex);
        }
    }

    internal static class AppRunner
    {
        private static SyncCoordinator _coordinator;
        private static WebServerService _webServer;
        private static MainPlayerWindow _mainWindow;
        private static FloatingOverlayWindow _overlay;
        private static NotifyIcon _trayIcon;
        private static HwndSource _hotkeySource;
        private static Mutex _singleInstanceMutex;
        private static int _port = 41937;

        public static void Run(string[] args, string assetRoot, string dataRoot, Mutex singleInstanceMutex)
        {
            _singleInstanceMutex = singleInstanceMutex;

            bool openOnStart = false;
            bool trayOnly = false;
            bool kineticOnStart = false;
            bool forceLowSpec = false;
            foreach (string a in args)
            {
                if (string.Equals(a, "--open", StringComparison.OrdinalIgnoreCase)) openOnStart = true;
                if (string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase)) trayOnly = true;
                if (string.Equals(a, "--kinetic", StringComparison.OrdinalIgnoreCase)) kineticOnStart = true;
                if (string.Equals(a, "--lowspec", StringComparison.OrdinalIgnoreCase)) forceLowSpec = true;
            }

            string webRoot = Path.Combine(assetRoot, "web");

            SettingsService settingsService = new SettingsService(dataRoot);
            if (forceLowSpec) settingsService.Settings.Modules.LiteMode = true;
            _port = settingsService.Settings.Port;

            GsmtcService gsmtc = new GsmtcService();
            LyricsService lyricsService = new LyricsService(settingsService);
            _coordinator = new SyncCoordinator(settingsService, gsmtc, lyricsService);
            _webServer = new WebServerService(_coordinator, lyricsService, webRoot, _port);

            Application app = new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };

            app.Startup += (s, e) =>
            {
                _webServer.Start();
                _coordinator.Start();

                _mainWindow = new MainPlayerWindow(_coordinator, assetRoot, settingsService.DataDir, _port);
                _coordinator.OpenFullAppRequested += () => OpenMainPlayer(PlayerLayoutMode.Split);
                _coordinator.OpenKineticRequested += () => OpenMainPlayer(PlayerLayoutMode.Kinetic);

                _overlay = new FloatingOverlayWindow(_coordinator);
                if (settingsService.Settings.Overlay.Visible)
                {
                    _overlay.Show();
                }

                SetupTrayIcon(app, assetRoot);
                RegisterGlobalHotkeys();

                if (kineticOnStart)
                {
                    OpenMainPlayer(PlayerLayoutMode.Kinetic);
                }
                else if (openOnStart || (!trayOnly && settingsService.Settings.LaunchAppOnStart))
                {
                    OpenMainPlayer(PlayerLayoutMode.Split);
                }
            };

            app.Exit += (s, e) =>
            {
                Cleanup();
            };

            app.Run();
        }

        private static void SetupTrayIcon(Application app, string assetRoot)
        {
            _trayIcon = new NotifyIcon
            {
                Text = "Lyrica — YouTube Music & Synced Lyrics",
                Icon = CreateTrayIcon(assetRoot),
                Visible = true
            };

            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem openItem = new ToolStripMenuItem("Open YouTube Music & Lyrics (Ctrl+Alt+O)");
            openItem.Font = new Font(openItem.Font, System.Drawing.FontStyle.Bold);
            openItem.Click += (s, e) => OpenMainPlayer(PlayerLayoutMode.Split);

            ToolStripMenuItem kineticItem = new ToolStripMenuItem("Launch Kinetic Stage ✨ (Ctrl+Alt+K)");
            kineticItem.Click += (s, e) => OpenMainPlayer(PlayerLayoutMode.Kinetic);

            ToolStripMenuItem toggleOverlayItem = new ToolStripMenuItem("Toggle Floating Overlay (Ctrl+Alt+Y)");
            toggleOverlayItem.Click += (s, e) => ToggleOverlay();

            ToolStripMenuItem lockOverlayItem = new ToolStripMenuItem("Toggle Click-Through Lock (Ctrl+Alt+L)");
            lockOverlayItem.Click += (s, e) => ToggleLock();

            ToolStripMenuItem resetPosItem = new ToolStripMenuItem("Reset Overlay Position");
            resetPosItem.Click += (s, e) => _coordinator.UpdateOverlaySettings(o => { o.Left = -1; o.Top = -1; o.Visible = true; });

            ToolStripMenuItem exitItem = new ToolStripMenuItem("Exit Lyrica");
            exitItem.Click += (s, e) => app.Shutdown();

            menu.Items.Add(openItem);
            menu.Items.Add(kineticItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(toggleOverlayItem);
            menu.Items.Add(lockOverlayItem);
            menu.Items.Add(resetPosItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.DoubleClick += (s, e) => OpenMainPlayer(PlayerLayoutMode.Split);
        }

        private static Icon CreateTrayIcon(string assetRoot)
        {
            try
            {
                string icoPath = Path.Combine(assetRoot, "assets", "app-icon.ico");
                if (File.Exists(icoPath))
                {
                    return new Icon(icoPath, 32, 32);
                }
                Icon exeIcon = Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location);
                if (exeIcon != null) return exeIcon;
            }
            catch { }

            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (Brush bg = new SolidBrush(Color.FromArgb(255, 250, 36, 60)))
                {
                    g.FillEllipse(bg, 2, 2, 28, 28);
                }
                using (Brush fg = new SolidBrush(Color.White))
                using (Font f = new Font("Segoe UI", 16, System.Drawing.FontStyle.Bold))
                {
                    g.DrawString("♪", f, fg, 5, 2);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        private static void RegisterGlobalHotkeys()
        {
            HwndSourceParameters p = new HwndSourceParameters("LyricaHotkeySink")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0
            };
            _hotkeySource = new HwndSource(p);
            _hotkeySource.AddHook(HotkeyWndProc);

            IntPtr hwnd = _hotkeySource.Handle;
            Win32Api.RegisterHotKey(hwnd, Win32Api.HOTKEY_TOGGLE_OVERLAY, Win32Api.MOD_CONTROL | Win32Api.MOD_ALT | Win32Api.MOD_NOREPEAT, (uint)Keys.Y);
            Win32Api.RegisterHotKey(hwnd, Win32Api.HOTKEY_TOGGLE_LOCK, Win32Api.MOD_CONTROL | Win32Api.MOD_ALT | Win32Api.MOD_NOREPEAT, (uint)Keys.L);
            Win32Api.RegisterHotKey(hwnd, Win32Api.HOTKEY_OPEN_APP, Win32Api.MOD_CONTROL | Win32Api.MOD_ALT | Win32Api.MOD_NOREPEAT, (uint)Keys.O);
            Win32Api.RegisterHotKey(hwnd, Win32Api.HOTKEY_OPEN_KINETIC, Win32Api.MOD_CONTROL | Win32Api.MOD_ALT | Win32Api.MOD_NOREPEAT, (uint)Keys.K);
        }

        private static IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Win32Api.WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == Win32Api.HOTKEY_TOGGLE_OVERLAY) { ToggleOverlay(); handled = true; }
                else if (id == Win32Api.HOTKEY_TOGGLE_LOCK) { ToggleLock(); handled = true; }
                else if (id == Win32Api.HOTKEY_OPEN_APP) { OpenMainPlayer(PlayerLayoutMode.Split); handled = true; }
                else if (id == Win32Api.HOTKEY_OPEN_KINETIC) { OpenMainPlayer(PlayerLayoutMode.Kinetic); handled = true; }
            }
            return IntPtr.Zero;
        }

        private static void ToggleOverlay()
        {
            _coordinator.UpdateOverlaySettings(o => o.Visible = !o.Visible);
        }

        private static void ToggleLock()
        {
            _coordinator.UpdateOverlaySettings(o => o.ClickThrough = !o.ClickThrough);
        }

        public static void OpenMainPlayer(PlayerLayoutMode mode)
        {
            if (_mainWindow == null) return;
            _mainWindow.Dispatcher.BeginInvoke(new Action(() =>
            {
                _mainWindow.ShowAndSelectMode(mode);
            }));
        }

        private static void Cleanup()
        {
            try
            {
                if (_hotkeySource != null)
                {
                    Win32Api.UnregisterHotKey(_hotkeySource.Handle, Win32Api.HOTKEY_TOGGLE_OVERLAY);
                    Win32Api.UnregisterHotKey(_hotkeySource.Handle, Win32Api.HOTKEY_TOGGLE_LOCK);
                    Win32Api.UnregisterHotKey(_hotkeySource.Handle, Win32Api.HOTKEY_OPEN_APP);
                    Win32Api.UnregisterHotKey(_hotkeySource.Handle, Win32Api.HOTKEY_OPEN_KINETIC);
                    _hotkeySource.Dispose();
                }
            }
            catch { }
            try { if (_mainWindow != null) _mainWindow.ForceClose(); } catch { }
            try { if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); } } catch { }
            try { if (_webServer != null) _webServer.Dispose(); } catch { }
            try { if (_coordinator != null) _coordinator.Dispose(); } catch { }
            try { if (_singleInstanceMutex != null) _singleInstanceMutex.ReleaseMutex(); } catch { }
        }
    }
}
