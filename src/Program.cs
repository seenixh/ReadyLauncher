using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using WF = System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: System.Reflection.AssemblyTitle("Ready Launcher")]
[assembly: System.Reflection.AssemblyProduct("Ready Launcher")]
[assembly: System.Reflection.AssemblyVersion("2.7.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("2.7.0.0")]

namespace ReadyLauncher
{
    internal static class Program
    {
        /// <summary>The app's name, as shown in window titles, message boxes and the notification area.</summary>
        public const string AppName = "Ready Launcher";

        // A test copy (READYLAUNCHER_DATA set, or READYLAUNCHER_TEST_INSTANCE for a portable copy under test) gets its own
        // instance names so it never talks to the real one.
        internal static readonly string Suffix = TestSuffix();
        internal static readonly string MutexName = @"Local\ReadyLauncher.SingleInstance" + Suffix;
        public static readonly string ShowEventName = @"Local\ReadyLauncher.Show" + Suffix;
        // "--exit" (the installer and uninstaller): the running copy closes, saving everything first.
        public static readonly string ExitEventName = @"Local\ReadyLauncher.Exit" + Suffix;
        // The same app under its name before 1.55 (WinLauncher).
        const string OldMutexName = @"Local\WinLauncher.SingleInstance";
        public static bool TestMode { get { return Suffix.Length > 0; } }

        static string TestSuffix()
        {
            string d = Environment.GetEnvironmentVariable("READYLAUNCHER_DATA");
            if (string.IsNullOrEmpty(d)) d = Environment.GetEnvironmentVariable("READYLAUNCHER_TEST_INSTANCE");
            return string.IsNullOrEmpty(d) ? "" : ".test" + (d.ToLowerInvariant().GetHashCode() & 0x7fffffff);
        }

        [STAThread]
        static void Main(string[] args)
        {
            bool updated = args.Any(a => a.Equals("--updated", StringComparison.OrdinalIgnoreCase));
            bool exit = args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase));
            bool created;
            Mutex first;
            // Started by an update: the old copy may still be closing, so wait for it (up to 15 seconds).
            for (int tries = 0; ; tries++)
            {
                first = new Mutex(true, MutexName, out created);
                if (created || !updated || tries >= 75) break;
                first.Dispose();
                Thread.Sleep(200);
            }
            using (var mutex = first)
            {
                if (exit)
                {
                    // Close the running copy (if there is one); never start one.
                    if (!created)
                        try { using (var ev = EventWaitHandle.OpenExisting(ExitEventName)) ev.Set(); }
                        catch (Exception) { }
                    return;
                }
                if (created && !TestMode && OldCopyRunning())
                {
                    // Two copies would fight over the hotkey and the startup entry.
                    MessageBox.Show("The older version of this launcher (WinLauncher) is still running.\n\n"
                        + "Right-click its icon in the notification area and choose Exit, then start " + AppName + " again.",
                        AppName, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (!created)
                {
                    // Already running (e.g. the pinned taskbar icon was clicked): ask that copy to come to the front.
                    Native.AllowSetForegroundWindow(Native.ASFW_ANY);
                    try { using (var ev = EventWaitHandle.OpenExisting(ShowEventName)) ev.Set(); }
                    catch (Exception) { }
                    return;
                }
                bool background = args.Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));
                bool silently = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));   // updated by itself
                Log.Start(updated ? (silently ? "after an update by itself" : "after an update") : background ? "in the notification area" : "with the launcher shown");
                LogCrashes();
                new LauncherApp(background, updated, silently).Run();
                GC.KeepAlive(mutex);
            }
        }

        /// <summary>
        /// Errors outside the windows' own code: one on another thread ends the app (Windows allows nothing else), so its
        /// details go in the log first; one in a background task that nobody waited for is only noted.
        /// </summary>
        static void LogCrashes()
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                Log.Error("Crash" + (e.IsTerminating ? " (the launcher can't go on)" : ""), e.ExceptionObject as Exception ?? new Exception("" + e.ExceptionObject));
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) => Log.Error("Error in a background task", e.Exception);
        }

        static bool OldCopyRunning()
        {
            Mutex m;
            if (!Mutex.TryOpenExisting(OldMutexName, out m)) return false;
            m.Dispose();
            return true;
        }
    }

    /// <summary>Owns the data, tray icon, global hotkey and the launcher window.</summary>
    internal class LauncherApp : Application
    {
        /// <summary>A tooltip that is plain text shows it in a block at most 440 wide, wrapped at the words.</summary>
        static void WrapToolTip(object sender, RoutedEventArgs e)
        {
            var tip = sender as System.Windows.Controls.ToolTip;
            var text = tip == null ? null : tip.Content as string;
            if (text == null) return;
            tip.Content = new System.Windows.Controls.TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 };
        }

        const int HotkeyId = 0x4C31;
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValue = "ReadyLauncher";
        const string OldRunValue = "WinLauncher";   // the startup entry's name before 1.55

        /// <summary>The startup entries' key; a test copy can point it at a key of its own with READYLAUNCHER_RUN_KEY.</summary>
        static string RunKeyPath
        {
            get
            {
                string test = Program.TestMode ? Environment.GetEnvironmentVariable("READYLAUNCHER_RUN_KEY") : null;
                return string.IsNullOrEmpty(test) ? RunKey : test;
            }
        }

        /// <summary>A test copy may only change startup entries in a test key of its own, never the real one.</summary>
        static bool MayChangeStartup { get { return !Program.TestMode || RunKeyPath != RunKey; } }

        public LauncherData Data;
        public LauncherWindow Launcher;
        public bool ModalOpen;
        readonly bool startHidden, justUpdated, updatedSilently;
        WF.NotifyIcon tray;
        Action balloonClick;
        HwndSource hotkeyWindow;
        EventWaitHandle showEvent, exitEvent;
        SettingsWindow settings;

        public LauncherApp(bool startHidden, bool justUpdated, bool updatedSilently)
        {
            this.startHidden = startHidden;
            this.justUpdated = justUpdated;
            this.updatedSilently = updatedSilently;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            // Long tooltips wrap instead of running across the screen in one line (every window in the app).
            EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ToolTip), System.Windows.Controls.ToolTip.OpenedEvent, new RoutedEventHandler(WrapToolTip));
            DispatcherUnhandledException += (s, ex) =>
            {
                ex.Handled = true;
                Log.Error("Something went wrong (the launcher carried on)", ex.Exception);
                if (Program.TestMode)   // test copies: keep the details for whoever is testing, and show nothing
                {
                    try { System.IO.File.AppendAllText(System.IO.Path.Combine(LauncherData.DataFolder, "crash.txt"), ex.Exception + "\r\n\r\n"); } catch (Exception) { }
                    return;
                }
                MessageBox.Show("Something went wrong:\n\n" + ex.Exception.Message + "\n\nThe details are in the log (Settings, Logs).", Program.AppName, MessageBoxButton.OK, MessageBoxImage.Warning,
                    MessageBoxResult.OK, MessageBoxOptions.DefaultDesktopOnly);
            };
            LauncherData.CopyFromOldName();   // first start after the rename: bring the setup along
            Data = LauncherData.Load();
            // Icons dragged in from the Start menu by older versions: a path Windows can show the real icon for.
            bool repaired = false;
            foreach (var it in Data.AllItems().ToList())
            {
                // Also apps dropped from a Start menu folder by older versions, saved under their app ID alone.
                bool appId = it.Kind == ItemKind.App && ShellHelper.IsBareName(it.Path);
                if (!ShellHelper.NeedsFixing(it.Path) && !appId) continue;
                string better = ShellHelper.FixShellPath(it.Path);
                if (better == it.Path) continue;
                if (appId && it.Name == it.Path) it.Name = ShellHelper.DisplayName(better);   // "AcrobatReader" becomes "Adobe Acrobat"
                it.Path = better;
                repaired = true;
            }
            if (repaired) Data.Save();
            Themes.EnsurePictures(Data.Settings);   // a theme's picture that went missing is drawn again
            Launcher = new LauncherWindow(this);
            CreateTray();
            // A sign-out or restart that's canceled leaves the launcher running; one that goes ahead closes it, saved.
            Action ending = () => ExitApp("Windows is signing out, restarting or shutting down");
            if (!SessionEndGuard.Install(this, ending))
                Dispatcher.BeginInvoke(new Action(() => SessionEndGuard.Install(this, ending)), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            CreateHotkeyWindow();
            if (!Program.TestMode) RegisterStartupHotkey();
            MoveOldStartupEntry();
            ListenForShowRequests();
            if (!startHidden) Launcher.ShowLauncher();
            CleanUpAfterUpdate();
            StartAutoBackups();
            NoteScreensAndSleep();
            bool notInstalled = InstallerFailed(justUpdated, !justUpdated || updatedSilently);
            StartUpdateChecks(notInstalled);
            if (notInstalled && justUpdated) { if (!updatedSilently) OpenSettings(SettingsWindow.UpdatesTab); }   // after a click: Settings says why
            else if (justUpdated && updatedSilently) Log.Info("Updates: updated to version " + Updates.CurrentText + " by itself");
            else if (justUpdated) Notify("Updated to version " + Updates.CurrentText + ".", () => OpenSettings(SettingsWindow.UpdatesTab));
            if (Program.TestMode && Environment.GetEnvironmentVariable("READYLAUNCHER_OPEN_SETTINGS") == "1") OpenSettings();
            if (Program.TestMode)
            {
                // Test copies only: run a menu command, export or import without needing a mouse or file dialogs.
                string actions = Environment.GetEnvironmentVariable("READYLAUNCHER_TEST_ACTION");
                if (!string.IsNullOrEmpty(actions))
                foreach (var one in actions.Split('|'))
                {
                    string action = one;   // several actions, separated by |, run in order
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (action.StartsWith("snapshot:") || action.StartsWith("snapshotat:"))
                        {
                            // Give icons and the quick-launch strip a moment to load first (snapshotat:<seconds>:<folder> waits longer,
                            // e.g. for the sensor graphs to fill up).
                            double wait = 4;
                            string folder = action.Substring(9);
                            if (action.StartsWith("snapshotat:"))
                            {
                                string rest = action.Substring(11);
                                int colon = rest.IndexOf(':');
                                wait = double.Parse(rest.Substring(0, colon), System.Globalization.CultureInfo.InvariantCulture);
                                folder = rest.Substring(colon + 1);
                            }
                            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(wait) };
                            t.Tick += delegate { t.Stop(); Launcher.SaveSnapshots(folder, 2); };
                            t.Start();
                        }
                        else if (action.StartsWith("settingsshot:")) SettingsPicture(action.Substring(13));
                        else if (action.StartsWith("export:")) ExportTo(action.Substring(7));
                        else if (action.StartsWith("import:")) ImportBackup(Backup.Read(action.Substring(7)));
                        else if (action == "crash:window") throw new InvalidOperationException("A test error with C:\\Users\\Someone\\Private\\list.txt in it");
                        else if (action == "crash:thread")
                        {
                            Native.SetErrorMode(0x8003);   // (no window from Windows about it)
                            var t = new Thread(() => { throw new InvalidOperationException("A test crash"); });
                            t.Start();
                        }
                        else if (action.StartsWith("savelogs:")) LogReport.Save(action.Substring(9), Data);
                        else if (action.StartsWith("exitbyuser:"))
                        {
                            // Exit from the tray menu, so many seconds from now (an update that's waiting goes in as it closes).
                            var t = new System.Windows.Threading.DispatcherTimer
                            {
                                Interval = TimeSpan.FromSeconds(double.Parse(action.Substring(11), System.Globalization.CultureInfo.InvariantCulture))
                            };
                            t.Tick += delegate { t.Stop(); ExitByUser(); };
                            t.Start();
                        }
                        else Launcher.RunTestAction(action);
                    }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
            }
        }

        public void Save() { Data.Save(); }

        /// <summary>A short message from the tray icon.</summary>
        public void Notify(string text)
        {
            Notify(text, null);
        }

        /// <summary>A short message from the tray icon; a click on it runs <paramref name="onClick"/>.</summary>
        public void Notify(string text, Action onClick)
        {
            balloonClick = onClick;
            try { tray.ShowBalloonTip(6000, Program.AppName, text, WF.ToolTipIcon.Info); } catch (Exception) { }
        }

        // ---------- global hotkey ----------

        void CreateHotkeyWindow()
        {
            var p = new HwndSourceParameters("ReadyLauncherHotkey") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) }; // HWND_MESSAGE
            hotkeyWindow = new HwndSource(p);
            hotkeyWindow.AddHook(WndProc);
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                Launcher.Toggle();
                handled = true;
            }
            return IntPtr.Zero;
        }

        public bool RegisterHotkey(bool showError)
        {
            Native.UnregisterHotKey(hotkeyWindow.Handle, HotkeyId);
            var s = Data.Settings;
            uint vk = (uint)KeyInterop.VirtualKeyFromKey(s.HotkeyKey);
            bool ok = Native.RegisterHotKey(hotkeyWindow.Handle, HotkeyId, (uint)s.HotkeyModifiers | Native.MOD_NOREPEAT, vk);
            if (!ok) Log.Warn("The shortcut " + AppSettings.HotkeyText(s.HotkeyModifiers, s.HotkeyKey) + " is already used by another app");
            if (!ok && showError)
                tray.ShowBalloonTip(6000, Program.AppName,
                    "The shortcut " + AppSettings.HotkeyText(s.HotkeyModifiers, s.HotkeyKey) + " is already used by another app. Choose a different one in Settings.",
                    WF.ToolTipIcon.Warning);
            return ok;
        }

        static readonly Tuple<ModifierKeys, Key>[] FallbackHotkeys =
        {
            Tuple.Create(ModifierKeys.Control | ModifierKeys.Alt, Key.L),
            Tuple.Create(ModifierKeys.Control | ModifierKeys.Shift, Key.Space),
            Tuple.Create(ModifierKeys.Control | ModifierKeys.Alt, Key.Q),
            Tuple.Create(ModifierKeys.Windows | ModifierKeys.Alt, Key.L)
        };

        /// <summary>If the saved shortcut is owned by another app, switch to the first free fallback and say so.</summary>
        void RegisterStartupHotkey()
        {
            if (RegisterHotkey(false)) return;
            var s = Data.Settings;
            var wantedMods = s.HotkeyModifiers;
            var wantedKey = s.HotkeyKey;
            foreach (var f in FallbackHotkeys)
            {
                if (f.Item1 == wantedMods && f.Item2 == wantedKey) continue;
                s.HotkeyModifiers = f.Item1;
                s.HotkeyKey = f.Item2;
                if (!RegisterHotkey(false)) continue;
                Save();
                Launcher.ApplySettings();
                Log.Info("The launcher opens with " + AppSettings.HotkeyText(f.Item1, f.Item2) + " instead");
                tray.ShowBalloonTip(8000, Program.AppName,
                    AppSettings.HotkeyText(wantedMods, wantedKey) + " is used by another app, so the launcher opens with "
                    + AppSettings.HotkeyText(f.Item1, f.Item2) + ". You can change this in Settings.", WF.ToolTipIcon.Info);
                return;
            }
            s.HotkeyModifiers = wantedMods;
            s.HotkeyKey = wantedKey;
            RegisterHotkey(true);
        }

        // ---------- second launch / pinned icon ----------

        void ListenForShowRequests()
        {
            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
            exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ExitEventName);
            var t = new Thread(() =>
            {
                while (true)
                {
                    // Shown by a second start; closed by "--exit" (the installer, before it puts in a new version).
                    if (WaitHandle.WaitAny(new WaitHandle[] { showEvent, exitEvent }) == 1)
                    {
                        Dispatcher.BeginInvoke(new Action(() => ExitApp("asked to by the installer or --exit")));
                        return;
                    }
                    Dispatcher.BeginInvoke(new Action(() => Launcher.ShowLauncher()));
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        // ---------- the log ----------

        /// <summary>Notes in the log when the screens change and when the PC sleeps or wakes: windows out of place often start there.</summary>
        void NoteScreensAndSleep()
        {
            try
            {
                Log.Info("Screens: " + LogReport.ScreensText);
                string last = LogReport.ScreensText;
                SystemEvents.DisplaySettingsChanged += delegate
                {
                    string now = LogReport.ScreensText;
                    if (now == last) return;   // (Windows often says so several times over)
                    last = now;
                    Log.Info("Screens changed: " + now);
                };
                SystemEvents.PowerModeChanged += (s, e) =>
                {
                    if (e.Mode == PowerModes.Suspend) Log.Info("The PC goes to sleep");
                    else if (e.Mode == PowerModes.Resume) Log.Info("The PC woke up");
                };
            }
            catch (Exception ex) { Log.Warn("Changes to the screens can't be noted", ex); }
        }

        // ---------- tray ----------

        void CreateTray()
        {
            tray = new WF.NotifyIcon { Text = Program.AppName, Icon = LoadTrayIcon(), Visible = true };
            var menu = new WF.ContextMenuStrip();
            menu.Items.Add("Open launcher", null, delegate { Launcher.ShowLauncher(); });
            menu.Items.Add("Settings...", null, delegate { OpenSettings(); });
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { ExitByUser(); });
            tray.ContextMenuStrip = menu;
            tray.BalloonTipClicked += delegate
            {
                var a = balloonClick;
                balloonClick = null;
                if (a != null) a();
            };
            tray.BalloonTipClosed += delegate { balloonClick = null; };
            tray.MouseClick += (s, e) => { if (e.Button == WF.MouseButtons.Left) Launcher.Toggle(); };
        }

        static System.Drawing.Icon LoadTrayIcon()
        {
            try
            {
                using (var s = typeof(LauncherApp).Assembly.GetManifestResourceStream("ReadyLauncher.app.ico"))
                    return new System.Drawing.Icon(s, WF.SystemInformation.SmallIconSize);
            }
            catch (Exception) { return System.Drawing.SystemIcons.Application; }
        }

        // ---------- settings ----------

        /// <summary>
        /// Test copies only: "settingsshot:&lt;tab&gt;:&lt;file&gt;" draws Settings off screen (never shown where you can see
        /// it, and never focused), on that tab ("reminder": at the reminder), and saves it as a picture.
        /// </summary>
        void SettingsPicture(string arg)
        {
            int colon = arg.IndexOf(':');
            string tab = arg.Substring(0, colon), file = arg.Substring(colon + 1);
            var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            wait.Tick += delegate
            {
                wait.Stop();
                var w = new SettingsWindow(this) { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
                w.Left = -30000;
                w.Top = -30000;
                if (tab == "activity" || tab == "activityview") { w.ShowTab(SettingsWindow.LampStripTab); w.ShowActivity(); }
                else if (tab == "ball" || tab == "ballview") { w.ShowTab(SettingsWindow.LampStripTab); w.ShowEightBall(); }
                else if (tab == "reminder" || tab == "remindertest" || tab == "lampsize" || tab == "lampcolors" || tab == "numbers") { w.ShowTab(SettingsWindow.LampStripTab); w.ShowReminder(); }
                else if (tab.StartsWith("find=") || tab.StartsWith("line=")) { }
                else if (tab == "narrow") w.Width = 730;
                else if (tab == "logs")   // the Logs section, its logs saved to a file in the test copy's folder
                {
                    w.ShowTab(SettingsWindow.LogsTab);
                    w.SaveLogsTo(System.IO.Path.Combine(LauncherData.DataFolder, "saved logs.txt"));
                }
                else w.ShowTab(int.Parse(tab));
                w.Show();
                string went = null;
                if (tab.StartsWith("find=") || tab.StartsWith("line="))
                {
                    // "find=words;more words": what each finds, then the first one gone to and lit up (the picture comes a
                    // second later, with it lit); "line=title": that line of the list clicked
                    var soon = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    soon.Tick += delegate
                    {
                        soon.Stop();
                        string q = tab.Substring(5);
                        if (tab.StartsWith("find="))
                        {
                            went = w.TestFind(q);
                            w.TestSearch(q.Split(';')[0], true);
                        }
                        else went = w.TestGoToLine(q);
                    };
                    soon.Start();
                }
                var later = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                later.Tick += delegate
                {
                    later.Stop();
                    if (went != null) System.IO.File.WriteAllText(file + ".txt", went + "\r\nnow: " + w.TestFind(""));
                    if (tab == "remindertest")
                    {
                        System.IO.File.WriteAllText(file + ".txt", w.TestReminders());
                        w.UpdateLayout();
                    }
                    if (tab == "lampsize" || tab == "lampcolors" || tab == "numbers" || tab == "activity" || tab == "ball")
                    {
                        System.IO.File.WriteAllText(file + ".txt", tab == "lampsize" ? w.TestLampSize() : tab == "numbers" ? w.TestNumbers() : tab == "activity" ? w.TestLampActivity()
                            : tab == "ball" ? w.TestEightBall() : w.TestLampColors());
                        w.UpdateLayout();
                    }
                    var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(w);
                    if (Environment.GetEnvironmentVariable("READYLAUNCHER_WORK_HEIGHT") != null) System.IO.File.WriteAllText(file + ".size.txt", "window " + w.ActualHeight + " high, at most " + w.MaxHeight);
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(w.ActualWidth * dpi.DpiScaleX), (int)(w.ActualHeight * dpi.DpiScaleY),
                        96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, System.Windows.Media.PixelFormats.Pbgra32);
                    rtb.Render(w);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                    using (var fs = System.IO.File.Create(file)) enc.Save(fs);
                    w.Close();
                };
                later.Start();
            };
            wait.Start();
        }

        public void OpenSettings(int tab = 0)
        {
            if (settings != null) { settings.ShowTab(tab); settings.Activate(); return; }
            Launcher.RememberBounds();   // so "Custom size" shows the current size
            settings = new SettingsWindow(this);
            settings.ShowTab(tab);
            // Owned by the launcher, so Settings always stays in front of it, even when the launcher is clicked.
            try { new WindowInteropHelper(settings).Owner = new WindowInteropHelper(Launcher).EnsureHandle(); }
            catch (Exception) { }
            ModalOpen = true;
            settings.Closed += delegate { settings = null; ModalOpen = false; };
            settings.ShowActivated = !Program.TestMode;
            settings.Show();
            if (!Program.TestMode) settings.Activate();
        }

        /// <summary>Settings at the lamp strip's reminder.</summary>
        public void OpenReminderSettings()
        {
            OpenSettings(SettingsWindow.LampStripTab);
            if (settings != null) settings.ShowReminder();
        }

        public bool SettingsOpen { get { return settings != null; } }

        /// <summary>Settings closes when the launcher closes (changes not applied yet are dropped, as with Cancel).</summary>
        public void CloseSettings()
        {
            if (settings != null) settings.Close();
        }

        /// <summary>
        /// Put Settings back in front once the launcher has shown or rebuilt its windows (the notes, the strip, the
        /// sensor bar and the volume control each come to the front when they're shown): right away, before they're drawn
        /// in front of it, and again once anything put off till the app is idle has run.
        /// </summary>
        public void RaiseSettings()
        {
            var s = settings;
            if (s == null) return;
            Action raise = () =>
            {
                if (settings != s || !s.IsVisible) return;
                var h = new WindowInteropHelper(s).Handle;
                if (h != IntPtr.Zero)
                    Native.SetWindowPos(h, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            };
            raise();
            Dispatcher.BeginInvoke(raise, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        /// <summary>
        /// Test copies only: Settings opens over the launcher (not focused, as always in a test copy) and a moment later its
        /// OK is clicked by the test, with nothing changed (the launcher still makes its windows again). For a second, the
        /// app's windows on screen are noted front to back whenever that changes, with when each new one is first drawn and
        /// each old one goes: Settings should go out of sight before any are made again, each new one should come into
        /// sight only once drawn, in the right place and in front of the one it replaces, and only then should that go.
        /// </summary>
        internal void TestSettingsOk(Action<string> write)
        {
            OpenSettings();
            var shown = settings;
            if (shown == null) { write("settingsok: Settings didn't open"); return; }
            var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            wait.Tick += delegate
            {
                wait.Stop();
                var names = new System.Collections.Generic.Dictionary<IntPtr, string>();
                var kinds = new System.Collections.Generic.Dictionary<string, int>();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Func<string> at = () => clock.ElapsedMilliseconds.ToString().PadLeft(4) + " ms";
                Func<IntPtr, Window, string> name = (h, w) =>
                {
                    string n;
                    if (names.TryGetValue(h, out n)) return n;
                    string kind = w == shown ? "Settings" : w == Launcher ? "launcher" : w.GetType().Name;
                    int c;
                    kinds.TryGetValue(kind, out c);
                    kinds[kind] = ++c;
                    n = c == 1 ? kind : kind + (c == 2 ? " (new)" : " #" + c);
                    names[h] = n;
                    return n;
                };
                bool settingsBehind = false, oldInFront = false;
                Func<string> order = () =>
                {
                    var ours = new System.Collections.Generic.Dictionary<IntPtr, Window>();
                    foreach (Window w in Application.Current.Windows)
                    {
                        var h = new WindowInteropHelper(w).Handle;
                        if (h != IntPtr.Zero) ours[h] = w;
                    }
                    var line = new System.Collections.Generic.List<string>();
                    for (IntPtr h = Native.GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = Native.GetWindow(h, 2))
                        if (ours.ContainsKey(h) && Native.IsWindowVisible(h) && !Native.IsCloaked(h)) line.Add(name(h, ours[h]));
                    if (line.IndexOf("Settings") > 0) settingsBehind = true;
                    foreach (var n in line)
                        if (line.IndexOf(n + " (new)") > line.IndexOf(n)) oldInFront = true;
                    return line.Count == 0 ? "(none)" : string.Join(" > ", line);
                };
                // Where each of them is on screen (in pixels), for a window that shows somewhere it shouldn't for a moment.
                Func<string> places = () =>
                {
                    var line = new System.Collections.Generic.List<string>();
                    foreach (Window w in Application.Current.Windows)
                    {
                        var h = new WindowInteropHelper(w).Handle;
                        Native.Rect r;
                        if (h == IntPtr.Zero || !Native.IsWindowVisible(h) || Native.IsCloaked(h) || !Native.GetWindowRect(h, out r)) continue;
                        line.Add(name(h, w) + " " + r.Left + "," + r.Top + " " + (r.Right - r.Left) + "x" + (r.Bottom - r.Top));
                    }
                    line.Sort(StringComparer.Ordinal);
                    return string.Join("; ", line);
                };
                write("settingsok: front to back before OK: " + order());
                write("  where: " + places());
                var before = new System.Collections.Generic.HashSet<Window>();
                foreach (Window w in Application.Current.Windows)
                {
                    before.Add(w);
                    var ow = w;
                    var h = new WindowInteropHelper(ow).Handle;
                    string label = names.ContainsKey(h) ? names[h] : ow.GetType().Name + " (hidden)";
                    if (ow != shown) ow.Closed += delegate { write("  " + at() + ": " + label + " gone"); };
                }
                shown.Gone = () => write("  " + at() + ": Settings out of sight, " + (shown.WentAtOnce ? "at once" : "FADING OUT (Windows didn't take it)")
                                             + "; the launcher's windows not made again yet: " + (Application.Current.Windows.Count == before.Count ? "yes" : "NO"));
                shown.Closing += delegate { write("  " + at() + ": Settings closing"); };
                shown.TestOk();
                write("  " + at() + ": OK done" + (shown.TestFailure != null ? ", but NOT APPLIED: " + shown.TestFailure : "") + "; front to back now: " + order());
                foreach (Window w in Application.Current.Windows)
                    if (!before.Contains(w))
                    {
                        var nw = w;
                        nw.ContentRendered += delegate { write("  " + at() + ": " + name(new WindowInteropHelper(nw).Handle, nw) + " first drawn"); };
                    }
                string last = null, lastPlaces = null;
                var sample = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(10) };
                sample.Tick += delegate
                {
                    string now = order();
                    if (now != last) { write("  " + at() + ": " + now); last = now; }
                    string where = places();
                    if (where != lastPlaces) { write("  " + at() + " where: " + where); lastPlaces = where; }
                    if (clock.ElapsedMilliseconds < 1600) return;
                    sample.Stop();
                    write("  Settings in front of all the app's windows while it showed: " + (settingsBehind ? "NO" : "yes")
                          + "; each new window in front of the one it replaced: " + (oldInFront ? "NO" : "yes"));
                };
                sample.Start();
            };
            wait.Start();
        }

        public void SettingsChanged(bool startWithWindows, bool resize)
        {
            if (!Program.TestMode) RegisterHotkey(true);   // a test copy never takes the real shortcut
            SetStartup(startWithWindows);
            if (resize) Launcher.ApplyWindowSize();
            if (waitingFile != null && quietTimer != null && Data.Settings.InstallUpdatesAutomatically && Data.Settings.CheckForUpdates)
                quietTimer.Start();   // installing by itself is back on: the update that's waiting goes in at the next quiet moment
            Save();
            Launcher.ApplySettings();
            RaiseSettings();
        }

        // ---------- updates ----------

        System.Windows.Threading.DispatcherTimer updateTimer, quietTimer;
        bool exiting;
        string waitingFile;             // downloaded and checked, waiting for a quiet moment
        Version waitingVersion;
        bool downloadingQuietly;

        /// <summary>The newer release found by the last check (null: none, or not checked yet).</summary>
        public UpdateInfo AvailableUpdate { get; private set; }

        /// <summary>A newer release was found, or one finished downloading (Settings shows it).</summary>
        public event Action UpdateFound;

        /// <summary>True while an update is downloaded and waiting to go in at a quiet moment.</summary>
        public bool UpdateWaiting { get { return waitingFile != null; } }

        /// <summary>The downloaded update waiting for a quiet moment, if it's this release (null otherwise).</summary>
        public string WaitingFileFor(UpdateInfo u)
        {
            return waitingFile != null && waitingVersion == u.Version && System.IO.File.Exists(waitingFile) ? waitingFile : null;
        }

        void RaiseUpdateFound()
        {
            var h = UpdateFound;
            if (h != null) h();
        }

        /// <summary>Remove the copy an update replaced (it may take a moment to finish closing), and old downloads.</summary>
        void CleanUpAfterUpdate()
        {
            System.Threading.Tasks.Task.Run(() => Updates.CleanUpDownloads());
            if (Updates.CleanUp()) return;
            int tries = 0;
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            t.Tick += delegate { if (Updates.CleanUp() || ++tries >= 30) t.Stop(); };
            t.Start();
        }

        /// <summary>
        /// Did the installer an update started put the new version in? Started by it (<paramref name="restarted"/>), it
        /// has; otherwise it's asked only once it's done. Returns true when it didn't go in (it's noted, so it isn't tried
        /// by itself again for a day; with <paramref name="tell"/>, a message from the tray says so, once).
        /// </summary>
        bool InstallerFailed(bool restarted, bool tell)
        {
            var s = Data.Settings;
            var failed = Updates.Parse(s.UpdateFailed);
            if (failed != null && failed <= Updates.Current)
            {
                s.UpdateFailed = "";          // it went in since
                s.UpdateFailedAt = DateTime.MinValue;
                Save();
            }
            var wanted = Updates.Parse(s.UpdateInstalling);
            if (wanted == null) return false;
            if (!restarted && Updates.InstallerRunning(s.UpdateInstallerPid)) return false;   // still at work: asked next time
            s.UpdateInstalling = "";
            s.UpdateInstallerPid = 0;
            string text = Updates.Text(wanted);
            if (Updates.Current >= wanted)
            {
                Save();
                Log.Info("Updates: " + text + " installed");
                return false;
            }
            bool toldBefore = s.UpdateFailed == text;
            s.UpdateFailed = text;
            s.UpdateFailedAt = DateTime.Now;
            Save();
            Log.Warn("Updates: " + text + " didn't go in");
            if (tell && !toldBefore)
                Notify(Program.AppName + " " + text + " couldn't be installed, so you still have " + Updates.CurrentText
                       + ". It tries again tomorrow. Click to install it now.", () => OpenSettings(SettingsWindow.UpdatesTab));
            return true;
        }

        /// <summary>True for the version that didn't go in by itself less than a day ago (it isn't tried by itself again yet).</summary>
        public bool RecentlyFailed(UpdateInfo u)
        {
            var s = Data.Settings;
            return u.VersionText == s.UpdateFailed && DateTime.Now - s.UpdateFailedAt < TimeSpan.FromHours(20);
        }

        /// <summary>
        /// Test copies check by themselves only when they're pointed at a test release (READYLAUNCHER_UPDATE_URL), so one
        /// started from the build folder is never updated from GitHub.
        /// </summary>
        static bool ChecksByItself
        {
            get { return !Program.TestMode || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("READYLAUNCHER_UPDATE_URL")); }
        }

        /// <summary>
        /// Check GitHub about once a day (if allowed), quietly. A new version is put in with nothing shown (if allowed),
        /// otherwise a message from the tray says so. <paramref name="soon"/>: the first check doesn't wait for a day to
        /// pass (so Settings has the version that didn't go in).
        /// </summary>
        void StartUpdateChecks(bool soon)
        {
            updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(Updates.Quick ? 3 : 30) };
            updateTimer.Tick += async delegate
            {
                updateTimer.Interval = TimeSpan.FromHours(3);
                var s = Data.Settings;
                if (!s.CheckForUpdates || !ChecksByItself || exiting) return;
                bool now = soon;
                soon = false;
                if (!now && !Updates.Quick && DateTime.Now - s.LastUpdateCheck < TimeSpan.FromHours(20)) return;
                await CheckForUpdatesAsync(true);
            };
            updateTimer.Start();
        }

        /// <summary>Ask GitHub for the newest release. Returns it (newer or not); a quiet check keeps its errors to the log.</summary>
        public async System.Threading.Tasks.Task<UpdateInfo> CheckForUpdatesAsync(bool quiet)
        {
            try
            {
                var u = await System.Threading.Tasks.Task.Run(() => Updates.Latest());
                var s = Data.Settings;
                s.LastUpdateCheck = DateTime.Now;
                Save();
                if (u.Version > Updates.Current)
                {
                    if (AvailableUpdate == null || AvailableUpdate.Version != u.Version) Log.Info("Updates: version " + u.VersionText + " is available");
                    AvailableUpdate = u;
                    RaiseUpdateFound();
                    if (quiet && u.VersionText != s.SkipVersion && !RecentlyFailed(u))   // one that didn't go in was said already
                    {
                        if (s.InstallUpdatesAutomatically && Updates.FileFor(u) != null) DownloadQuietly(u);
                        else TellAboutUpdate(u);
                    }
                }
                else AvailableUpdate = null;
                return u;
            }
            catch (Exception ex)
            {
                Log.Warn("Updates: checking for a newer version failed", ex);
                if (!quiet) throw;
                return null;
            }
        }

        void TellAboutUpdate(UpdateInfo u)
        {
            Notify(Program.AppName + " " + u.VersionText + " is ready (you have " + Updates.CurrentText + "). Click to see what's new.",
                   () => OpenSettings(SettingsWindow.UpdatesTab));
        }

        /// <summary>Download and check the new version in the background, then wait for a quiet moment to put it in.</summary>
        async void DownloadQuietly(UpdateInfo u)
        {
            if (waitingFile != null && waitingVersion == u.Version)
            {
                if (quietTimer != null) quietTimer.Start();   // (stopped while installing by itself was off)
                return;
            }
            if (downloadingQuietly) return;
            downloadingQuietly = true;
            try
            {
                string file = await System.Threading.Tasks.Task.Run(() => Updates.Download(u, null, () => exiting));
                if (exiting) return;
                if (waitingFile != null && !string.Equals(waitingFile, file, StringComparison.OrdinalIgnoreCase))
                    try { System.IO.File.Delete(waitingFile); } catch (Exception) { }   // an older one still waiting
                waitingFile = file;
                waitingVersion = u.Version;
                Log.Info("Updates: " + u.VersionText + " downloaded; it goes in at a quiet moment");
                RaiseUpdateFound();
                if (quietTimer == null)
                {
                    quietTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(Updates.Quick ? 2 : 60) };
                    quietTimer.Tick += delegate { InstallIfQuiet(); };
                }
                quietTimer.Start();
            }
            catch (Exception ex)
            {
                Log.Warn("Updates: the download failed (tried again at the next check)", ex);
            }
            finally { downloadingQuietly = false; }
        }

        /// <summary>
        /// A quiet moment: the launcher and all its windows closed (Settings, the notes, a dialog), and nobody at the
        /// keyboard or mouse for a few minutes. Restarting then loses nothing, and nobody sees it.
        /// </summary>
        bool QuietMoment()
        {
            if (exiting || ModalOpen || settings != null) return false;
            foreach (Window w in Windows)
                if (w.IsVisible) return false;
            return Native.IdleTime() >= TimeSpan.FromSeconds(Updates.Quick ? 5 : 180);
        }

        void InstallIfQuiet()
        {
            var s = Data.Settings;
            if (waitingFile == null || !s.InstallUpdatesAutomatically || !s.CheckForUpdates) { quietTimer.Stop(); return; }
            if (!QuietMoment()) return;
            quietTimer.Stop();
            string file = waitingFile;
            waitingFile = null;
            string error = ApplyUpdate(file, true);   // on success the launcher closes; the new version starts
            if (error == null) return;
            // It can't go in by itself (the installer can't be started, the folder can't be written to): it's offered
            // the usual way, and tried by itself again a day later.
            Log.Warn("Updates: it couldn't go in by itself: " + error);
            NotInstalled(waitingVersion);
            try { System.IO.File.Delete(file); } catch (Exception) { }
            RaiseUpdateFound();
            if (AvailableUpdate != null) TellAboutUpdate(AvailableUpdate);
        }

        void NotInstalled(Version v)
        {
            if (v == null) return;
            var s = Data.Settings;
            s.UpdateFailed = Updates.Text(v);
            s.UpdateFailedAt = DateTime.Now;
            Save();
        }

        /// <summary>
        /// Put a downloaded, checked update in and restart into it: an installer is started (it waits for the launcher to
        /// close, then starts the new version), or the program is swapped in and started. Returns what went wrong, or null
        /// (and the launcher closes). <paramref name="silently"/>: nothing is shown, and the new version starts out of
        /// sight with no message; otherwise the installer shows its progress and the launcher opens again.
        /// </summary>
        public string ApplyUpdate(string downloaded, bool silently)
        {
            if (Updates.IsInstaller(downloaded))
            {
                string error = StartInstaller(downloaded, silently ? "auto" : "click");
                if (error != null) return error;
            }
            else
            {
                string problem = Updates.Install(downloaded);
                if (problem != null) return problem;
                try
                {
                    string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, silently ? "--background --updated --silent" : "--updated")
                    {
                        UseShellExecute = false, WorkingDirectory = System.IO.Path.GetDirectoryName(exe)
                    });
                }
                catch (Exception ex)
                {
                    Log.Error("Updates: the new version couldn't be started, so the old one was put back", ex);
                    Updates.Restore();
                    return "The new version couldn't be started (" + ex.Message + "), so nothing was changed.";
                }
            }
            if (waitingFile != null && !string.Equals(waitingFile, downloaded, StringComparison.OrdinalIgnoreCase))
            {
                try { System.IO.File.Delete(waitingFile); } catch (Exception) { }   // one waiting for a quiet moment isn't needed now
                waitingFile = null;
            }
            ExitApp("for an update");
            return null;
        }

        /// <summary>
        /// Start a downloaded installer (see <see cref="Updates.RunInstaller"/>), noting which version it's for so the
        /// next start can tell whether it went in. Null once it has started, otherwise what went wrong.
        /// </summary>
        string StartInstaller(string setup, string mode)
        {
            var s = Data.Settings;
            var fv = System.Diagnostics.FileVersionInfo.GetVersionInfo(setup);
            s.UpdateInstalling = fv.FileMajorPart + "." + fv.FileMinorPart + "." + fv.FileBuildPart;
            try { s.UpdateInstallerPid = Updates.RunInstaller(setup, mode); }
            catch (Exception ex)
            {
                Log.Error("Updates: the installer couldn't be started", ex);
                s.UpdateInstalling = "";
                s.UpdateInstallerPid = 0;
                return "The installer couldn't be started (" + ex.Message + ").";
            }
            finally { Save(); }
            Log.Info("Updates: installer for " + s.UpdateInstalling + " started (" + mode + ")");
            return null;
        }

        /// <summary>
        /// Exit from the tray menu, with an update downloaded and waiting for a quiet moment: it goes in now, with nothing
        /// shown, and the launcher isn't started again (the next start is the new version).
        /// </summary>
        void InstallOnExit()
        {
            string file = waitingFile;
            var s = Data.Settings;
            if (file == null || exiting || !s.InstallUpdatesAutomatically || !s.CheckForUpdates) return;
            waitingFile = null;
            if (quietTimer != null) quietTimer.Stop();
            string error = Updates.IsInstaller(file) ? StartInstaller(file, "exit") : Updates.Install(file);
            if (error == null) Log.Info("Updates: " + Updates.Text(waitingVersion) + " goes in as the launcher closes");
            else
            {
                Log.Warn("Updates: it couldn't go in on exit: " + error);
                NotInstalled(waitingVersion);
            }
        }

        // ---------- export / import ----------

        public const string BeforeImportFile = "launcher.before-import.xml";

        public void ExportTo(string file)
        {
            Launcher.PrepareForSave();
            Save();
            Backup.Export(Data, file);
        }

        // ---------- automatic backups ----------

        System.Windows.Threading.DispatcherTimer backupTimer;
        DateTime lastBackupWarning = DateTime.MinValue;

        /// <summary>"Launcher backup 2026-11-16 14-05-32.xml": the date and time it was made (Windows file names can't contain ':').</summary>
        public static string BackupFileName(DateTime when)
        {
            return "Launcher backup " + when.ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture) + ".xml";
        }

        /// <summary>Check for a due automatic backup shortly after start, then every 30 minutes.</summary>
        void StartAutoBackups()
        {
            backupTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(Program.TestMode ? 3 : 60) };
            backupTimer.Tick += delegate
            {
                backupTimer.Interval = TimeSpan.FromMinutes(30);
                AutoBackupIfDue(false);
            };
            backupTimer.Start();
        }

        /// <summary>
        /// Save an automatic backup if it's switched on and the chosen number of days has passed since the last one
        /// (or always, with <paramref name="now"/>). Returns the file saved, or null; <paramref name="problem"/> says why not.
        /// </summary>
        public string AutoBackupIfDue(bool now)
        {
            string problem;
            return AutoBackupIfDue(now, out problem);
        }

        public string AutoBackupIfDue(bool now, out string problem)
        {
            problem = null;
            var s = Data.Settings;
            if (!now && (!s.AutoBackup || DateTime.Now - s.LastAutoBackup < TimeSpan.FromDays(Math.Max(1, s.AutoBackupDays)))) return null;
            string folder = s.BackupFolder;
            try
            {
                System.IO.Directory.CreateDirectory(folder);
                DateTime when = DateTime.Now;
                string file = System.IO.Path.Combine(folder, BackupFileName(when));
                ExportTo(file);
                s.LastAutoBackup = when;
                Save();
                Log.Info(now ? "Backup saved (Back up now)" : "Automatic backup saved");
                return file;
            }
            catch (Exception ex)
            {
                problem = ex.Message;
                Log.Warn("The backup couldn't be saved", ex);
                // Say so (at most twice a day), e.g. when the backup drive isn't plugged in.
                if (!now && DateTime.Now - lastBackupWarning > TimeSpan.FromHours(12))
                {
                    lastBackupWarning = DateTime.Now;
                    Notify("The automatic backup couldn't be saved to " + folder + ". " + ex.Message);
                }
                return null;
            }
        }

        /// <summary>Swap in everything from a backup. The current setup is kept as launcher.before-import.xml.</summary>
        public void ImportBackup(LauncherBackup b)
        {
            Launcher.PrepareForDataSwap();
            Save();
            try { Data.WriteTo(System.IO.Path.Combine(LauncherData.DataFolder, BeforeImportFile)); }
            catch (Exception ex) { Log.Warn("The setup from before the import couldn't be kept", ex); }
            Backup.RestorePictures(b);
            var d = b.Data;
            // Keep this PC's window position: the backup may come from a different screen layout.
            d.Settings.WinLeft = Data.Settings.WinLeft;
            d.Settings.WinTop = Data.Settings.WinTop;
            // And where this PC's updates are at (the backup's would be another PC's, or older).
            d.Settings.LastUpdateCheck = Data.Settings.LastUpdateCheck;
            d.Settings.UpdateInstalling = Data.Settings.UpdateInstalling;
            d.Settings.UpdateInstallerPid = Data.Settings.UpdateInstallerPid;
            d.Settings.UpdateFailed = Data.Settings.UpdateFailed;
            d.Settings.UpdateFailedAt = Data.Settings.UpdateFailedAt;
            Data = d;
            Save();
            Log.Info("A backup was imported");
            if (!Program.TestMode) RegisterHotkey(true);
            Launcher.ApplyWindowSize();
            Launcher.ApplySettings();
        }

        public static bool IsStartupEnabled()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKeyPath))
                return k != null && k.GetValue(RunValue) != null;
        }

        static string StartupCommand { get { return "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\" --background"; } }

        static void SetStartup(bool on)
        {
            if (!MayChangeStartup) return;   // never repoint the real startup entry at a test copy
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (on) k.SetValue(RunValue, StartupCommand);
                    else k.DeleteValue(RunValue, false);
                }
            }
            catch (Exception ex) { Log.Warn("Starting with Windows couldn't be switched " + (on ? "on" : "off"), ex); }
        }

        /// <summary>
        /// Starting with Windows was on under the old name (WinLauncher): keep it on, under the new name and for this copy.
        /// </summary>
        static void MoveOldStartupEntry()
        {
            if (!MayChangeStartup) return;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (k == null || k.GetValue(OldRunValue) == null) return;
                    k.SetValue(RunValue, StartupCommand);
                    k.DeleteValue(OldRunValue, false);
                }
            }
            catch (Exception) { }
        }

        /// <summary>Exit from the tray menu: an update that's downloaded and waiting goes in as the launcher closes.</summary>
        public void ExitByUser()
        {
            InstallOnExit();
            ExitApp("Exit was chosen from the tray icon");
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (!exiting) Log.Closed("Windows is ending the session");   // (WPF closed the app on its own: see SessionEndGuard)
            base.OnExit(e);
        }

        /// <summary>Close the launcher, saving everything first. <paramref name="why"/> goes in the log.</summary>
        public void ExitApp(string why)
        {
            if (exiting) return;
            exiting = true;
            if (updateTimer != null) updateTimer.Stop();
            if (quietTimer != null) quietTimer.Stop();
            Launcher.HideLauncher();
            Save();
            Native.UnregisterHotKey(hotkeyWindow.Handle, HotkeyId);
            tray.Visible = false;
            tray.Dispose();
            Launcher.AllowClose = true;
            Log.Closed(why);
            Shutdown();
        }
    }
}
