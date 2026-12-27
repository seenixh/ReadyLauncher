using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ReadyLauncher
{
    /// <summary>
    /// The Logs section: Save logs asks where to save them, and that's all it does (see <see cref="LogReport"/>). A line under
    /// the button says where they went.
    /// </summary>
    internal partial class SettingsWindow
    {
        TextBlock logsStatus;

        UIElement BuildLogs()
        {
            var g = Page();
            var save = new Button { Content = "Save logs...", Padding = new Thickness(12, 2, 12, 2), HorizontalAlignment = HorizontalAlignment.Left };
            save.Click += delegate { SaveLogs(); };
            logsStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
            AutomationProperties.SetLiveSetting(logsStatus, AutomationLiveSetting.Polite);
            var panel = new StackPanel();
            panel.Children.Add(save);
            panel.Children.Add(logsStatus);
            panel.Children.Add(Small("The launcher keeps a log of what it does and of any problems, such as errors and crashes. This saves it as one text file, where you "
                                     + "choose, with the versions of the launcher and Windows. Personal details such as names, addresses and folders are masked, and the "
                                     + "names of your icons, your notes and your texts are never in it."));
            AddRow(g, "Save to a file", panel);
            return g;
        }

        void SaveLogs()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save logs",
                FileName = LogReport.FileName,
                DefaultExt = ".txt",
                Filter = "Text file (*.txt)|*.txt",
                InitialDirectory = Documents,
                OverwritePrompt = true
            };
            if (dlg.ShowDialog(this) == true) SaveLogsTo(dlg.FileName);
        }

        internal void SaveLogsTo(string file)
        {
            try
            {
                LogReport.Save(file, app.Data);
                logsStatus.Text = "Saved to " + file;
            }
            catch (Exception ex)
            {
                Log.Warn("The logs couldn't be saved", ex);
                logsStatus.Text = "The logs couldn't be saved: " + ex.Message;
            }
            logsStatus.Visibility = Visibility.Visible;
            logsStatus.BringIntoView();
        }
    }
}
