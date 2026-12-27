using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ReadyLauncher
{
    /// <summary>
    /// Keeps personal details out of the log. Every line is masked as it's written, and again when the logs are saved.
    /// Masked: the user's, this PC's and account names, email, IP and hardware addresses, web addresses other than
    /// GitHub's, account IDs, coordinates and the time zone. A path keeps only its drive and file type
    /// (C:\Users\Anna\Taxes\2025.pdf -> C:\...\*), except the launcher's own files in its own folders
    /// (&lt;data folder&gt;\launcher.xml), which are needed to look into a problem. The names of icons, notes and texts are
    /// never logged at all.
    /// </summary>
    internal sealed class LogPrivacy
    {
        public const string UserMark = "<user>", PcMark = "<pc>", NameMark = "<name>", AccountMark = "<account>", EmailMark = "<email>",
            IpMark = "<ip>", HardwareMark = "<hardware address>", LocationMark = "<location>", ShareMark = "<share>", WebMark = "<web address>";

        /// <summary>What a line becomes when it can't be checked: never the line as it is.</summary>
        public const string LeftOut = "(a line that couldn't be checked for personal details was left out)";

        const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
        const int MaxLineLength = 8000;
        const string Dots = "\u2026";

        /// <summary>Words too common to mask as a name: a user called "Ready" mustn't turn the app into "&lt;user&gt; Launcher".</summary>
        static readonly HashSet<string> CommonWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "user", "users", "admin", "administrator", "owner", "guest", "default", "public", "home", "pc", "desktop", "laptop", "system",
            "windows", "microsoft", "app", "apps", "the", "and", "info", "warn", "error", "file", "files", "ready", "launcher", "readylauncher",
            "winlauncher", "backup", "update", "updates", "data", "log", "logs", "folder", "workgroup", "local", "none", "in", "at", "on", "to", "of",
            "started", "closed", "settings", "notes", "screen", "screens", "lamp", "lamps", "strip", "icon", "icons", "theme", "setup", "installed"
        };

        /// <summary>File types that say nothing about the user, so a masked path keeps them.</summary>
        static readonly HashSet<string> KnownTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "xml", "bad", "bak", "tmp", "txt", "old", "log", "exe", "dll", "dat", "msg", "lnk", "url", "cs", "rltheme", "png", "jpg", "jpeg", "bmp",
            "gif", "ico", "zip", "part", "msi", "bat", "cmd", "ps1", "inf", "sys"
        };

        /// <summary>The launcher's own files, as it names them.</summary>
        const string OwnFiles =
            @"(?:launcher\.xml(?:\.tmp|\.bad)?|launcher\.before-import\.xml(?:\.tmp)?|ReadyLauncher\.log(?:\.old|\.tmp)?|updates\.log|\.write-test" +
            @"|portable\.txt|Data|Pictures|unins\d+\.(?:exe|dat|msg)" +
            @"|ReadyLauncher(?:-\d+(?:\.\d+)*)?(?:-Setup)?\.(?:exe|log)(?:\.old|\.[0-9a-f]{8}\.part)?)";

        static Regex Make(string pattern) { return new Regex(pattern, Options, Timeout); }

        // A path in quotes, up to the last quote on the line: names may hold apostrophes themselves ('C:\Bob's files\a.txt').
        static readonly Regex QuotedPath = Make(@"(?<q>['""])(?<p>(?:file:/+)?(?:\\\\\?\\)?(?:[A-Z]:[\\/]|\\\\)[^\r\n]*)\k<q>");

        // A path without quotes, up to a character no path can hold, or the next path.
        static readonly Regex BarePath = Make(
            @"(?<![A-Z])(?:file:/+)?(?:\\\\\?\\)?(?:[A-Z]:[\\/]|\\\\(?=[^\\\s<]))(?:(?!(?<![A-Z])[A-Z]:[\\/])[^\r\n""<>|*?:])*");

        // What HidePath makes, or its start (up to the *).
        static readonly Regex MaskedPath = Make(@"^(?:[A-Z]:|\\\\<share>)\\\u2026(?:\\(?:\*(?:\.[a-z0-9]{1,7})?)?)?$");

        // A file name alone in quotes ('Holiday.mp4'), but not a type name ('System.String'), one of the launcher's own files, or
        // GitHub's address ('api.github.com'), which the updates come from.
        static readonly Regex QuotedFileName = Make(
            @"(?<!\w)(?<q>['""])(?!(?:System|Microsoft|Windows|MS|ReadyLauncher|PresentationFramework|PresentationCore|WindowsBase|launcher|portable)[.-]|(?:[\w-]+\.)*github(?:usercontent)?\.com\k<q>)" +
            @"(?<n>[^""\r\n\u2026<>:/\\|?*]*\.[A-Z0-9]{1,7})\k<q>");

        static readonly Regex FileType = Make(@"[^\\/]\.([A-Za-z0-9]{1,7})\W*$");
        static readonly Regex Email = Make(@"[A-Z0-9._%+-]+@[A-Z0-9-]+(?:\.[A-Z0-9-]+)*\.[A-Z]{2,}");
        static readonly Regex AccountId = Make(@"\bS-1-(?:5-21|12-1)-[\d-]+");

        // Any web address but GitHub's (where the updates come from) and this PC itself.
        static readonly Regex WebAddress = Make(
            @"\b(?:https?|ftp)://(?!(?:[\w-]+\.)*github(?:usercontent)?\.com(?![\w.-])|localhost\b|127\.0\.0\.1\b|<)[^\s""'<>]+");

        static readonly Regex Coordinates = Make(@"(?<![\w.])-?\d{1,3}\.\d{3,}\s*,\s*-?\d{1,3}\.\d{3,}(?![\w.])");
        static readonly Regex TimeZone = Make(@"(?<=\bTime zone: ?)(?:UTC|GMT)\s*[+-]?[\d:]*");   // in the installer's own logs
        static readonly Regex Hardware = Make(@"(?<![\w:-])(?:[0-9A-F]{2}(?<s>[:-]))(?:[0-9A-F]{2}\k<s>){4}[0-9A-F]{2}(?![\w:-])");

        // Not a version number (version 2.7.0.0, Version=4.0.0.0) and not this PC itself (127.x.x.x).
        static readonly Regex Ipv4 = Make(
            @"(?<![\w.=-])(?<!version:?\s*)(?!127\.)(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?!\w|\.\d)");

        // Eight groups, or "::" somewhere, so a time (10:53:00) isn't one; not this PC itself (::1).
        static readonly Regex Ipv6 = Make(
            @"(?<![\w:.])(?!::1(?![\w:]))(?:(?:[0-9A-F]{1,4}:){7}[0-9A-F]{1,4}|(?:[0-9A-F]{1,4}:){0,6}[0-9A-F]{0,4}::(?:[0-9A-F]{1,4}:){0,6}[0-9A-F]{1,4})(?:%\w+)?(?![\w:]|\.\d)");

        readonly List<KeyValuePair<Regex, string>> folders = new List<KeyValuePair<Regex, string>>();
        readonly List<KeyValuePair<Regex, string>> names = new List<KeyValuePair<Regex, string>>();

        /// <param name="names">Names to mask as whole words, each with its mark (longest first, whatever their order here).</param>
        /// <param name="folders">The launcher's own folders, each with the mark to show for it, such as "&lt;data folder&gt;".</param>
        public LogPrivacy(IEnumerable<KeyValuePair<string, string>> names, IEnumerable<KeyValuePair<string, string>> folders)
        {
            foreach (var f in folders.OrderByDescending(f => (f.Key ?? "").Length))
            {
                string folder = (f.Key ?? "").Trim().TrimEnd('\\', '/');
                if (folder.Length < 4) continue;   // not the whole of a drive
                this.folders.Add(new KeyValuePair<Regex, string>(
                    Make(@"(?<![\w\\/:])" + Regex.Escape(folder) + @"(?:\\(?<file>" + OwnFiles + @")(?![\w\\/.-]*[\w\\/-])|\\?(?=['"",;)]|\.?$))"), f.Value));
            }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in names.OrderByDescending(n => (n.Key ?? "").Length))
            {
                string word = (n.Key ?? "").Trim();
                if (word.Length < 2 || CommonWords.Contains(word) || !seen.Add(word)) continue;
                this.names.Add(new KeyValuePair<Regex, string>(Make(@"(?<!\w)" + Regex.Escape(word) + @"(?!\w)"), n.Value));
            }
        }

        /// <summary>The text with the personal details in it masked, line by line. Masking it again changes nothing.</summary>
        public string Mask(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.IndexOfAny(new[] { '\r', '\n' }) < 0) return MaskLine(text);
            return string.Join(Environment.NewLine, text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(MaskLine));
        }

        string MaskLine(string line)
        {
            if (line.Length == 0) return line;
            if (line.Length > MaxLineLength) line = line.Substring(0, MaxLineLength) + " (cut)";
            try
            {
                foreach (var f in folders)
                {
                    string mark = f.Value;
                    line = f.Key.Replace(line, m => mark + (m.Groups["file"].Success ? @"\" + m.Groups["file"].Value : ""));
                }
                line = WebAddress.Replace(line, WebMark);
                line = QuotedPath.Replace(line, m => m.Groups["q"].Value + HidePath(m.Groups["p"].Value) + m.Groups["q"].Value);
                line = BarePath.Replace(line, m => HidePath(m.Value) + (m.Value.EndsWith(" ") ? " " : ""));
                line = QuotedFileName.Replace(line, m => m.Groups["q"].Value + "*" + KeptType(m.Groups["n"].Value) + m.Groups["q"].Value);
                line = AccountId.Replace(line, AccountMark);
                line = Email.Replace(line, EmailMark);
                line = TimeZone.Replace(line, LocationMark);
                line = Coordinates.Replace(line, LocationMark);
                line = Hardware.Replace(line, HardwareMark);
                line = Ipv4.Replace(line, IpMark);
                line = Ipv6.Replace(line, IpMark);
                foreach (var n in names) line = n.Key.Replace(line, n.Value);
                return line;
            }
            catch (Exception) { return LeftOut; }
        }

        /// <summary>C:\Users\Anna\Taxes\2025.txt -> C:\...\*.txt (with a single character for the dots).</summary>
        static string HidePath(string path)
        {
            string clean = path.Trim();
            if (MaskedPath.IsMatch(clean)) return clean;
            if (clean.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(5).TrimStart('/');
            if (clean.StartsWith(@"\\?\", StringComparison.Ordinal)) clean = clean.Substring(4);
            bool drive = clean.Length >= 2 && clean[1] == ':';
            if (drive && clean.Length <= 3) return char.ToUpperInvariant(clean[0]) + @":\";
            string root = drive ? char.ToUpperInvariant(clean[0]) + ":" : @"\\" + ShareMark;
            string type = KeptType(clean);
            return root + @"\" + Dots + (type.Length > 0 ? @"\*" + type : "");
        }

        static string KeptType(string file)
        {
            var type = FileType.Match(file);
            return type.Success && KnownTypes.Contains(type.Groups[1].Value) ? "." + type.Groups[1].Value.ToLowerInvariant() : "";
        }
    }
}
