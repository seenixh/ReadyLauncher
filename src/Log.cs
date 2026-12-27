using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace ReadyLauncher
{
    internal enum LogLevel { Info, Warn, Error }

    /// <summary>
    /// A log in a text file that starts over (keeping the previous one as .old) when it gets big. Every line is masked for
    /// personal details before it's written (see <see cref="LogPrivacy"/>). Nothing here throws because of the file, so
    /// logging can't take the app down.
    /// </summary>
    internal sealed class LogFile
    {
        /// <summary>Start the line written at each start, and the one written when the launcher closes normally.</summary>
        public const string StartedText = "Started: ", ClosedText = "Closed: ";

        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(1);
        const string TimeFormat = "yyyy-MM-dd HH:mm:ss.fff";

        readonly object gate = new object();
        readonly LogPrivacy privacy;
        readonly long maxBytes;
        readonly Func<DateTime> now;
        string lastText;
        DateTime lastAt;
        int repeats;

        public string FilePath { get; private set; }
        public string OldPath { get { return FilePath + ".old"; } }

        public LogFile(string path, LogPrivacy privacy, long maxBytes, Func<DateTime> now)
        {
            FilePath = path;
            this.privacy = privacy;
            this.maxBytes = maxBytes;
            this.now = now ?? (() => DateTime.Now);
        }

        public string Mask(string text) { return privacy.Mask(text); }

        /// <summary>Adds a line, with an exception's details under it (its own text is masked too).</summary>
        public void Write(LogLevel level, string message, Exception ex = null)
        {
            try
            {
                string text = privacy.Mask(ex == null ? message : message + Environment.NewLine + "[0x" + ex.HResult.ToString("X8") + "] " + ex);
                lock (gate)
                {
                    var t = now();
                    // The same problem over and over (say, on every tick of a timer) is counted instead of filling the log.
                    if (level != LogLevel.Info && text == lastText && t >= lastAt && t - lastAt < RepeatWindow) { repeats++; return; }
                    WriteRepeats();
                    lastText = level == LogLevel.Info ? null : text;
                    lastAt = t;
                    Append(Line(t, level, text));
                }
            }
            catch (Exception) { }   // logging must never take the app down
        }

        /// <summary>Adds lines as they are, but masked (a log this one takes over).</summary>
        public void AddOld(IEnumerable<string> lines)
        {
            lock (gate) Append(privacy.Mask(string.Join(Environment.NewLine, lines)));
        }

        /// <summary>
        /// Whether the last run was closed normally: true, false (it crashed, was ended, or the PC lost power), or null when
        /// the log doesn't say. Ask before writing this run's start line.
        /// </summary>
        public bool? LastRunClosedNormally()
        {
            foreach (var path in new[] { FilePath, OldPath })
                foreach (var line in Lines(Read(path)).Reverse())
                {
                    string message = MessageOf(line);
                    if (message == null) continue;
                    if (message.StartsWith(ClosedText, StringComparison.Ordinal)) return true;
                    if (message.StartsWith(StartedText, StringComparison.Ordinal)) return false;
                }
            return null;
        }

        /// <summary>The whole log, oldest line first (empty when there's none).</summary>
        public string ReadAll()
        {
            lock (gate)
            {
                try { WriteRepeats(); } catch (Exception) { }
                return string.Join(Environment.NewLine, Lines(Read(OldPath)).Concat(Lines(Read(FilePath))));
            }
        }

        /// <summary>The newest warnings and errors, each with the line under it when that says which error it was.</summary>
        public static List<string> Problems(string log, int most)
        {
            var lines = Lines(log).ToArray();
            var at = Enumerable.Range(0, lines.Length).Where(i => IsProblem(lines[i])).ToList();
            var found = new List<string>();
            foreach (int i in at.Skip(Math.Max(0, at.Count - most)))
            {
                found.Add(lines[i]);
                if (i + 1 < lines.Length && lines[i + 1].StartsWith("[0x", StringComparison.Ordinal)) found.Add("    " + lines[i + 1]);
            }
            return found;
        }

        void WriteRepeats()
        {
            if (repeats == 0) return;
            int times = repeats;
            repeats = 0;
            Append(Line(lastAt, LogLevel.Info, "The problem above happened " + times.ToString(CultureInfo.InvariantCulture) + " more time" + (times == 1 ? "" : "s") + " within a minute"));
        }

        void Append(string line)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            var info = new FileInfo(FilePath);
            if (info.Exists && info.Length > maxBytes)
            {
                File.Delete(OldPath);
                File.Move(FilePath, OldPath);
            }
            byte[] bytes = Utf8.GetBytes(line + Environment.NewLine);
            // (The copy an update replaces may still be writing its last line: wait a moment for it.)
            for (int tries = 0; ; tries++)
                try
                {
                    using (var fs = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.Read)) fs.Write(bytes, 0, bytes.Length);
                    return;
                }
                catch (IOException) { if (tries >= 3) throw; Thread.Sleep(15); }
        }

        static string Line(DateTime t, LogLevel level, string text)
        {
            string word = level == LogLevel.Info ? "INFO " : level == LogLevel.Warn ? "WARN " : "ERROR";
            return t.ToString(TimeFormat, CultureInfo.InvariantCulture) + " " + word + " " + text;
        }

        // "2026-12-26 09:00:00.123 INFO  Started: ..." -> "Started: ..."; null for a line that isn't the start of an entry
        static string MessageOf(string line)
        {
            int start = TimeFormat.Length + 7;
            return line.Length > start && char.IsDigit(line[0]) && line[10] == ' ' && line[TimeFormat.Length] == ' ' ? line.Substring(start) : null;
        }

        static bool IsProblem(string line)
        {
            if (MessageOf(line) == null) return false;
            string level = line.Substring(TimeFormat.Length + 1, 5);
            return level == "WARN " || level == "ERROR";
        }

        static IEnumerable<string> Lines(string text)
        {
            return string.IsNullOrEmpty(text) ? new string[0] : text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        }

        /// <summary>A text file's contents, even while something is writing to it; null when it can't be read.</summary>
        public static string Read(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs, Encoding.UTF8, true))
                    return r.ReadToEnd();
            }
            catch (Exception) { return null; }
        }
    }

    /// <summary>
    /// The launcher's log, ReadyLauncher.log beside its settings: errors and crashes with their details, warnings, and what
    /// it was doing (starts, closing, updates, backups). The names of icons, notes and texts must not be logged at all;
    /// anything else personal is masked (see <see cref="LogPrivacy"/>). Settings, Logs saves it (see <see cref="LogReport"/>).
    /// </summary>
    internal static class Log
    {
        public const string FileName = "ReadyLauncher.log";
        static LogFile file;
        static readonly HashSet<string> said = new HashSet<string>();

        public static LogFile File { get { return file; } }

        /// <summary>Opens the log and writes this run's first lines: whether the last run ended well, and the versions.</summary>
        public static void Start(string how)
        {
            try
            {
                file = new LogFile(Path.Combine(LauncherData.DataFolder, FileName), Privacy(LauncherData.DataFolder), 1000 * 1000, null);
                TakeOverUpdatesLog();
                if (file.LastRunClosedNormally() == false)
                    Warn("The last run didn't close normally: it crashed, was ended (say, in Task Manager), or the PC lost power");
                Info(LogFile.StartedText + Program.AppName + " " + LogReport.VersionText + ", " + how + ", on " + LogReport.WindowsText + ", " + LogReport.DotNetText);
                if (LauncherData.PortableBlocked) Warn("This portable copy can't write to its own folder, so its setup is kept in the usual place");
            }
            catch (Exception) { }
        }

        /// <summary>The last line of a run that closes normally.</summary>
        public static void Closed(string why) { Info(LogFile.ClosedText + why); }

        /// <summary>Something the launcher did, worth knowing when a problem is looked at.</summary>
        public static void Info(string message) { if (file != null) file.Write(LogLevel.Info, message); }

        /// <summary>Something that went wrong without being the launcher's fault (no internet, a drive that's unplugged).</summary>
        public static void Warn(string message, Exception ex = null)
        {
            if (file != null) file.Write(LogLevel.Warn, ex == null ? message : message + ": " + Describe(ex));
        }

        /// <summary>A warning about something that's tried over and over: written once a run.</summary>
        public static void WarnOnce(string message, Exception ex = null)
        {
            lock (said) if (!said.Add(message)) return;
            Warn(message + " (noted once a run)", ex);
        }

        public static void Error(string message, Exception ex) { if (file != null) file.Write(LogLevel.Error, message, ex); }

        /// <summary>What went wrong, in one line, down to its first cause.</summary>
        static string Describe(Exception ex)
        {
            var causes = new List<string>();
            for (var e = ex; e != null && causes.Count < 5; e = e.InnerException)
                causes.Add(e.GetType().Name + " 0x" + e.HResult.ToString("X8") + ": " + (e.Message ?? "").Replace("\r", "").Replace('\n', ' '));
            return string.Join(" <- ", causes);
        }

        /// <summary>Versions before 2.7 kept notes on updates in updates.log, unmasked: they move into this log, masked.</summary>
        static void TakeOverUpdatesLog()
        {
            try
            {
                string old = Path.Combine(LauncherData.DataFolder, "updates.log");
                string text = LogFile.Read(old);
                if (text == null) return;
                var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0)
                    .Select(l => l.Length > 25 && l.Substring(23, 2) == "  " ? l.Substring(0, 23) + " INFO  Updates: " + l.Substring(25) : l).ToList();
                if (lines.Count > 0) file.AddOld(lines);
                System.IO.File.Delete(old);
            }
            catch (Exception) { }   // tried again at the next start
        }

        /// <summary>The masking for this PC: its user's and its own names, and the launcher's folders.</summary>
        static LogPrivacy Privacy(string dataFolder)
        {
            var names = new List<KeyValuePair<string, string>>();
            Action<string, string> name = (n, mark) => names.Add(new KeyValuePair<string, string>(n, mark));
            name(Environment.UserName, LogPrivacy.UserMark);
            name(Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), LogPrivacy.UserMark);
            name(Environment.MachineName, LogPrivacy.PcMark);
            name(Environment.UserDomainName, LogPrivacy.PcMark);
            name(Updates.Account, LogPrivacy.AccountMark);
            foreach (var full in FullNames())
            {
                name(full, LogPrivacy.NameMark);
                foreach (var part in full.Split(new[] { ' ', '@' }, StringSplitOptions.RemoveEmptyEntries))
                    if (part.Length > 2) name(part, LogPrivacy.NameMark);
            }
            return new LogPrivacy(names, new[]
            {
                new KeyValuePair<string, string>(dataFolder, "<data folder>"),
                new KeyValuePair<string, string>(Path.GetDirectoryName(typeof(Log).Assembly.Location), "<app folder>"),
                new KeyValuePair<string, string>(Updates.Folder, "<update folder>")
            });
        }

        /// <summary>The user's full name, as Windows knows it.</summary>
        static IEnumerable<string> FullNames()
        {
            var found = new List<string>();
            foreach (var at in new[]
            {
                new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI", "LastLoggedOnDisplayName" },
                new[] { @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "RegisteredOwner" },
                new[] { @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "RegisteredOrganization" }
            })
                try
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(at[0]))
                    {
                        var n = k == null ? null : k.GetValue(at[1]) as string;
                        if (!string.IsNullOrWhiteSpace(n)) found.Add(n.Trim());
                    }
                }
                catch (Exception) { }   // not readable: the other masks still apply
            return found;
        }
    }
}
