// Copyright (C) 2026 Cubic Postcode
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CursorSight.Models;
using CursorSight.Views;
using Forms = System.Windows.Forms;

namespace CursorSight
{
    /// <summary>
    /// Application entry: per-monitor DPI awareness, single-instance mutex, global exception handling
    /// and the system tray icon lifecycle.
    /// </summary>
    public partial class App : Application
    {
        private const string MutexName = @"Local\CursorSight.SingleInstance.7F3C2A9E";
        private const string ShowEventName = @"Local\CursorSight.ShowWindow.7F3C2A9E";
        private const long MaxLogBytes = 256 * 1024;

        private static readonly object LogLock = new();

        /// <summary>
        /// UI typeface: Gopher (the geometric sans used for text on tashcreates.co.uk) when it is installed, for example
        /// activated through Adobe Fonts. Otherwise Bahnschrift, the closest geometric sans included with Windows 10 and 11,
        /// then Segoe UI. No font files are bundled, because Adobe Fonts licensing does not allow redistributing them in an app.
        /// </summary>
        public static readonly System.Windows.Media.FontFamily UiFont = new("Gopher, Bahnschrift, Segoe UI");

        private Mutex? _instanceMutex;
        private bool _ownsMutex;
        private EventWaitHandle? _showEvent;
        private RegisteredWaitHandle? _showWait;
        private Forms.NotifyIcon? _trayIcon;
        private Forms.ContextMenuStrip? _trayMenu;
        private Icon? _trayIconImage;
        private MainWindow? _mainWindow;
        private AppSettings? _settings;

        static App()
        {
            // Must run before any HWND is created so all coordinates (cursor, capture, UIA, SetCursorPos)
            // are true physical pixels on every monitor. Fails harmlessly if already set by the host.
            try
            {
                SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
            {
                // Pre-Windows 10 1703: the OS default awareness is used.
            }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

            _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
            _ownsMutex = createdNew;
            if (!createdNew)
            {
                // Another instance is running: ask it to show its window, then exit quietly.
                try
                {
                    using EventWaitHandle existing = EventWaitHandle.OpenExisting(ShowEventName);
                    existing.Set();
                }
                catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
                {
                    // The other instance is still starting; nothing else to do.
                }
                Shutdown(0);
                return;
            }

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) =>
            {
                Dispatcher.BeginInvoke(() => _mainWindow?.ShowFromTray());
            }, null, Timeout.Infinite, executeOnlyOnce: false);

            // RapidOcrNet's InitModels() resolves its bundled "models\v5\..." files relative to the working directory.
            // Shortcuts, WinGet aliases and MSIX activation can start us elsewhere, so pin it to the (read-only) install folder.
            try
            {
                Directory.SetCurrentDirectory(AppContext.BaseDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                LogError(ex);
            }

            _settings = SettingsManager.Load();
            SettingsManager.Save(_settings);

            _mainWindow = new MainWindow(_settings);
            MainWindow = _mainWindow;
            CreateTrayIcon();
            _mainWindow.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _mainWindow?.Cleanup();

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            _trayMenu?.Dispose();
            _trayIconImage?.Dispose();

            _showWait?.Unregister(null);
            _showEvent?.Dispose();

            if (_instanceMutex != null)
            {
                if (_ownsMutex)
                {
                    try { _instanceMutex.ReleaseMutex(); }
                    catch (ApplicationException) { }
                }
                _instanceMutex.Dispose();
            }

            base.OnExit(e);
        }

        // ------------------------------------------------------------------ system tray

        private void CreateTrayIcon()
        {
            _trayMenu = new Forms.ContextMenuStrip();
            var pause = new Forms.ToolStripMenuItem("Pause / Resume Tracking", null, (_, _) => _mainWindow?.TogglePause());
            var rulers = new Forms.ToolStripMenuItem("Show Rulers", null, (_, _) => _mainWindow?.ToggleRulers());
            var micOff = new Forms.ToolStripMenuItem("Off", null, (_, _) => _mainWindow?.SetMicrophoneMode(MicrophoneMode.Off));
            var micPtt = new Forms.ToolStripMenuItem("Push to Talk (Ctrl+Alt+Space)", null, (_, _) => _mainWindow?.SetMicrophoneMode(MicrophoneMode.PushToTalk));
            var micAlways = new Forms.ToolStripMenuItem("Always Listening", null, (_, _) => _mainWindow?.SetMicrophoneMode(MicrophoneMode.AlwaysListening));
            var micMode = new Forms.ToolStripMenuItem("Microphone");
            micMode.DropDownItems.AddRange(new Forms.ToolStripItem[] { micOff, micPtt, micAlways });
            var describe = new Forms.ToolStripMenuItem("Describe Under Cursor", null, (_, _) => _mainWindow?.DescribeNow());
            var voice = new Forms.ToolStripMenuItem("Set Up Vision AI", null, async (_, _) =>
            {
                try
                {
                    if (_mainWindow != null) await _mainWindow.SetUpVisionAsync();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    LogError(ex);
                }
            });
            var open = new Forms.ToolStripMenuItem("Open Window", null, (_, _) => _mainWindow?.ShowFromTray());
            var settings = new Forms.ToolStripMenuItem("Settings", null, (_, _) => _mainWindow?.OpenSettings());
            var exit = new Forms.ToolStripMenuItem("Exit", null, (_, _) => _mainWindow?.ExitApplication());

            open.Font = new Font(open.Font, System.Drawing.FontStyle.Bold);
            foreach (Forms.ToolStripMenuItem item in new[] { pause, rulers, micMode, micOff, micPtt, micAlways, describe, voice, open, settings, exit })
            {
                item.AccessibleName = item.Text;
            }

            _trayMenu.Items.AddRange(new Forms.ToolStripItem[]
            {
                pause, rulers, micMode, describe, voice,
                new Forms.ToolStripSeparator(),
                open, settings,
                new Forms.ToolStripSeparator(),
                exit
            });

            // Refresh check marks from live state every time the menu opens.
            _trayMenu.Opening += (_, _) =>
            {
                if (_settings == null || _mainWindow == null) return;
                pause.Checked = _mainWindow.IsPaused;
                pause.Text = _mainWindow.IsPaused ? "Resume Tracking" : "Pause Tracking";
                rulers.Checked = _settings.ShowRulers;
                micOff.Checked = _settings.Microphone == MicrophoneMode.Off;
                micPtt.Checked = _settings.Microphone == MicrophoneMode.PushToTalk;
                micPtt.Text = $"Push to Talk ({_mainWindow.TalkKeyShort})";
                micPtt.AccessibleName = micPtt.Text;
                micAlways.Checked = _settings.Microphone == MicrophoneMode.AlwaysListening;
            };

            _trayIconImage = LoadTrayIcon();
            _trayIcon = new Forms.NotifyIcon
            {
                Icon = _trayIconImage,
                Text = "CursorSight",
                ContextMenuStrip = _trayMenu,
                Visible = true
            };
            _trayIcon.MouseClick += (_, args) =>
            {
                if (args.Button == Forms.MouseButtons.Left) _mainWindow?.ShowFromTray();
            };
        }

        private static Icon LoadTrayIcon()
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                {
                    Icon? associated = Icon.ExtractAssociatedIcon(exe);
                    if (associated != null) return associated;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or ExternalException)
            {
                // Fall back to the stock application icon.
            }
            return (Icon)SystemIcons.Application.Clone();
        }

        // ------------------------------------------------------------------ global exception handling

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogError(e.Exception);
            // Keep the app alive for the user; a single failed UI action must never close an accessibility tool.
            e.Handled = e.Exception is not OutOfMemoryException;
        }

        private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception ex) LogError(ex);
        }

        private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            LogError(e.Exception);
            e.SetObserved();
        }

        /// <summary>Appends an error to %LocalAppData%\CursorSight\error.log (size-capped). Never throws.</summary>
        public static void LogError(Exception ex)
        {
            try
            {
                lock (LogLock)
                {
                    Directory.CreateDirectory(SettingsManager.SettingsFolder);
                    string path = Path.Combine(SettingsManager.SettingsFolder, "error.log");
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > MaxLogBytes) info.Delete();
                    File.AppendAllText(path, $"[{DateTime.Now:O}] {ex}{Environment.NewLine}{Environment.NewLine}");
                }
            }
            catch (Exception logEx) when (logEx is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Logging must never crash the app.
            }
        }

        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    }
}

