using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using WF = System.Windows.Forms;

namespace ReadyLauncher
{
    /// <summary>
    /// The logs saved as one text file, for looking into a problem: what this copy is (its version, Windows, the screens and
    /// which parts are switched on), the newest problems, the launcher's log, and the logs of the installers its updates ran.
    /// Everything in it is masked for personal details (see <see cref="LogPrivacy"/>), and nothing in it is the user's own:
    /// icons, notes and texts are only counted.
    /// </summary>
    internal static class LogReport
    {
        /// <summary>"ReadyLauncher-logs-2026-12-26-2310.txt"</summary>
        public static string FileName { get { return "ReadyLauncher-logs-" + DateTime.Now.ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture) + ".txt"; } }

        /// <summary>"2.7 (installed)"</summary>
        public static string VersionText
        {
            get { return Updates.CurrentText + (Updates.Installed ? " (installed)" : LauncherData.PortableFolder != null || LauncherData.PortableBlocked ? " (portable)" : " (stand-alone)"); }
        }

        public static string DotNetText { get { return RuntimeInformation.FrameworkDescription; } }

        /// <summary>"Windows 11 Pro 25H2 (build 26300.1234), 64-bit"</summary>
        public static string WindowsText
        {
            get
            {
                string bits = RuntimeInformation.OSArchitecture == Architecture.X64 ? "64-bit" : RuntimeInformation.OSArchitecture.ToString();
                try
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    {
                        string build = k.GetValue("CurrentBuildNumber") as string ?? "?", product = k.GetValue("ProductName") as string ?? "Windows";
                        int number;
                        if (int.TryParse(build, out number) && number >= 22000) product = product.Replace("Windows 10", "Windows 11");   // it still says 10 there
                        string release = k.GetValue("DisplayVersion") as string;
                        object revision = k.GetValue("UBR");
                        return product + (string.IsNullOrEmpty(release) ? "" : " " + release) + " (build " + build + (revision is int ? "." + revision : "") + "), " + bits;
                    }
                }
                catch (Exception) { return "Windows " + Environment.OSVersion.Version + ", " + bits; }
            }
        }

        /// <summary>"2 (2560 x 1440 at 100%, main; 1920 x 1080 at 125%)"</summary>
        public static string ScreensText
        {
            get
            {
                try
                {
                    var all = WF.Screen.AllScreens;
                    return all.Length + " (" + string.Join("; ", all.Select(s =>
                    {
                        string scale = "";
                        try
                        {
                            uint x, y;
                            var at = new System.Drawing.Point(s.Bounds.Left + s.Bounds.Width / 2, s.Bounds.Top + s.Bounds.Height / 2);
                            if (GetDpiForMonitor(MonitorFromPoint(at, 2), 0, out x, out y) == 0) scale = " at " + Math.Round(x / 0.96) + "%";
                        }
                        catch (Exception) { }
                        return s.Bounds.Width + " x " + s.Bounds.Height + scale + (s.Primary ? ", main" : "");
                    })) + ")";
                }
                catch (Exception) { return "not known"; }
            }
        }

        /// <summary>Writes everything to one text file, all of it masked once more. Throws when the file can't be written.</summary>
        public static void Save(string path, LauncherData data)
        {
            var log = Log.File;
            if (log == null) throw new Exception("the log couldn't be opened.");
            string all = log.ReadAll();
            var text = new StringBuilder();
            text.AppendLine(Program.AppName + " logs, saved " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            text.AppendLine();
            text.AppendLine("Personal details are masked: marks such as <user>, <pc>, <email> and <ip> stand in for them, and files and folders");
            text.AppendLine("other than the launcher's own show only their drive and type, like C:\\\u2026\\*.txt. The names of icons, notes and");
            text.AppendLine("texts are never in here.");
            text.AppendLine();
            text.AppendLine("== This copy ==");
            foreach (var line in About(data)) text.AppendLine(line);

            text.AppendLine();
            text.AppendLine("== Newest problems (details are in the log below) ==");
            var problems = LogFile.Problems(all, 30);
            if (problems.Count == 0) text.AppendLine("(none)");
            foreach (var line in problems) text.AppendLine(line);

            text.AppendLine();
            text.AppendLine("== The launcher's log, oldest first ==");
            text.AppendLine(all.Length == 0 ? "(empty)" : all);

            text.AppendLine();
            text.AppendLine("== The installer's logs of updates ==");
            var installs = InstallerLogs();
            if (installs.Count == 0) text.AppendLine("(none)");
            foreach (var f in installs)
            {
                text.AppendLine("--- " + Path.GetFileName(f) + " ---");
                text.AppendLine((LogFile.Read(f) ?? "(couldn't be read)").TrimEnd());
            }
            File.WriteAllText(path, log.Mask(text.ToString()), new UTF8Encoding(false));
        }

        static List<string> InstallerLogs()
        {
            try { return Directory.Exists(Updates.Folder) ? Directory.GetFiles(Updates.Folder, "*.log").OrderBy(File.GetLastWriteTime).ToList() : new List<string>(); }
            catch (Exception) { return new List<string>(); }
        }

        /// <summary>What this copy is and which parts are switched on. Only counts and choices: nothing the user named or wrote.</summary>
        static IEnumerable<string> About(LauncherData data)
        {
            var s = data.Settings;
            Func<bool, string> on = b => b ? "on" : "off";
            yield return Program.AppName + " " + VersionText + ", " + DotNetText;
            yield return WindowsText;
            yield return "Screens: " + ScreensText + "; WPF drawing tier " + (System.Windows.Media.RenderCapability.Tier >> 16);
            var items = data.AllItems().ToList();
            yield return "Icons: " + items.Count + " (" + items.Count(i => i.Kind == ItemKind.App) + " apps and files, " + items.Count(i => i.Kind == ItemKind.Link) + " links, "
                       + items.Count(i => i.Kind == ItemKind.Keys) + " keyboard shortcuts, " + items.Count(i => i.Kind == ItemKind.Folder) + " folders); lines and texts: "
                       + data.Decorations.Count + "; arranged: " + s.Arrange + "; icon size " + s.IconSize;
            yield return "Window: " + s.WindowSize + "; animation " + s.Animation + " at " + s.AnimationSpeed + "%; opens with " + AppSettings.HotkeyText(s.HotkeyModifiers, s.HotkeyKey)
                       + "; hides after opening an app: " + on(s.HideAfterLaunch) + "; hides on a click outside: " + on(s.HideOnDeactivate);
            yield return "Theme: " + (string.IsNullOrEmpty(s.Theme) ? "none" : Themes.Find(s.Theme) != null ? s.Theme : "one of the user's own") + "; Settings theme " + s.SettingsTheme
                       + "; background picture " + on(!string.IsNullOrEmpty(s.BackgroundImage) && !s.BackgroundImageOff);
            yield return "Lamp strip: " + s.LampPanel + (s.LampPanel == LampPanelPlace.Off ? "" : ", " + s.LampRows + " lamps high, " + s.LampMode + ", colors " + s.LampColors + ", monitor " + s.LampMonitor
                       + ", text " + s.LampTextMode + ", Magic 8 Ball " + on(s.LampEightBall) + ", random colors " + s.LampRandomColors + ", random activity " + on(s.LampRandomActivity))
                       + "; reminders: " + s.Reminders.Count;
            yield return "Quick launch strip: " + s.Dock + (s.Dock == DockSource.Hidden ? "" : ", " + s.DockPos + ", " + s.DockCount + " apps" + (s.DockDetached ? ", detached" : ""))
                       + "; volume control: " + s.Volume + "; notes: " + s.NotesPos + ", " + data.NoteTabs.Count + (data.NoteTabs.Count == 1 ? " tab" : " tabs");
            yield return "Sensors: " + s.Sensors.Count + (s.SensorTiles ? " as tiles" : "") + ", every " + s.SensorInterval.ToString(CultureInfo.InvariantCulture) + " s"
                       + (s.SensorsHidden ? ", hidden" : "") + "; HWiNFO and Libre Hardware Monitor: " + on(s.ExternalSensors);
            yield return "Starts with Windows: " + StartupText() + "; adds new apps by itself: " + on(s.AutoAddNewApps) + "; automatic backups: "
                       + (s.AutoBackup ? "every " + s.AutoBackupDays + " days" : "off");
            yield return "Updates: " + (s.CheckForUpdates ? "checked automatically, " + (s.InstallUpdatesAutomatically ? "installed by themselves" : "installed when chosen") : "checked by hand")
                       + (string.IsNullOrEmpty(s.UpdateFailed) ? "" : "; " + s.UpdateFailed + " didn't go in");
        }

        static string StartupText()
        {
            try { return LauncherApp.IsStartupEnabled() ? "yes" : "no"; }
            catch (Exception) { return "not known"; }
        }

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromPoint(System.Drawing.Point pt, uint flags);

        [DllImport("shcore.dll")]
        static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    }
}
