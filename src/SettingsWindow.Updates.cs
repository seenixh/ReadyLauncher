using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace ReadyLauncher
{
    /// <summary>
    /// The Updates section: the version you have and a check for a newer one; the newer release, when there is one, with what's
    /// new and a button to put it in; whether updates are looked for and put in by themselves; and the project's pages.
    /// </summary>
    internal partial class SettingsWindow
    {
        Button checkUpdates, installUpdate, skipUpdate;
        TextBlock updateStatus, updateTitle, updateHow, updateProblem;
        TextBox updateNotes;
        ProgressBar updateProgress;
        Border updateCard;
        CheckBox autoCheckUpdates, autoInstallUpdates;
        bool downloadingUpdate, cancelDownload;

        UIElement BuildUpdates(AppSettings s)
        {
            var g = Page();

            // ---- this version, and a check for a newer one
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(new TextBlock { Text = "Version " + Updates.CurrentText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
            checkUpdates = new Button { Content = "Check for updates", Padding = new Thickness(12, 2, 12, 2) };
            checkUpdates.Click += delegate { CheckForUpdatesNow(); };
            line.Children.Add(checkUpdates);
            var version = new StackPanel();
            version.Children.Add(line);
            updateStatus = Small(s.LastUpdateCheck == DateTime.MinValue ? "Not checked yet." : "Last checked " + When(s.LastUpdateCheck) + ".");
            version.Children.Add(updateStatus);
            // A portable copy says where it keeps everything (or why it can't).
            string where = LauncherData.PortableFolder != null ? "Portable copy: your icons, notes and settings are kept in " + LauncherData.PortableFolder + "."
                : LauncherData.PortableBlocked ? "This copy has " + LauncherData.PortableMarker + " beside it, but it can't write to its folder, so your icons, notes and settings are kept in "
                    + LauncherData.DataFolder + "." : null;
            if (where != null) version.Children.Add(new TextBlock { Text = where, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Opacity = 0.8 });
            AddRow(g, "Version", version);

            // ---- the newer release, when there is one
            updateTitle = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            updateNotes = new TextBox
            {
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxHeight = 200, Padding = new Thickness(4),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 0), ToolTip = "What's new in this version, from its release page"
            };
            updateProgress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4, BorderThickness = new Thickness(0), Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
            updateProgress.SetResourceReference(ForegroundProperty, "T.Accent");
            updateProgress.SetResourceReference(BackgroundProperty, "T.Track");
            updateProblem = Note("");
            updateProblem.Margin = new Thickness(0, 8, 0, 0);
            updateProblem.Visibility = Visibility.Collapsed;
            installUpdate = new Button { Content = "Download and install", Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 8, 0) };
            installUpdate.Click += delegate { InstallUpdateNow(); };
            var releasePage = new Button { Content = "Release page", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
            releasePage.Click += delegate { OpenWebPage(app.AvailableUpdate != null ? app.AvailableUpdate.PageUrl : Updates.ReleasesUrl + "/latest"); };
            skipUpdate = new Button { Content = "Skip this version", Padding = new Thickness(12, 3, 12, 3) };
            skipUpdate.Click += delegate { SkipUpdate(); };
            var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(installUpdate);
            buttons.Children.Add(releasePage);
            buttons.Children.Add(skipUpdate);
            updateHow = Small("");
            updateHow.Margin = new Thickness(0, 8, 0, 0);
            var card = new StackPanel();
            foreach (var e in new FrameworkElement[] { updateTitle, updateNotes, updateProgress, updateProblem, buttons, updateHow }) card.Children.Add(e);
            updateCard = new Border { Child = card, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(12, 10, 12, 12), Visibility = Visibility.Collapsed };
            updateCard.SetResourceReference(Border.BackgroundProperty, "T.Control");
            updateCard.SetResourceReference(Border.BorderBrushProperty, "T.Border");
            updateCard.Margin = new Thickness(0, 12, 0, 0);
            AddRow(g, "", updateCard);

            // ---- by themselves
            var auto = new StackPanel();
            autoCheckUpdates = new CheckBox { Content = "Check for updates automatically", IsChecked = s.CheckForUpdates };
            auto.Children.Add(autoCheckUpdates);
            auto.Children.Add(Small("About once a day, in the background. A check only asks GitHub for the newest release, like opening the releases page in a "
                                    + "browser: nothing about you or this PC is sent."));
            autoInstallUpdates = new CheckBox { Content = "Install updates by themselves", IsChecked = s.InstallUpdatesAutomatically, Margin = new Thickness(0, 10, 0, 0) };
            auto.Children.Add(autoInstallUpdates);
            auto.Children.Add(Small("A new version is downloaded, checked and put in with nothing shown, when the launcher is closed and the PC has been left "
                                    + "alone for a few minutes (it carries on in the notification area, as it was), or when you exit it. Off: a message from "
                                    + "the notification area says when there's a new version, and nothing is downloaded until you choose to. A skipped version "
                                    + "is never installed."));
            Action state = () => { autoInstallUpdates.IsEnabled = autoCheckUpdates.IsChecked == true; };
            autoCheckUpdates.Checked += delegate { state(); };
            autoCheckUpdates.Unchecked += delegate { state(); };
            state();
            AddSection(g, "Automatic updates", auto);

            // ---- the project
            var project = new StackPanel();
            project.Children.Add(LinkLine(Program.AppName + " on GitHub", "The source code, open for anyone to read and build.", Updates.ProjectUrl));
            project.Children.Add(LinkLine("All releases", "Every version, with installers and what changed.", Updates.ReleasesUrl));
            project.Children.Add(LinkLine("Report a problem or suggest an idea", "Opens GitHub Issues (a free GitHub account is needed to post).", Updates.IssuesUrl));
            AddSection(g, "Source code", project);

            ShowUpdate();
            Action found = () =>
            {
                if (closed) return;
                ShowUpdate();
                if (checkUpdates.IsEnabled) updateStatus.Text = "Last checked " + When(app.Data.Settings.LastUpdateCheck) + ".";
            };
            app.UpdateFound += found;
            Closed += delegate { app.UpdateFound -= found; cancelDownload = true; };
            // Not updated last time: find the release again, so it can be put in from here.
            if (app.AvailableUpdate == null && Updates.Parse(s.UpdateFailed) > Updates.Current)
                Dispatcher.BeginInvoke(new Action(CheckForUpdatesNow), System.Windows.Threading.DispatcherPriority.Loaded);
            return g;
        }

        static TextBlock Small(string text)
        {
            return new TextBlock { Text = text, FontSize = 11.5, Opacity = 0.7, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        }

        /// <summary>A link by name (its address shows when pointed at), with a line about it underneath.</summary>
        static StackPanel LinkLine(string name, string about, string url)
        {
            var link = new Hyperlink(new Run(name)) { NavigateUri = new Uri(url), ToolTip = url };
            link.RequestNavigate += (o, e) => { OpenWebPage(e.Uri.AbsoluteUri); e.Handled = true; };
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            panel.Children.Add(new TextBlock(link) { TextWrapping = TextWrapping.Wrap });
            var line = Small(about);
            line.Margin = new Thickness(0, 1, 0, 0);
            panel.Children.Add(line);
            return panel;
        }

        /// <summary>"today at 10:05", "yesterday at 10:05", or the date and time.</summary>
        static string When(DateTime t)
        {
            if (t.Date == DateTime.Today) return "today at " + t.ToString("t");
            if (t.Date == DateTime.Today.AddDays(-1)) return "yesterday at " + t.ToString("t");
            return t.ToString("f");
        }

        /// <summary>The newer release's card: shown while there is one, with how it would go in.</summary>
        void ShowUpdate()
        {
            var u = app.AvailableUpdate;
            var s = app.Data.Settings;
            if (u == null || u.Version <= Updates.Current) { updateCard.Visibility = Visibility.Collapsed; return; }
            updateTitle.Text = "Version " + u.VersionText + " is available";
            updateNotes.Text = PlainNotes(u.Notes);
            var f = Updates.FileFor(u);
            updateHow.Text = (f == null ? "This release has nothing to download from here: Release page opens it on GitHub."
                              : f == u.Setup ? "Downloads the new installer from GitHub, checks it and runs it (it shows its progress), then " + Program.AppName + " starts again."
                              : "Downloads the new ReadyLauncher.exe from GitHub, checks it, swaps it in and restarts.")
                           + " Your icons, notes and settings stay as they are."
                           + (u.VersionText == s.UpdateFailed ? " It couldn't be installed last time" + (s.InstallUpdatesAutomatically ? ", and tries again by itself a day later." : ".")
                              : app.UpdateWaiting ? " It's downloaded already, and goes in by itself the next time the launcher is closed and the PC is left alone "
                                                    + "for a few minutes, or when you exit " + Program.AppName + "." : "");
            installUpdate.Content = f == null ? "Open the release page" : "Download and install";
            skipUpdate.Visibility = u.VersionText == s.SkipVersion ? Visibility.Collapsed : Visibility.Visible;
            updateCard.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// A release's notes (written in Markdown for GitHub) as plain text: headings without their #, list items with a
        /// bullet, and no **bold**, `code` marks or link addresses.
        /// </summary>
        internal static string PlainNotes(string md)
        {
            if (string.IsNullOrWhiteSpace(md)) return "No notes came with this release.";
            var lines = md.Replace("\r\n", "\n").Split('\n').Select(l =>
            {
                string s = l.TrimEnd();
                string t = s.TrimStart();
                if (t.StartsWith("#")) s = t.TrimStart('#').Trim();
                else if (t.StartsWith("- ") || t.StartsWith("* ")) s = new string(' ', s.Length - t.Length) + "\u2022  " + t.Substring(2);
                s = s.Replace("**", "").Replace("__", "").Replace("`", "");
                return Regex.Replace(s, @"\[([^\]]+)\]\(([^)]+)\)", "$1");   // [text](address) -> text
            });
            return string.Join(Environment.NewLine, lines).Trim();
        }

        void SetUpdateProblem(string text)
        {
            updateProblem.Text = text ?? "";
            updateProblem.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        async void CheckForUpdatesNow()
        {
            if (!checkUpdates.IsEnabled) return;
            checkUpdates.IsEnabled = false;
            updateStatus.Text = "Asking GitHub...";
            try
            {
                var u = await app.CheckForUpdatesAsync(false);
                if (closed) return;
                updateStatus.Text = u.Version > Updates.Current ? "Version " + u.VersionText + " is available."
                                  : "This is the newest version (checked " + When(DateTime.Now) + ").";
                ShowUpdate();
            }
            catch (Exception ex)
            {
                if (!closed) updateStatus.Text = "Couldn't check for updates. " + ex.Message;
            }
            finally
            {
                if (!closed) checkUpdates.IsEnabled = !downloadingUpdate;
            }
        }

        void SkipUpdate()
        {
            var u = app.AvailableUpdate;
            if (u == null) return;
            app.Data.Settings.SkipVersion = u.VersionText;
            app.Save();
            skipUpdate.Visibility = Visibility.Collapsed;
            updateStatus.Text = "No more reminders about version " + u.VersionText + ". It stays here if you change your mind.";
        }

        /// <summary>
        /// Download and install: downloads the release (or uses the one already downloaded), checks it and puts it in; the
        /// launcher closes and the new version starts. While it downloads, the button cancels.
        /// </summary>
        async void InstallUpdateNow()
        {
            if (downloadingUpdate) { cancelDownload = true; return; }
            var u = app.AvailableUpdate;
            if (u == null) return;
            if (Updates.FileFor(u) == null) { OpenWebPage(u.PageUrl); return; }
            downloadingUpdate = true;
            cancelDownload = false;
            installUpdate.Content = "Cancel";
            checkUpdates.IsEnabled = false;
            updateProgress.Value = 0;
            updateProgress.Visibility = Visibility.Visible;
            SetUpdateProblem(null);
            bool restarting = false;
            try
            {
                string file = app.WaitingFileFor(u);
                if (file == null)
                    file = await Task.Run(() => Updates.Download(u,
                        pct => Dispatcher.BeginInvoke(new Action(() => { if (!closed) updateProgress.Value = pct; })),
                        () => cancelDownload));
                if (closed) return;
                updateProgress.Value = 100;
                installUpdate.Content = "Installing...";
                installUpdate.IsEnabled = false;
                string error = app.ApplyUpdate(file, false);   // on success the launcher closes and the new version starts
                if (error == null) { restarting = true; return; }
                Log.Warn("Updates: it couldn't go in: " + error);
                SetUpdateProblem(error);
            }
            catch (OperationCanceledException) { if (!closed) SetUpdateProblem("The download was canceled."); }
            catch (Exception ex) { Log.Warn("Updates: the download failed", ex); if (!closed) SetUpdateProblem(ex.Message); }
            finally
            {
                downloadingUpdate = false;
                if (!closed && !restarting)
                {
                    installUpdate.IsEnabled = checkUpdates.IsEnabled = true;
                    updateProgress.Visibility = Visibility.Collapsed;
                    ShowUpdate();
                }
            }
        }

        static void OpenWebPage(string url)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception) { }
        }
    }
}
