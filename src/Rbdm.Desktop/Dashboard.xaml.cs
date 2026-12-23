using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Rbdm.Core;
using Forms = System.Windows.Forms;

namespace Rbdm.Desktop;

public partial class Dashboard : Window
{
    private readonly DownloadQueue queue;
    private readonly ObservableCollection<TransferRow> visible = [];
    private readonly Dictionary<Guid, TransferRow> rows = [];
    private readonly CancellationTokenSource listenerStop = new();
    private readonly Task listener;
    private readonly DispatcherTimer timer;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private string filter = "all";
    private string category = "any";
    private bool closing;
    private double lastPoint;
    private readonly Queue<double> history = new(Enumerable.Repeat(0d, 51));

    private readonly DispatcherTimer scheduleTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly WindowPreferences? preferences;

    public Dashboard(DownloadQueue queue, string? stateFolder = null)
    {
        this.queue = queue;
        InitializeComponent();
        if (stateFolder != null)
        {
            preferences = new WindowPreferences(this, stateFolder,
                () => (SpeedLimit.SelectedItem as ComboBoxItem)?.Tag as string, message => Notice.Text = message);
            if (preferences.Speed is { } limit &&
                SpeedLimit.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, limit)) is { } item)
                SpeedLimit.SelectedItem = item;
            SpeedLimit.SelectionChanged += (_, _) => preferences.Schedule();
        }
        VersionLabel.Text = $"{Ui.T("Versão")} {App.CurrentVersion}";
        CheckUpdatesButton.Content = Ui.T("Verificar atualizações");
        TransferList.ItemsSource = visible;
        try { BrowserListener.DownloadsFolder(); }
        catch (Exception ex) { Notice.Text = ex.Message; }
        ApplyQueueSettings();
        ApplyTorrentSettings();
        scheduleTimer.Tick += (_, _) => ApplyQueueSettings();
        scheduleTimer.Start();
        queue.Completed += NotifyCompletion;
        listener = Task.Run(() => BrowserListener.ListenAsync(queue,
            id => Dispatcher.InvokeAsync(() => OnBrowserRequest(id)),
            list => Dispatcher.InvokeAsync(() => OpenPlaylist(list, true)),
            torrent => Dispatcher.InvokeAsync(() => OpenTorrent(torrent)), listenerStop.Token));
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) => Refresh();
        InputBindings.Add(new System.Windows.Input.KeyBinding(
            new ActionCommand(() => AddDownload(this, new RoutedEventArgs())),
            System.Windows.Input.Key.N, System.Windows.Input.ModifierKeys.Control));
        InputBindings.Add(new System.Windows.Input.KeyBinding(
            new ActionCommand(() => ShowHelp(this, new RoutedEventArgs())),
            System.Windows.Input.Key.F1, System.Windows.Input.ModifierKeys.None));
        SetFilter(Navigation.Children[0], new RoutedEventArgs());
        SetCategory(Categories.Children[0], new RoutedEventArgs());
        timer.Start();
        if (stateFolder != null)
        {
            // Mantém a pasta fixa da extensão igual à desta versão (ela se recarrega sozinha no navegador).
            _ = KeepExtensionsCurrentAsync(listenerStop.Token);
            // Baixa as ferramentas de vídeo na primeira execução, sem pedir nada ao usuário.
            _ = Task.Delay(TimeSpan.FromSeconds(4)).ContinueWith(_ => VideoSupport.Start(), TaskScheduler.Default);
            updater = new Updater(stateFolder);
            updater.Found += ShowUpdate;
            updater.Ready += release =>
            {
                if (closing || updateCancel != null || updater.Available?.Version != release.Version) return;
                UpdateStatus.Text = Ui.T("Já baixada e conferida. Instala e reabre o RBDM em segundos.");
            };
            Closed += (_, _) => updater.Dispose();
            updater.Start();
        }
    }

    private readonly Updater? updater;
    private CancellationTokenSource? updateCancel;

    private async void CheckUpdates(object sender, RoutedEventArgs e) => await CheckUpdatesAsync();

    private async Task CheckUpdatesAsync()
    {
        if (updater is null) return;
        CheckUpdatesButton.IsEnabled = false;
        CheckUpdatesResult.Visibility = Visibility.Visible;
        CheckUpdatesResult.Text = Ui.T("Verificando…");
        try
        {
            var release = await updater.CheckNowAsync();
            if (release is null) CheckUpdatesResult.Text = Ui.T("Você já tem a versão mais recente.");
            else
            {
                CheckUpdatesResult.Visibility = Visibility.Collapsed;
                ShowUpdate(release, notify: false);
                updater.StartPrefetch(release);
            }
        }
        catch (Exception)
        {
            CheckUpdatesResult.Text = Ui.T("Não foi possível verificar agora. Confira a conexão com a internet.");
        }
        finally { CheckUpdatesButton.IsEnabled = true; }
    }

    private void ShowUpdate(AppRelease release) => ShowUpdate(release, notify: true);

    private void ShowUpdate(AppRelease release, bool notify)
    {
        if (closing) return;
        UpdateBanner.Visibility = Visibility.Visible;
        UpdateTitle.Text = $"{Ui.T("Nova versão disponível")} · v{release.Version.ToString(3)}";
        var automatic = AppUpdates.CanApply(release, Updater.PackageRoot);
        UpdateStatus.Text = Ui.T(!automatic ? "Abra a página da versão para baixar." :
            updater?.IsReady(release) == true ? "Já baixada e conferida. Instala e reabre o RBDM em segundos." :
            "Baixa, instala e reabre o RBDM.");
        UpdateButton.Content = Ui.T(automatic ? "Atualizar agora" : "Ver versão");
        UpdateButton.IsEnabled = true;
        if (notify) tray?.ShowBalloonTip(5000, Ui.T("Atualização do RBDM disponível"),
            $"v{release.Version.ToString(3)} · {Ui.T("Abra o RBDM e clique em Atualizar agora.")}", Forms.ToolTipIcon.Info);
    }

    private async void ApplyUpdate(object sender, RoutedEventArgs e)
    {
        if (updater?.Available is not { } release || closing) return;
        if (!AppUpdates.CanApply(release, Updater.PackageRoot))
        {
            Process.Start(new ProcessStartInfo(release.PageUrl) { UseShellExecute = true });
            return;
        }
        if (updateCancel != null) { updateCancel.Cancel(); return; }
        var active = queue.Snapshot().Count(t => t.State is TransferState.Running or TransferState.Pausing);
        if (active > 0 && MessageBox.Show(this,
                Ui.T("Os downloads em andamento serão pausados e poderão ser retomados após a atualização. Continuar?"),
                "RB Download Manager", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        updateCancel = new CancellationTokenSource();
        UpdateButton.Content = Ui.T("Cancelar");
        var progress = new Progress<double>(value =>
            UpdateStatus.Text = $"{Ui.T("Baixando atualização…")} {value:P0}");
        UpdateStatus.Text = Ui.T("Baixando atualização…");
        try
        {
            var installer = await updater.GetInstallerAsync(release, progress, updateCancel.Token);
            UpdateStatus.Text = Ui.T("Instalando… o RBDM será reaberto.");
            UpdateButton.IsEnabled = false;
            Process.Start(installer);
            await ExitAsync();
        }
        catch (OperationCanceledException)
        {
            UpdateStatus.Text = Ui.T("Atualização cancelada.");
            UpdateButton.Content = Ui.T("Atualizar agora");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 })
        {
            UpdateStatus.Text = Ui.T("A permissão de administrador foi negada.");
            UpdateButton.Content = Ui.T("Atualizar agora");
            UpdateButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = $"{Ui.T("Falha na atualização.")} {ex.Message}";
            UpdateButton.Content = Ui.T("Tentar novamente");
            UpdateButton.IsEnabled = true;
        }
        finally
        {
            updateCancel?.Dispose();
            updateCancel = null;
        }
    }

    private static void SetMetric(Button button, string label, int count)
    {
        button.Content = label;
        TextSearch.SetText(button, count.ToString());
        System.Windows.Automation.AutomationProperties.SetName(button, $"{label} {count}");
    }

    private bool checkingFiles;
    private TimeSpan filesChecked;

    /// <summary>Marca os concluídos cujo arquivo saiu da pasta. O disco é lido fora da interface: pode ser de rede.</summary>
    private async Task MarkMissingAsync()
    {
        checkingFiles = true;
        try
        {
            var done = rows.Values.Where(row => row.Entry is { State: TransferState.Completed, Output: not null })
                .Select(row => (Row: row, Path: row.Entry.Output!)).ToArray();
            var gone = await Task.Run(() => done.Where(item => TransferRow.FileGone(item.Path)).Select(item => item.Row).ToHashSet());
            foreach (var (row, path) in done)
                if (row.Entry.Output == path) row.Missing = gone.Contains(row);
        }
        finally
        {
            filesChecked = clock.Elapsed;
            checkingFiles = false;
        }
    }

    private void Refresh()
    {
        var snapshot = queue.Snapshot().Where(item => !item.Pending).ToArray();
        var ids = snapshot.Select(entry => entry.Id).ToHashSet();
        foreach (var id in rows.Keys.Where(id => !ids.Contains(id)).ToArray())
            rows.Remove(id);
        foreach (var entry in snapshot)
        {
            if (!rows.TryGetValue(entry.Id, out var row))
                rows[entry.Id] = row = new TransferRow(entry, clock.Elapsed.TotalSeconds);
            if (row.Entry != entry || row.Sources.Length == 0)
                row.Update(entry, clock.Elapsed.TotalSeconds);
            if (entry is { State: TransferState.Running, Request.Torrent: { } torrent } && row.HasMedia is null)
                row.HasMedia = queue.Torrents.Known(torrent.Hash)?.Files.Any(file => file.IsMedia && (torrent.Files is null || torrent.Files.Contains(file.Index)));
        }
        if (!checkingFiles && (filesChecked == default || clock.Elapsed - filesChecked > TimeSpan.FromSeconds(2)))
            _ = MarkMissingAsync();
        SetMetric(ActiveMetric, Ui.T("Em andamento"), snapshot.Count(entry => IsTransferring(entry.State)));
        SetMetric(DoneMetric, Ui.T("Concluídos"), snapshot.Count(entry => entry.State == TransferState.Completed));
        SetMetric(PausedMetric, Ui.T("Pausados"), snapshot.Count(entry => entry.State == TransferState.Paused));
        SetMetric(ErrorMetric, Ui.T("Falhas"), snapshot.Count(entry => entry.State == TransferState.Failed));
        PauseGroup.IsEnabled = snapshot.Any(entry => entry.State is TransferState.Queued or TransferState.Running);
        ResumeGroup.IsEnabled = snapshot.Any(entry => entry.State == TransferState.Paused);
        ClearAll.IsEnabled = snapshot.Any(entry => !entry.Pending);
        SpeedMetric.Text = TransferRow.Bytes(rows.Values.Sum(row => row.BytesPerSecond)) + "/s";

        var search = Search.Text.Trim();
        // Ordem de chegada: o download mais novo fica sempre embaixo.
        var target = snapshot.Select(entry => rows[entry.Id]).Where(row =>
            FilterMatches(row.Entry.State) && (category == "any" || (row.IsTorrent ? "torrent" : CategoryOf(row.Title)) == category) && (row.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                                               row.Origin.Contains(search, StringComparison.CurrentCultureIgnoreCase))).ToArray();
        var shown = target.ToHashSet();
        var before = visible.ToHashSet();
        for (var i = visible.Count - 1; i >= 0; i--)
            if (!shown.Contains(visible[i]))
                visible.RemoveAt(i);
        for (var i = 0; i < target.Length; i++)
        {
            if (i < visible.Count && visible[i] == target[i]) continue;
            var at = visible.IndexOf(target[i]);
            if (at >= 0) visible.Move(at, i);
            else visible.Insert(i, target[i]);
        }
        // Chegou download novo no fim da lista: rola até ele.
        if (before.Count > 0 && target.Length > 0 && !before.Contains(target[^1]))
            TransferList.ScrollIntoView(target[^1]);

        Empty.Visibility = target.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = rows.Count == 0 ? Ui.T("Nenhum download na fila") : Ui.T("Nenhuma transferência nesta seleção");
        EmptyNote.Text = rows.Count == 0 ? Ui.T("Adicione um link para iniciar uma transferência.") : "";
        CountLabel.Text = target.Length == 1 ? Ui.T("1 item") : $"{target.Length} {Ui.T("itens")}";
        if (queue.StorageError is { } problem)
            Notice.Text = "Falha de armazenamento. " + problem;
        if (listener.IsFaulted && !closing)
            Notice.Text = "A integração com o navegador não pôde ser iniciada. " + listener.Exception!.GetBaseException().Message;
        if (clock.Elapsed.TotalSeconds - lastPoint >= 0.55)
        {
            lastPoint = clock.Elapsed.TotalSeconds;
            history.Dequeue();
            history.Enqueue(rows.Values.Sum(row => row.BytesPerSecond));
            var peak = Math.Max(1, history.Max());
            Trend.Visibility = history.Any(rate => rate > 0) ? Visibility.Visible : Visibility.Hidden;
            Trend.Points = new PointCollection(history.Select((rate, i) => new Point(i * 3, 32 - 30 * rate / peak)));
        }
    }

    private static bool IsTransferring(TransferState state) =>
        state is TransferState.Running or TransferState.Queued or TransferState.Pausing;

    private bool FilterMatches(TransferState state) => filter switch
    {
        "active" => IsTransferring(state),
        "paused" => state == TransferState.Paused,
        "failed" => state == TransferState.Failed,
        "completed" => state == TransferState.Completed,
        _ => true
    };

    private void SetFilter(object sender, RoutedEventArgs e)
    {
        var selected = (Button)sender;
        filter = (string)selected.Tag;

        foreach (Button button in Navigation.Children)
        {
            button.FontWeight = button == selected ? FontWeights.SemiBold : FontWeights.Normal;
            button.Background = button == selected ? (Brush)FindResource("Mint") : Brushes.Transparent;
            button.Foreground = (Brush)FindResource(button == selected ? "Accent" : "Ink");
        }
        Refresh();
    }

    private static string CategoryOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".iso" or ".img" or ".vhd" or ".vhdx" or ".dmg" => "disk",
        ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".xz" or ".bz2" => "archive",
        ".exe" or ".msi" or ".msix" or ".apk" or ".appx" => "app",
        ".pdf" => "pdf",
        ".mp3" or ".m4a" or ".aac" or ".flac" or ".wav" or ".ogg" or ".oga" or ".opus" or ".wma" or ".aiff" or ".aif" or ".alac" or ".mid" or ".midi" or ".amr" => "music",
        ".mp4" or ".mkv" or ".mov" or ".webm" or ".avi" or ".wmv" or ".m4v" or
            ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" => "media",
        ".doc" or ".docx" or ".xlsx" or ".pptx" or ".txt" or ".csv" or ".epub" => "document",
        _ => "other"
    };

    private void SetCategory(object sender, RoutedEventArgs e)
    {
        var selected = (Button)sender;
        category = (string)selected.Tag;
        foreach (Button button in Categories.Children)
        {
            button.FontWeight = button == selected ? FontWeights.SemiBold : FontWeights.Normal;
            button.Background = button == selected ? (Brush)FindResource("Mint") : Brushes.Transparent;
            button.Foreground = (Brush)FindResource(button == selected ? "Accent" : "Ink");
        }
        Refresh();
    }

    private void PauseGroupClick(object sender, RoutedEventArgs e) => RunAction(queue.PauseAll);
    private void ResumeGroupClick(object sender, RoutedEventArgs e) => RunAction(queue.ResumeAll);

    private async void ClearAllClick(object sender, RoutedEventArgs e)
    {
        var items = queue.Snapshot().Where(item => !item.Pending).ToArray();
        if (items.Length == 0) return;
        if (new ClearDialog(items) { Owner = this }.ShowDialog() != true) return;
        ClearAll.IsEnabled = false;
        try
        {
            await queue.ClearAsync();
            Notice.Text = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { Notice.Text = ex.Message; }
        finally { Refresh(); }
    }

    private void LimitChanged(object sender, SelectionChangedEventArgs e)
    {
        if (((ComboBox)sender).SelectedItem is ComboBoxItem { Tag: string value })
            queue.SetLimit(long.Parse(value) * 1024 * 1024);
    }

    private void OpenDownloads(object sender, RoutedEventArgs e) => RunAction(() =>
    {
        var path = BrowserListener.DownloadsFolder();
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    });

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized && timer is not null)
            Refresh();
    }

    private async void AddDownload(object sender, RoutedEventArgs e) => await AddDownloadAsync(TorrentInClipboard());

    /// <summary>Link magnet ou de .torrent recém-copiado: já vem preenchido em Novo download.</summary>
    private static string TorrentInClipboard()
    {
        try
        {
            var text = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
            return TorrentLinks.IsMagnet(text) || TorrentLinks.IsTorrentUrl(text) ? text : "";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or OutOfMemoryException) { return ""; }
    }

    private async Task AddDownloadAsync(string links)
    {
        var dialog = new NewDownload(links) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;
        if (dialog.Playlist is { } list)
        {
            OpenPlaylist(list, false);
            return;
        }
        if (dialog.Torrent is { } torrent)
        {
            OpenTorrent(TorrentSource.FromLink(torrent), front: false);
            return;
        }
        try
        {
            var request = dialog.Request!;
            Guid id = default;
            if (dialog.Links.Length > 1)
            {
                var magnets = dialog.Links.Where(TorrentLinks.IsMagnet).ToArray();
                foreach (var magnet in magnets)
                    id = queue.AddTorrent(magnet, dialog.AutoFolder ? DownloadFolders.ForTorrent(request.Folder) : request.Folder);
                var files = dialog.Links.Except(magnets).ToArray();
                if (files.Length > 0) id = queue.AddBatch(files, request.Folder, request.Connections, dialog.AutoFolder)[^1];
            }
            else id = await queue.AddAsync(request);
            SelectDownload(id);
            Notice.Text = "";
        }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }

    private void PrimaryAction(object sender, RoutedEventArgs e) => Act(sender, entry =>
    {
        if (entry.State is TransferState.Running or TransferState.Queued)
        {
            queue.Pause(entry.Id);
            return;
        }
        if (entry.State != TransferState.Completed)
        {
            queue.Resume(entry.Id);
            return;
        }
        if (!Path.Exists(entry.Output))
            throw new IOException("O arquivo foi movido ou removido.");
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{entry.Output}\"") { UseShellExecute = true });
    });

    private async void Remove(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TransferRow row }) return;
        var dialog = new RemoveDialog(row.Entry) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try
        {
            // Enquanto compartilha, o motor mantém os arquivos abertos.
            if (row.Entry.Seeding) await queue.StopSeedingAsync(row.Entry.Id);
            RunAction(() => queue.Remove(row.Entry.Id, dialog.DeleteFile ? Recycle : null));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { Notice.Text = ex.Message; }
    }

    private async void CopyMagnet(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TransferRow row }) return;
        try
        {
            Clipboard.SetDataObject(queue.ShareLink(row.Entry.Id), true);
            Notice.Text = "";
            row.Copied = true;
            await Task.Delay(1800);
            row.Copied = false;
        }
        catch (InvalidOperationException ex) { Notice.Text = Ui.T(ex.Message); }
        catch (System.Runtime.InteropServices.ExternalException) { Notice.Text = Ui.T("Outro programa está usando a área de transferência. Tente de novo."); }
    }

    private async void WatchTorrent(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TransferRow row } button) return;
        button.IsEnabled = false;
        try
        {
            var url = await Task.Run(() => queue.WatchAsync(row.Entry.Id, listenerStop.Token));
            MediaPlayer.Open(url);
            Notice.Text = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception) { Notice.Text = Ui.T(ex.Message); }
        finally { button.IsEnabled = true; }
    }

    private async void StopSeeding(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TransferRow row }) return;
        try { await queue.StopSeedingAsync(row.Entry.Id); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { Notice.Text = ex.Message; }
        Refresh();
    }

    private void DragOverWindow(object sender, DragEventArgs e)
    {
        e.Effects = Dropped(e.Data).Length > 0 ? DragDropEffects.Copy | DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Arquivos .torrent ou links soltos na janela.</summary>
    private async void DropOnWindow(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var items = Dropped(e.Data);
        foreach (var item in items.Where(item => TorrentLinks.IsMagnet(item) || TorrentLinks.IsTorrentName(item)))
            try
            {
                if (TorrentLinks.IsTorrentUrl(item)) OpenTorrent(TorrentSource.FromLink(item), front: false);
                else if (TorrentHandler.FromArgument(item) is { } torrent) OpenTorrent(torrent, front: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notice.Text = ex.Message; }
        var links = items.Where(item => item.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !TorrentLinks.IsTorrentUrl(item)).ToArray();
        if (links.Length > 0) await AddDownloadAsync(string.Join(Environment.NewLine, links));
    }

    private static string[] Dropped(IDataObject data)
    {
        if (data.GetData(DataFormats.FileDrop) is string[] files) return files.Where(TorrentLinks.IsTorrentName).ToArray();
        return data.GetData(DataFormats.UnicodeText) is string text
            ? text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(line => TorrentLinks.IsMagnet(line) || Uri.TryCreate(line, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https").Distinct().ToArray()
            : [];
    }

    private async void CancelTransfer(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TransferRow row }) return;
        // Continua baixando enquanto a pergunta está aberta: desistir de cancelar não custa nada.
        if (new RemoveDialog(row.Entry, cancel: true) { Owner = this }.ShowDialog() != true) return;
        try
        {
            var canceled = await queue.CancelAsync(row.Entry.Id);
            Notice.Text = canceled ? "" : Ui.T("O download terminou antes de ser cancelado.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { Notice.Text = ex.Message; }
        Refresh();
    }

    private void Act(object sender, Action<Transfer> action)
    {
        if (sender is not FrameworkElement { DataContext: TransferRow row })
            return;
        RunAction(() => action(row.Entry));
    }

    private static void Recycle(string path)
    {
        if (Directory.Exists(path))
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
                Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
            return;
        }
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
            Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
    }

    private void RunAction(Action action)
    {
        try { action(); Notice.Text = ""; Refresh(); }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }

    private void ApplyQueueSettings()
    {
        var options = UserSettings.Current;
        queue.Configure(options.Concurrent, options.AllowStart);
    }

    private void ApplyTorrentSettings()
    {
        var options = UserSettings.Current;
        try { queue.ConfigureTorrents(options.SeedRatio, options.UploadLimit * 1024L * 1024); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notice.Text = ex.Message; }
    }

    private void NotifyCompletion(string name)
    {
        if (!UserSettings.Current.Notify || closing) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!closing) tray?.ShowBalloonTip(3500, Ui.T("Download concluído"), name, Forms.ToolTipIcon.Info);
        });
    }

    private void ShowSettings(object sender, RoutedEventArgs e)
    {
        var settings = new SettingsDialog(SpeedLimit.SelectedIndex) { Owner = this };
        if (settings.ShowDialog() != true) return;
        SpeedLimit.SelectedIndex = settings.SpeedIndex;
        preferences?.Save();
        ApplyQueueSettings();
        ApplyTorrentSettings();
        VersionLabel.Text = $"{Ui.T("Versão")} {App.CurrentVersion}";
        CheckUpdatesButton.Content = Ui.T("Verificar atualizações");
        if (tray?.ContextMenuStrip is { } menu)
        {
            menu.Items[0].Text = Ui.T("Abrir");
            menu.Items[1].Text = Ui.T("Verificar atualizações");
            menu.Items[2].Text = Ui.T("Sair");
        }
        foreach (var row in rows.Values) row.Update(row.Entry, clock.Elapsed.TotalSeconds);
        Refresh();
    }

    /// <summary>
    /// Sincroniza a pasta fixa da extensão e tenta de novo enquanto algum arquivo estiver em uso. Depois confere
    /// se os navegadores usam a versão desta instalação e, se não, avisa uma vez pela bandeja.
    /// </summary>
    private async Task KeepExtensionsCurrentAsync(CancellationToken stop)
    {
        try
        {
            for (var attempt = 0; attempt < 30; attempt++)
            {
                var failures = await Task.Run(() =>
                {
                    try
                    {
                        IntegrationDialog.RepairBridge();
                        return BrowserSetup.SyncExtensions();
                    }
                    catch (Exception ex) { return (IReadOnlyList<string>)[ex.Message]; }
                }, stop);
                if (failures.Count == 0) break;
                await Task.Delay(TimeSpan.FromMinutes(attempt < 5 ? 0.5 : 2), stop);
            }
            // A versão nova entra sozinha em até um minuto (no Firefox, pelo próprio navegador). Só avisa o que
            // depende do usuário.
            await Task.Delay(TimeSpan.FromMinutes(15), stop);
            var stale = await Task.Run(() =>
            {
                try
                {
                    var chromium = BrowserSetup.ChromiumId();
                    var gecko = BrowserSetup.GeckoId();
                    // Sem contato não é prova de problema: o navegador pode estar fechado.
                    return BrowserSetup.Detect().Where(t => BrowserSetup.Inspect(t, chromium, gecko).State is
                        ExtensionState.OtherFolder or ExtensionState.DeveloperModeOff).Select(t => t.Name).ToList();
                }
                catch (Exception) { return []; }
            }, stop);
            if (stale.Count > 0 && !closing)
                tray?.ShowBalloonTip(8000, Ui.T("Extensão do navegador desatualizada"),
                    string.Format(Ui.T("{0}: abra Navegadores no RBDM para corrigir."), string.Join(", ", stale)),
                    Forms.ToolTipIcon.Info);
        }
        catch (OperationCanceledException) { }
    }

    private void ShowHelp(object sender, RoutedEventArgs e) => new HelpDialog { Owner = this }.ShowDialog();

    private void ShowIntegration(object sender, RoutedEventArgs e)
    {
        new IntegrationDialog { Owner = this }.ShowDialog();
    }

    private Forms.NotifyIcon? tray;
    private bool trayHintShown;

    internal void CreateTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(Ui.T("Abrir"), null, (_, _) => RestoreWindow());
        menu.Items.Add(Ui.T("Verificar atualizações"), null, async (_, _) =>
        {
            RestoreWindow();
            await CheckUpdatesAsync();
        });
        menu.Items.Add(Ui.T("Sair"), null, async (_, _) => await ExitAsync());
        // Read the branded frame for the current taskbar size, including when hosted by dotnet.
        var resource = new Uri("pack://application:,,,/RBDM;component/Rbdm.ico");
        using var stream = Application.GetResourceStream(resource).Stream;
        var icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
        tray = new Forms.NotifyIcon
        {
            Text = $"RB Download Manager · v{App.CurrentVersion}",
            Icon = icon,
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) RestoreWindow();
        };
        tray.BalloonTipClicked += (_, _) => RestoreWindow();
        Closed += (_, _) =>
        {
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
            icon.Dispose();
        };
    }

    private void SelectDownload(Guid id)
    {
        Search.Clear();
        SetFilter(Navigation.Children[0], new RoutedEventArgs());
        SetCategory(Categories.Children[0], new RoutedEventArgs());
        if (rows.TryGetValue(id, out var row))
        {
            TransferList.SelectedItem = row;
            TransferList.ScrollIntoView(row);
        }
    }

    private void OnBrowserRequest(Guid? id)
    {
        if (closing) return;
        if (id == null) { RestoreWindow(); return; }
        if (queue.Snapshot().FirstOrDefault(t => t.Id == id) is not { } entry) return;
        var dialog = new CaptureDialog(queue, entry);
        dialog.Closed += (_, _) =>
        {
            if (dialog.Accepted && IsVisible && !closing) SelectDownload(entry.Id);
        };
        dialog.Show();
        FrontWindow.Bring(dialog);
    }

    private void OpenPlaylist(string list, bool fromBrowser)
    {
        if (closing) return;
        var dialog = new PlaylistDialog(queue, list, ids =>
        {
            Notice.Text = "";
            if (ids.Length > 0 && IsVisible && !closing) SelectDownload(ids[0]);
        }, fromBrowser);
        if (IsVisible) dialog.Owner = this;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.Show();
        FrontWindow.Bring(dialog);
    }

    internal void OpenTorrent(TorrentSource source, bool front = true)
    {
        if (closing) return;
        var dialog = new TorrentDialog(queue, source, id =>
        {
            Notice.Text = "";
            if (IsVisible && !closing) SelectDownload(id);
        }, front);
        if (IsVisible) dialog.Owner = this;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.Show();
        FrontWindow.Bring(dialog);
    }

    private void RestoreWindow()
    {
        if (closing) return;
        Refresh();
        timer.Start();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized)
            WindowState = preferences?.VisibleState ?? WindowState.Normal;
        FrontWindow.Bring(this);
        foreach (Window dialog in OwnedWindows)
            if (dialog.IsVisible) dialog.Activate();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        e.Cancel = true;
        if (closing || tray is null) return;
        preferences?.Save();
        timer.Stop();
        Hide();
        if (!trayHintShown)
        {
            trayHintShown = true;
            tray.ShowBalloonTip(3500, Ui.T("RBDM em segundo plano"),
                Ui.T("Os downloads continuam. Clique com o botão direito no ícone para abrir ou sair."), Forms.ToolTipIcon.Info);
        }
    }

    private async Task ExitAsync()
    {
        if (closing)
            return;
        closing = true;
        scheduleTimer.Stop();
        queue.Completed -= NotifyCompletion;
        preferences?.Save();
        if (tray?.ContextMenuStrip is { } menu) menu.Enabled = false;
        timer.Stop();
        IsEnabled = false;
        Notice.Text = "Salvando a fila e pausando as transferências…";
        await listenerStop.CancelAsync();
        try { await listener; }
        catch (Exception) { }
        foreach (var capture in Application.Current.Windows.OfType<CaptureDialog>().ToArray())
            capture.StopForExit();
        foreach (var playlist in Application.Current.Windows.OfType<PlaylistDialog>().ToArray())
            playlist.Close();
        foreach (var torrent in Application.Current.Windows.OfType<TorrentDialog>().ToArray())
            torrent.Close();
        await queue.DisposeAsync();
        listenerStop.Dispose();
        Closing -= OnClosing;
        Application.Current.Shutdown();
    }

    private sealed class ActionCommand(Action execute) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }
}
