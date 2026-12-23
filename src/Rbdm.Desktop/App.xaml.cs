using System.IO;
using System.IO.Pipes;
using System.Windows;
using Rbdm.Core;

namespace Rbdm.Desktop;

public partial class App : Application
{
    public static string CurrentVersion { get; } = typeof(App).Assembly.GetName().Version!.ToString(3);
    private Mutex? singleton;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--register"])
        {
            try
            {
                SettingsDialog.AdoptStartup();
                IntegrationDialog.RegisterHost();
                TorrentHandler.Adopt();
                Shutdown();
            }
            catch (Exception) { Shutdown(1); }
            return;
        }
        if (e.Args is ["--unregister"])
        {
            try { TorrentHandler.Unregister(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            Shutdown();
            return;
        }
        if (Updater.UpdateRunning())
        {
            // A troca de arquivos está em andamento: o atualizador reabre o RBDM ao terminar.
            if (e.Args.Length == 0)
                MessageBox.Show(Ui.T("O RB Download Manager está sendo atualizado. Aguarde: ele abre sozinho quando terminar."),
                    "RB Download Manager", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        TorrentSource? torrent = null;
        if (e.Args is [var link] && !link.StartsWith("--"))
            try { torrent = TorrentHandler.FromArgument(link); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        singleton = new Mutex(true, @"Local\" + BrowserWire.PipeName, out var first);
        if (!first)
        {
            if (e.Args is not ["--startup"]) await RestoreExistingAsync(torrent);
            Shutdown();
            return;
        }
        try
        {
            var configured = Environment.GetEnvironmentVariable("RBDM_DATA_DIR");
            var state = string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RBDM")
                : Path.GetFullPath(configured);
            UserSettings.Load(state);
            YouTubeSession.CleanLeftovers();
            AltClickWatcher.Start();
            SettingsDialog.AdoptStartup();
            TorrentHandler.Adopt();
            var queue = new DownloadQueue(state);
            System.Windows.Forms.WindowsFormsSynchronizationContext.AutoInstall = false;
            var dashboard = new Dashboard(queue, state);
            MainWindow = dashboard;
            dashboard.CreateTrayIcon();
            if (e.Args is not ["--background" or "--startup"]) MainWindow.Show();
            if (torrent is not null) dashboard.OpenTorrent(torrent);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Falha ao abrir a fila. " + ex.Message, "RB Download Manager",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static async Task RestoreExistingAsync(TorrentSource? torrent)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            using var client = new NamedPipeClientStream(".", BrowserWire.PipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(deadline.Token).ConfigureAwait(false);
            await BrowserWire.WriteAsync(client, torrent is null ? new BrowserCommand("show") :
                new BrowserCommand("torrent", torrent.Magnet, Torrent: torrent.Data), deadline.Token).ConfigureAwait(false);
            await BrowserWire.ReadAsync<BrowserReply>(client, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
        { /* The first instance may already be shutting down. */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        singleton?.Dispose();
        base.OnExit(e);
    }
}
