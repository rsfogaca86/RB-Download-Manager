using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Rbdm.Desktop;

public partial class SettingsDialog : Window
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly string StartupCommand =
        $"\"{System.IO.Path.Combine(AppContext.BaseDirectory, "RBDM.exe")}\" --startup";
    private bool registered;
    private bool current;

    internal int SpeedIndex => Speed.SelectedIndex;

    public SettingsDialog(int speed)
    {
        InitializeComponent();
        Concurrent.ItemsSource = Enumerable.Range(1, 8);
        Connections.ItemsSource = Enumerable.Range(1, 16);
        StartHour.ItemsSource = EndHour.ItemsSource = Enumerable.Range(0, 24).Select(h => $"{h:00}:00").ToArray();
        Speed.ItemsSource = new[] { Ui.T("Sem limite"), "1 MiB/s", "2 MiB/s", "5 MiB/s", "10 MiB/s", "20 MiB/s", "50 MiB/s" };
        Speed.SelectedIndex = speed;
        Fill(UserSettings.Current);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            var value = key?.GetValue("RBDM") as string;
            registered = value is not null;
            current = string.Equals(value, StartupCommand, StringComparison.OrdinalIgnoreCase);
            StartWithWindows.IsChecked = registered;
        }
        catch (Exception ex)
        {
            StartWithWindows.IsEnabled = false;
            StartWithWindows.ToolTip = ex.Message;
        }
    }

    private void Fill(UserSettings options)
    {
        Locale.SelectedItem = Locale.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == options.Language);
        Remember.IsChecked = options.RememberWindow;
        Folder.Text = options.Folder.Length == 0 ? BrowserListener.DefaultFolder : options.Folder;
        Notify.IsChecked = options.Notify;
        Categorize.IsChecked = options.Categorize;
        Concurrent.SelectedItem = options.Concurrent;
        Connections.SelectedItem = options.Connections;
        Schedule.IsChecked = options.Schedule;
        StartHour.SelectedIndex = options.StartHour;
        EndHour.SelectedIndex = options.EndHour;
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { InitialDirectory = Folder.Text };
        if (dialog.ShowDialog(this) == true) Folder.Text = dialog.FolderName;
    }

    private void Reset(object sender, RoutedEventArgs e)
    {
        Fill(new UserSettings());
        StartWithWindows.IsChecked = false;
        Speed.SelectedIndex = 0;
        Error.Text = "";
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = Folder.Text.Trim();
            if (folder.Length == 0) throw new ArgumentException(Ui.T("Escolha uma pasta válida."));
            new UserSettings((string)((ComboBoxItem)Locale.SelectedItem).Tag,
                folder == BrowserListener.DefaultFolder ? "" : folder, (int)Concurrent.SelectedItem,
                (int)Connections.SelectedItem, Categorize.IsChecked == true, Notify.IsChecked == true,
                Schedule.IsChecked == true, StartHour.SelectedIndex, EndHour.SelectedIndex, Remember.IsChecked == true).Save();
            bool enable = StartWithWindows.IsChecked == true;
            // A moved or updated copy rewrites a stale entry instead of keeping the old path.
            if (StartWithWindows.IsEnabled && (enable ? !current : registered))
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (enable)
                {
                    var exe = System.IO.Path.Combine(AppContext.BaseDirectory, "RBDM.exe");
                    if (!System.IO.File.Exists(exe)) throw new System.IO.FileNotFoundException(exe);
                    key.SetValue("RBDM", StartupCommand, RegistryValueKind.String);
                }
                else key.DeleteValue("RBDM", false);
            }
            DialogResult = true;
        }
        catch (Exception ex) { Error.Text = ex.Message; }
    }
}
