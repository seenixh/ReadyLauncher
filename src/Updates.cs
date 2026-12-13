using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace ReadyLauncher
{
    /// <summary>A file attached to a release: where it is, its size and GitHub's SHA-256 of it (null when GitHub gives none).</summary>
    internal class ReleaseFile
    {
        public string Url, Sha256;
        public long Size;
    }

    /// <summary>The newest release on GitHub.</summary>
    internal class UpdateInfo
    {
        public Version Version;
        public string PageUrl, Notes;
        /// <summary>The program on its own (ReadyLauncher.exe), and the installer (ReadyLauncher-2.6.0-Setup.exe).</summary>
        public ReleaseFile Exe, Setup;
        public string VersionText { get { return Updates.Text(Version); } }
    }

    /// <summary>
    /// Checking GitHub for a newer Ready Launcher, downloading it, and putting it in, without an administrator. A copy the
    /// installer put in its folder runs the release's installer (with nothing shown, or its progress after a click), so
    /// Windows' list of apps shows the new version too; the installer starts the launcher again. A portable or other
    /// stand-alone copy swaps the release's ReadyLauncher.exe in for the running one (Windows allows renaming a running
    /// program, not overwriting it).
    /// </summary>
    internal static class Updates
    {
        public const string ProjectUrl = "https://github.com/seenixh/ReadyLauncher";
        public const string ReleasesUrl = ProjectUrl + "/releases";
        public const string IssuesUrl = ProjectUrl + "/issues";
        const string LatestApi = "https://api.github.com/repos/seenixh/ReadyLauncher/releases/latest";
        const string ExeName = "ReadyLauncher";

        /// <summary>Test copies with READYLAUNCHER_TEST_QUICK=1: checks, downloads and quiet moments in seconds, not hours.</summary>
        public static bool Quick { get { return Program.TestMode && Environment.GetEnvironmentVariable("READYLAUNCHER_TEST_QUICK") == "1"; } }

        /// <summary>This copy's version (a test copy can pretend to be older with READYLAUNCHER_FAKE_VERSION).</summary>
        public static Version Current
        {
            get
            {
                Version v;
                string fake = Program.TestMode ? Environment.GetEnvironmentVariable("READYLAUNCHER_FAKE_VERSION") : null;
                if (!string.IsNullOrEmpty(fake) && Version.TryParse(fake, out v)) return Normalize(v);
                return Normalize(Assembly.GetExecutingAssembly().GetName().Version);
            }
        }

        public static string CurrentText { get { return Text(Current); } }

        /// <summary>"1.7" or "1.7.2".</summary>
        public static string Text(Version v)
        {
            return v.Build > 0 ? v.ToString(3) : v.ToString(2);
        }

        static Version Normalize(Version v)
        {
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        /// <summary>"v1.7.0", "1.7" or "Ready Launcher 1.7" -> 1.7.0; null if there's no version in it.</summary>
        public static Version Parse(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return null;
            int start = 0;
            while (start < tag.Length && !char.IsDigit(tag[start])) start++;
            int end = start;
            while (end < tag.Length && (char.IsDigit(tag[end]) || tag[end] == '.')) end++;
            string s = tag.Substring(start, end - start).Trim('.');
            if (s.IndexOf('.') < 0) s += ".0";
            Version v;
            return Version.TryParse(s, out v) ? Normalize(v) : null;
        }

        static HttpWebRequest Request(string url)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (Exception) { }
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = ExeName + "/" + CurrentText;
            req.Timeout = 20000;
            req.ReadWriteTimeout = 20000;
            return req;
        }

        /// <summary>Ask GitHub for the newest release. Throws with a readable message if it can't be reached.</summary>
        public static UpdateInfo Latest()
        {
            string url = LatestApi;
            if (Program.TestMode && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("READYLAUNCHER_UPDATE_URL")))
                url = Environment.GetEnvironmentVariable("READYLAUNCHER_UPDATE_URL");
            string json;
            try
            {
                var req = Request(url);
                req.Accept = "application/vnd.github+json";
                using (var resp = req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream()))
                    json = r.ReadToEnd();
            }
            catch (WebException ex)
            {
                throw new Exception(Explain(ex, "No releases were found on GitHub."), ex);
            }
            var o = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (o == null) throw new Exception("GitHub's answer couldn't be read.");
            string tag = Get(o, "tag_name");
            var v = Parse(tag);
            if (v == null) throw new Exception("The newest release's version (\"" + tag + "\") couldn't be read.");
            var info = new UpdateInfo { Version = v, PageUrl = Get(o, "html_url") ?? ReleasesUrl + "/latest", Notes = Get(o, "body") ?? "" };
            object assets;
            if (o.TryGetValue("assets", out assets) && assets is object[])
            {
                foreach (var a in (object[])assets)
                {
                    var d = a as Dictionary<string, object>;
                    if (d == null) continue;
                    string name = Get(d, "name") ?? "", link = Get(d, "browser_download_url"), digest = Get(d, "digest");
                    if (link == null) continue;
                    object size;
                    var file = new ReleaseFile
                    {
                        Url = link,
                        Size = d.TryGetValue("size", out size) && size != null ? Convert.ToInt64(size) : 0,
                        Sha256 = digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest.Substring(7) : null
                    };
                    if (name.Equals(ExeName + ".exe", StringComparison.OrdinalIgnoreCase)) info.Exe = file;
                    else if (name.Equals(SetupName(v), StringComparison.OrdinalIgnoreCase)) info.Setup = file;
                }
            }
            return info;
        }

        /// <summary>The installer's name in a release, as release.ps1 makes it (always three numbers: ReadyLauncher-2.6.0-Setup.exe).</summary>
        static string SetupName(Version v)
        {
            return ExeName + "-" + v.ToString(3) + "-Setup.exe";
        }

        static string Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) ? v as string : null;
        }

        static string Explain(WebException ex, string notFound)
        {
            var http = ex.Response as HttpWebResponse;
            if (http != null)
            {
                if (http.StatusCode == HttpStatusCode.NotFound) return notFound;
                if ((int)http.StatusCode == 403 || (int)http.StatusCode == 429)
                    return "GitHub is limiting how often this network can check. Try again in an hour.";
                return "GitHub answered with an error (" + (int)http.StatusCode + " " + http.StatusDescription + ").";
            }
            switch (ex.Status)
            {
                case WebExceptionStatus.NameResolutionFailure:
                case WebExceptionStatus.ConnectFailure:
                case WebExceptionStatus.Timeout:
                    return "GitHub couldn't be reached. Check your internet connection.";
                default:
                    return ex.Message;
            }
        }

        // ---------- which copy this is ----------

        static string ExePath { get { return Assembly.GetExecutingAssembly().Location; } }

        static readonly bool installed = IsInstalled();

        /// <summary>
        /// True for a copy the installer put in its folder (its uninstaller is beside it): it updates with the release's
        /// installer. False for a portable or other stand-alone copy, which swaps in the release's program.
        /// </summary>
        public static bool Installed { get { return installed; } }

        static bool IsInstalled()
        {
            try
            {
                string dir = Path.GetDirectoryName(ExePath);
                return Directory.EnumerateFiles(dir, "unins???.exe").Any() && Directory.EnumerateFiles(dir, "unins???.dat").Any();
            }
            catch (Exception) { return false; }
        }

        /// <summary>What this copy updates with: the installer for an installed copy (the program, if the release has no installer).</summary>
        public static ReleaseFile FileFor(UpdateInfo u)
        {
            return Installed && u.Setup != null ? u.Setup : u.Exe;
        }

        /// <summary>True for a downloaded installer (rather than the program on its own).</summary>
        public static bool IsInstaller(string file)
        {
            return file.EndsWith("-Setup.exe", StringComparison.OrdinalIgnoreCase);
        }

        // ---------- downloading ----------

        /// <summary>Where updates are downloaded to, and the installer writes its log (a test copy has a folder of its own).</summary>
        public static string Folder { get { return Path.Combine(Path.GetTempPath(), ExeName + "-update" + (Program.TestMode ? "-test" : "")); } }

        /// <summary>The log an installer writes when an update runs it.</summary>
        public static string LogFor(string setup)
        {
            return Path.ChangeExtension(setup, ".log");
        }

        /// <summary>
        /// Download what this copy updates with (see <see cref="FileFor"/>) to a temporary folder and make sure it's whole,
        /// untampered and really a newer Ready Launcher. Returns the file's path. <paramref name="progress"/> gets 0-100
        /// (from a background thread); <paramref name="canceled"/>, asked as it goes, stops it.
        /// </summary>
        public static string Download(UpdateInfo u, Action<int> progress, Func<bool> canceled)
        {
            var rf = FileFor(u);
            if (rf == null) throw new Exception("This release has nothing to update with. Use its release page instead.");
            Directory.CreateDirectory(Folder);
            bool setup = rf == u.Setup;
            string file = Path.Combine(Folder, setup ? SetupName(u.Version) : ExeName + "-" + u.VersionText + ".exe");
            // Downloaded under a name of its own first, so two downloads at once (one by itself, one by a click) can't mix.
            string part = file + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part";
            try
            {
                var req = Request(rf.Url);
                req.Timeout = req.ReadWriteTimeout = 60000;
                using (var resp = req.GetResponse())
                using (var input = resp.GetResponseStream())
                using (var output = File.Create(part))
                {
                    long total = resp.ContentLength > 0 ? resp.ContentLength : rf.Size, done = 0;
                    var buffer = new byte[65536];
                    int n, last = -1;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (canceled != null && canceled()) throw new OperationCanceledException("The download was canceled.");
                        output.Write(buffer, 0, n);
                        done += n;
                        int pct = total > 0 ? (int)(done * 100 / total) : 0;
                        if (pct != last && progress != null) { last = pct; progress(pct); }
                    }
                }
                Verify(part, rf, setup);
                try
                {
                    if (File.Exists(file)) File.Delete(file);
                    File.Move(part, file);
                }
                catch (Exception)
                {
                    // The other download got there first: it's the same release, checked the same way.
                    TryDelete(part);
                    if (!File.Exists(file)) throw;
                }
                return file;
            }
            catch (WebException ex)
            {
                TryDelete(part);
                throw new Exception(Explain(ex, "The release's file wasn't found on GitHub."), ex);
            }
            catch (Exception)
            {
                TryDelete(part);
                throw;
            }
        }

        /// <summary>Only a complete, untampered, newer Ready Launcher (or its installer) gets put in.</summary>
        static void Verify(string file, ReleaseFile rf, bool setup)
        {
            if (rf.Size > 0 && new FileInfo(file).Length != rf.Size) throw new Exception("The download is incomplete. Try again.");
            if (rf.Sha256 != null)
            {
                string hash;
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(file))
                    hash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
                if (!hash.Equals(rf.Sha256, StringComparison.OrdinalIgnoreCase)) throw new Exception("The download doesn't match GitHub's checksum, so it wasn't used.");
            }
            Version v;
            if (setup)
            {
                // (An installer's version strings are padded with spaces.)
                var fvi = FileVersionInfo.GetVersionInfo(file);
                if (!string.Equals((fvi.ProductName ?? "").Trim(), Program.AppName, StringComparison.Ordinal))
                    throw new Exception("The downloaded file isn't " + Program.AppName + "'s installer.");
                v = new Version(fvi.FileMajorPart, fvi.FileMinorPart, fvi.FileBuildPart);
            }
            else
            {
                AssemblyName name;
                try { name = AssemblyName.GetAssemblyName(file); }
                catch (Exception) { name = null; }
                if (name == null || !string.Equals(name.Name, ExeName, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("The downloaded file isn't " + Program.AppName + ".");
                v = Normalize(name.Version);
            }
            if (v <= Current) throw new Exception("The downloaded file is version " + Text(v) + ", which isn't newer than this one.");
        }

        // ---------- installing with the installer ----------

        /// <summary>
        /// Start a downloaded, checked installer for this copy's folder and return its process ID. <paramref name="mode"/>
        /// says how it was asked for: "auto" (nothing shown; the launcher comes back, out of sight), "click" (its progress
        /// shown; the launcher comes back) or "exit" (nothing shown, as the launcher closes; it isn't started again). The
        /// installer waits for this process to end before it puts anything in, so the caller exits right after.
        /// </summary>
        public static int RunInstaller(string setup, string mode)
        {
            string dir = Path.GetDirectoryName(ExePath);
            string quiet = mode == "click" ? "/SILENT" : "/VERYSILENT";
            // (The launcher is gone by the time it installs, so it closes no other program that happens to have the file open.)
            string args = quiet + " /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /NOCLOSEAPPLICATIONS /SP- /DIR=\"" + dir + "\" /LOG=\"" + LogFor(setup) + "\" "
                        + "/UPDATE=" + mode + " /UPDATEPID=" + Process.GetCurrentProcess().Id;
            using (var p = Process.Start(new ProcessStartInfo(setup, args) { UseShellExecute = false }))
            {
                if (p == null) throw new Exception("Windows didn't start it");
                return p.Id;
            }
        }

        /// <summary>True while the installer an update started (by its process ID) is still at work.</summary>
        public static bool InstallerRunning(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                using (var p = Process.GetProcessById(pid))
                    return !p.HasExited && p.ProcessName.EndsWith("-Setup", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// Remove downloads that aren't needed any more (this version or older, and any left unfinished) and the installer
        /// logs of earlier updates; the log of the update that brought this version stays, and so does one for a newer
        /// version that didn't go in.
        /// </summary>
        public static void CleanUpDownloads()
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                foreach (var f in Directory.EnumerateFiles(Folder, ExeName + "-*"))
                {
                    var v = Parse(Path.GetFileName(f));
                    string ext = Path.GetExtension(f);
                    if (ext.Equals(".part", StringComparison.OrdinalIgnoreCase) ||
                        (v != null && ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) && v <= Current) ||
                        (v != null && ext.Equals(".log", StringComparison.OrdinalIgnoreCase) && v < Current)) TryDelete(f);
                }
            }
            catch (Exception) { }
        }

        // ---------- swapping the program itself (portable and other stand-alone copies) ----------

        /// <summary>The copy that was replaced by an update (removed the next time the launcher starts).</summary>
        public static string OldCopy { get { return ExePath + ".old"; } }

        /// <summary>
        /// Put <paramref name="downloaded"/> in place of the running ReadyLauncher.exe (Windows allows renaming a running
        /// program, not overwriting it). Returns null on success, or what went wrong (with everything put back).
        /// </summary>
        public static string Install(string downloaded)
        {
            string exe = ExePath, old = OldCopy;
            try
            {
                if (File.Exists(old)) { File.SetAttributes(old, FileAttributes.Normal); File.Delete(old); }
                File.Move(exe, old);
            }
            catch (Exception ex)
            {
                return "The update couldn't be installed, because " + Path.GetFileName(exe) + " can't be replaced in its folder (" + ex.Message
                     + "). You can download it from the project page instead.";
            }
            try { File.Copy(downloaded, exe); }
            catch (Exception ex)
            {
                try { File.Move(old, exe); } catch (Exception) { }
                return "The update couldn't be installed (" + ex.Message + ").";
            }
            try { File.SetAttributes(old, FileAttributes.Hidden); } catch (Exception) { }
            TryDelete(downloaded);
            return null;
        }

        /// <summary>Undo <see cref="Install"/> (the new copy couldn't be started).</summary>
        public static void Restore()
        {
            string exe = ExePath, old = OldCopy;
            try
            {
                if (!File.Exists(old)) return;
                if (File.Exists(exe)) File.Delete(exe);
                File.Move(old, exe);
                File.SetAttributes(exe, FileAttributes.Normal);
            }
            catch (Exception) { }
        }

        /// <summary>Remove the copy an update replaced. Returns false while it's still in use (the old copy is closing).</summary>
        public static bool CleanUp()
        {
            string old = OldCopy;
            if (!File.Exists(old)) return true;
            try
            {
                File.SetAttributes(old, FileAttributes.Normal);
                File.Delete(old);
                return true;
            }
            catch (Exception) { return false; }
        }

        // ---------- the updates log ----------

        /// <summary>
        /// A line in updates.log beside the settings: what the updates did by themselves (checks that failed, downloads,
        /// installs), to look back on. Kept small.
        /// </summary>
        public static void Log(string message)
        {
            try
            {
                string file = Path.Combine(LauncherData.DataFolder, "updates.log");
                var fi = new FileInfo(file);
                if (fi.Exists && fi.Length > 64 * 1024) fi.Delete();
                File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)
                                         + "  " + message + Environment.NewLine);
            }
            catch (Exception) { }
        }

        static void TryDelete(string file)
        {
            try { File.Delete(file); } catch (Exception) { }
        }
    }
}
