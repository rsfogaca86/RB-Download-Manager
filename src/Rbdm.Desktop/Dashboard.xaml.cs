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
    private readonly CardDrag drag;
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
                () => (SpeedLimit.SelectedItem as ComboBoxItem)?.Tag as string, message => Problem = message);
            if (preferences.Speed is { } limit &&
                SpeedLimit.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, limit)) is { } item)
                SpeedLimit.SelectedItem = item;
            SpeedLimit.SelectionChanged += (_, _) => preferences.Schedule();
        }
        VersionLabel.Text = $"{Ui.T("Versão")} {App.CurrentVersion}";
        CheckUpdatesButton.Content = Ui.T("Verificar atualizações");
        TransferList.ItemsSource = visible;
        drag = new CardDrag(TransferList, visible, card =>
        {
            if (card != null) SaveOrder(card);
            Refresh();
        });
        PreviewKeyDown += (_, e) =>
        {
            if (drag.Card == null || e.Key != System.Windows.Input.Key.Escape) return;
            e.Handled = true;
            drag.End(false);
        };
        // Mostra o menu lateral inteiro quando a tela permite.
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 40);
        ShowTheme();
        Theme.Changed += ShowTheme;
        Theme.Changing += FadeTheme;
        Closed += (_, _) => { Theme.Changed -= ShowTheme; Theme.Changing -= FadeTheme; };
        try { BrowserListener.DownloadsFolder(); }
        catch (Exception ex) { Problem = ex.Message; }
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
        InputBindings.Add(new System.Windows.Input.KeyBinding(new ActionCommand(HideNow),
            System.Windows.Input.Key.H, System.Windows.Input.ModifierKeys.Control));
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

    /// <summary>Mensagem do rodapé: em vermelho quando algo deu errado, neutra quando é só um aviso.</summary>
    private string Problem { set { Notice.SetResourceReference(TextBlock.ForegroundProperty, "Bad"); Notice.Text = value; } }
    private void Tell(string message) { Problem = message; Notice.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); }

    private void ShowTheme() => (Theme.IsDark ? ThemeDark : ThemeLight).IsChecked = true;

    /// <summary>Claro ou Escuro no menu lateral. "Igual ao Windows" fica em Configurações.</summary>
    private void ChooseTheme(object sender, RoutedEventArgs e)
    {
        var mode = sender == ThemeDark ? Theme.Dark : Theme.Light;
        Theme.Apply(mode);
        try { (UserSettings.Current with { Theme = mode }).Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Problem = ex.Message; }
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
        if (active > 0 && !MessageDialog.Show(this,
                Ui.T("Os downloads em andamento serão pausados e poderão ser retomados após a atualização. Continuar?"),
                Ui.T("Atualizar agora"), Ui.T("Cancelar")))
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
            var found = await Task.Run(() => done.Select(item => (item.Row, item.Path, Gone: TransferRow.FileGone(item.Path), Kind: item.Row.Playable ?? MediaFiles.Of(item.Path))).ToArray());
            foreach (var (row, path, gone, kind) in found)
                if (row.Entry.Output == path)
                {
                    row.Missing = gone;
                    if (!gone) row.Playable = kind;
                }
        }
        finally
        {
            filesChecked = clock.Elapsed;
            checkingFiles = false;
        }
    }

    private bool anyHidden;

    private void Refresh()
    {
        // O oculto continua na lista e nas contagens: só o conteúdo do cartão fica borrado.
        var snapshot = queue.Snapshot().Where(item => !item.Pending).ToArray();
        anyHidden = snapshot.Any(item => item.Hidden);
        HideAll.Content = Ui.T(anyHidden ? "Mostrar todos" : "Ocultar todos");
        HideAll.IsEnabled = snapshot.Length > 0;
        var ids = snapshot.Select(entry => entry.Id).ToHashSet();
        foreach (var id in rows.Keys.Where(id => !ids.Contains(id)).ToArray())
            rows.Remove(id);
        foreach (var entry in snapshot)
        {
            if (!rows.TryGetValue(entry.Id, out var row))
                rows[entry.Id] = row = new TransferRow(entry);
            if (row.Entry != entry || row.Sources.Length == 0)
                row.Update(entry, clock.Elapsed.TotalSeconds);
            if (entry is { State: TransferState.Running, Request.Torrent: { } torrent } && row.HasMedia is null)
                row.HasMedia = queue.Torrents.Known(torrent.Hash)?.Files.Any(file => file.IsMedia && (torrent.Files is null || torrent.Files.Contains(file.Index)));
        }
        if (!checkingFiles && (filesChecked == default || clock.Elapsed - filesChecked > TimeSpan.FromSeconds(2)))
            _ = MarkMissingAsync();
        TextSearch.SetText(Navigation.Children[0], snapshot.Count().ToString());
        SetMetric(ActiveMetric, Ui.T("Em andamento"), snapshot.Count(entry => IsTransferring(entry.State)));
        SetMetric(DoneMetric, Ui.T("Concluídos"), snapshot.Count(entry => entry.State == TransferState.Completed));
        SetMetric(PausedMetric, Ui.T("Pausados"), snapshot.Count(entry => entry.State == TransferState.Paused));
        SetMetric(ErrorMetric, Ui.T("Falhas"), snapshot.Count(entry => entry.State == TransferState.Failed));
        PauseGroup.IsEnabled = snapshot.Any(entry => entry.State is TransferState.Queued or TransferState.Running);
        ResumeGroup.IsEnabled = snapshot.Any(entry => entry.State == TransferState.Paused);
        ClearAll.IsEnabled = snapshot.Any(entry => !entry.Pending);
        var speed = rows.Values.Sum(row => row.BytesPerSecond);
        SpeedMetric.Text = TransferRow.Bytes(speed) + "/s";
        var running = snapshot.Where(entry => entry.State == TransferState.Running).ToArray();
        var left = running.Sum(entry => Math.Max(0, (entry.Total ?? 0) - entry.Received));
        Summary.Text = running.Length == 0 ? Ui.T("Nada em andamento") : speed < 1 || left == 0 || running.Any(entry => entry.Total is null)
            ? string.Format(Ui.T("{0} em andamento"), running.Length)
            : string.Format(Ui.T("{0} em andamento, restam {1}"), running.Length, TransferRow.Duration(left / speed));

        var search = Search.Text.Trim();
        // Ordem de chegada, ou a que a pessoa escolheu arrastando: o download mais novo entra sempre embaixo.
        var target = snapshot.Select(entry => rows[entry.Id]).Where(row =>
            FilterMatches(row.Entry.State) && (category == "any" || (row.IsTorrent ? "torrent" : CategoryOf(row.Title)) == category) && (row.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                                               row.Origin.Contains(search, StringComparison.CurrentCultureIgnoreCase))).ToArray();
        // Com um cartão na mão, a lista espera ele ser solto.
        if (drag.Card == null) ShowRows(target);
        MoveLogo(running.Length > 0 && speed > 0);

        Empty.Visibility = target.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = rows.Count == 0 ? Ui.T("Nenhum download na fila") : Ui.T("Nenhuma transferência nesta seleção");
        EmptyNote.Text = rows.Count == 0 ? Ui.T("Adicione um link, solte um arquivo .torrent aqui ou baixe pelo navegador.") : "";
        EmptyAction.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountLabel.Text = target.Length == 1 ? Ui.T("1 item") : $"{target.Length} {Ui.T("itens")}";
        if (queue.StorageError is { } problem)
            Problem = "Falha de armazenamento. " + problem;
        if (listener.IsFaulted && !closing)
            Problem = "A integração com o navegador não pôde ser iniciada. " + listener.Exception!.GetBaseException().Message;
        if (clock.Elapsed.TotalSeconds - lastPoint >= 0.55)
        {
            lastPoint = clock.Elapsed.TotalSeconds;
            history.Dequeue();
            history.Enqueue(rows.Values.Sum(row => row.BytesPerSecond));
            var peak = Math.Max(1, history.Max());
            Trend.Visibility = history.Any(rate => rate > 0) ? Visibility.Visible : Visibility.Hidden;
            Trend.Points = new PointCollection(history.Select((rate, i) => new Point(i * 3, 32 - 30 * rate / peak)));
            TrendArea.Points = [.. Trend.Points, new Point(150, 36), new Point(0, 36)];
        }
    }

    private bool logoMoving;

    /// <summary>Enquanto algo baixa, a seta do logo desce e volta, devagar.</summary>
    private void MoveLogo(bool on)
    {
        on = on && IsVisible && WindowState != WindowState.Minimized && Motion.On;
        if (on == logoMoving) return;
        logoMoving = on;
        var fall = new System.Windows.Media.Animation.DoubleAnimation(0, 3.5, TimeSpan.FromMilliseconds(900)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            EasingFunction = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut } };
        System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(fall, 20);
        LogoArrow.RenderTransform.BeginAnimation(TranslateTransform.YProperty, on ? fall : new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(250)));
    }

    /// <summary>Troca de tema sem corte seco: um retrato da janela no tema anterior se desfaz sobre o novo.</summary>
    private void FadeTheme()
    {
        if (!IsVisible || !Motion.On || Whole.ActualWidth < 1 || WindowState == WindowState.Minimized) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(Whole.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(Whole.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        picture.Render((Visual)Whole.Parent);
        (Fading.Source, Fading.Visibility) = (picture, Visibility.Visible);
        var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260));
        fade.Completed += (_, _) => (Fading.Visibility, Fading.Source) = (Visibility.Collapsed, null);
        Fading.BeginAnimation(OpacityProperty, fade);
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
            Mark(button, button == selected);
        }
        Refresh();
    }

    private static void Mark(Button button, bool selected)
    {
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        if (selected) button.SetResourceReference(BackgroundProperty, "RailSelected");
        else button.Background = Brushes.Transparent;
        button.SetResourceReference(ForegroundProperty, selected ? "RailStrong" : "RailInk");
        System.Windows.Automation.AutomationProperties.SetItemStatus(button, selected ? Ui.T("Selecionado") : "");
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
            Mark(button, button == selected);
        }
        Refresh();
    }

    private void PauseGroupClick(object sender, RoutedEventArgs e) => RunAction(queue.PauseAll);
    private void ResumeGroupClick(object sender, RoutedEventArgs e) => RunAction(queue.ResumeAll);

    /// <summary>Borra todos os itens ou, se algum já estiver borrado, mostra todos.</summary>
    private void HideAllClick(object sender, RoutedEventArgs e)
    {
        var show = anyHidden;
        RunAction(() => queue.SetHidden(!show));
        if (!show && anyHidden) Tell(Ui.T("Itens ocultos com desfoque. Os downloads continuam e os arquivos não mudam."));
    }

    /// <summary>Ctrl+H: borra tudo na hora, mesmo que já haja itens ocultos.</summary>
    private void HideNow() => RunAction(() => queue.SetHidden(true));

    private async void ClearAllClick(object sender, RoutedEventArgs e)
    {
        var items = queue.Snapshot().Where(item => !item.Pending).ToArray();
        if (items.Length == 0) return;
        if (new ClearDialog(items) { Owner = this }.ShowDialog() != true) return;
        ClearAll.IsEnabled = false;
        try
        {
            await queue.ClearAsync();
            Problem = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { Problem = ex.Message; }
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
            Problem = "";
        }
        catch (Exception ex) { Problem = ex.Message; }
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
            if (row.Entry.Seeding) await queue.SetSeedingAsync(row.Entry.Id, false);
            RunAction(() => queue.Remove(row.Entry.Id, dialog.DeleteFile ? Recycle : null));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { Problem = ex.Message; }
    }

    private async void CopyMagnet(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TransferRow row }) return;
        try
        {
            Clipboard.SetDataObject(queue.ShareLink(row.Entry.Id), true);
            Problem = "";
            row.Copied = true;
            await Task.Delay(1800);
            row.Copied = false;
        }
        catch (InvalidOperationException ex) { Problem = Ui.T(ex.Message); }
        catch (System.Runtime.InteropServices.ExternalException) { Problem = Ui.T("Outro programa está usando a área de transferência. Tente de novo."); }
    }

    private async void WatchTorrent(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TransferRow row } button) return;
        button.IsEnabled = false;
        await PlayAsync(row);
        button.IsEnabled = true;
    }

    private async Task WatchAsync(TransferRow row)
    {
        try
        {
            var url = await Task.Run(() => queue.WatchAsync(row.Entry.Id, listenerStop.Token));
            Player().Open([new PlayItem(row.Title, url, MediaKind.Video, row.Entry.Hidden)], 0);
            Problem = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception) { Problem = Ui.T(ex.Message); }
    }

    private PlayerWindow? player;

    private PlayerWindow Player()
    {
        if (player is not null) return player;
        player = new PlayerWindow { SendToPhone = item => ShowPhone(item.Location), OpenLive = MediaPlayer.Open };
        player.Closed += (_, _) => player = null;
        return player;
    }

    /// <summary>Reproduz direto da lista. Anterior e Próximo seguem a pasta do torrent ou os outros itens do mesmo tipo, sem passar de um à mostra para um oculto.</summary>
    private async Task PlayAsync(TransferRow row)
    {
        if (row.Entry.State != TransferState.Completed)
        {
            await WatchAsync(row);
            return;
        }
        var path = row.Entry.Output!;
        var kind = row.Playable;
        var others = visible.Where(other => other.CanPlay && other.Veiled == row.Veiled && other.Playable == kind && other.Entry.State == TransferState.Completed).Select(other => (other.Entry.Output!, other.Entry.Hidden)).ToArray();
        try
        {
            var (items, start) = await Task.Run(() =>
            {
                var own = MediaFiles.In(path, row.Entry.Hidden);
                if (own.Count == 0) throw new IOException("O arquivo foi movido ou removido.");
                if (Directory.Exists(path)) return (own, 0);
                var all = others.Where(other => File.Exists(other.Item1)).SelectMany(other => MediaFiles.In(other.Item1, other.Hidden)).ToList();
                return all.FindIndex(item => item.Location == path) is >= 0 and var at ? (all, at) : (own, 0);
            });
            Player().Open(items, start);
            Problem = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = Ui.T(ex.Message); }
    }

    private void ShowRows(TransferRow[] target)
    {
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
        {
            TransferList.ScrollIntoView(target[^1]);
            Dispatcher.InvokeAsync(() =>
            {
                if (IsVisible && TransferList.ItemContainerGenerator.ContainerFromItem(target[^1]) is UIElement line) Motion.Arrive(line, 16, 320);
            }, DispatcherPriority.Loaded);
        }
    }

    /// <summary>Grava o lugar do cartão em relação ao vizinho visível. Itens fora do filtro atual não mudam entre si.</summary>
    private void SaveOrder(TransferRow card)
    {
        var at = visible.IndexOf(card);
        if (at < 0 || visible.Count < 2) return;
        var old = queue.Snapshot().Select(entry => entry.Id).ToList();
        var after = at > 0 && old.IndexOf(visible[at - 1].Entry.Id) > old.IndexOf(card.Entry.Id);
        if (!after && at + 1 == visible.Count) return;
        if (!after && old.IndexOf(visible[at + 1].Entry.Id) > old.IndexOf(card.Entry.Id)) return; // Voltou ao mesmo lugar.
        try { queue.Move(card.Entry.Id, visible[after ? at - 1 : at + 1].Entry.Id, after); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = ex.Message; }
    }

    private void MoveByKeyboard(ListBoxItem item, TransferRow row, int step)
    {
        int at = visible.IndexOf(row), to = at + step;
        if (at < 0 || to < 0 || to >= visible.Count) return;
        visible.Move(at, to);
        SaveOrder(row);
        Refresh();
        TransferList.ScrollIntoView(row);
        TransferList.UpdateLayout();
        (TransferList.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem ?? item).Focus();
    }

    private async void PlayFromCard(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton == System.Windows.Input.MouseButton.Left && (sender as FrameworkElement)?.DataContext is TransferRow { CanPlay: true } row && !OnControl(e.OriginalSource)) await PlayAsync(row);
    }

    private async void PlayFromKeyboard(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e is { Key: System.Windows.Input.Key.System, SystemKey: System.Windows.Input.Key.Up or System.Windows.Input.Key.Down, OriginalSource: ListBoxItem { DataContext: TransferRow moved } item })
        {
            e.Handled = true;
            MoveByKeyboard(item, moved, e.SystemKey == System.Windows.Input.Key.Up ? -1 : 1);
            return;
        }
        if (e.Key != System.Windows.Input.Key.Enter || e.OriginalSource is not ListBoxItem { DataContext: TransferRow { CanPlay: true } row }) return;
        e.Handled = true;
        await PlayAsync(row);
    }

    /// <summary>Duplo clique em um botão da linha é só um clique apressado nele.</summary>
    internal static bool OnControl(object source)
    {
        for (var part = source as DependencyObject; part is Visual and not ListBoxItem; part = VisualTreeHelper.GetParent(part))
            if (part is System.Windows.Controls.Primitives.ButtonBase or ListBox) return true;
        return false;
    }

    /// <summary>QR Code para baixar no celular, pela rede local.</summary>
    private void ShowPhone(string path)
    {
        try
        {
            if (!Path.Exists(path)) throw new IOException("O arquivo foi movido ou removido.");
            if (PhoneShare.LocalAddress() is not { } address) throw new IOException("Conecte este computador à rede de casa ou do trabalho para enviar ao celular.");
            var dialog = new PhoneDialog(path, address);
            if (IsVisible) dialog.Owner = this;
            else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Show();
            Problem = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException) { Problem = Ui.T(ex.Message); }
    }

    private async void ToggleShare(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TransferRow row } control) return;
        control.IsEnabled = false;
        await ShareAsync(row);
        control.IsEnabled = true;
    }

    private async Task ShareAsync(TransferRow row)
    {
        try
        {
            await queue.SetSeedingAsync(row.Entry.Id, !row.Entry.Seeding);
            Problem = "";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { Problem = Ui.T(ex.Message); }
        Refresh();
        // Se não deu certo, a chave volta para a posição real.
        row.Update(row.Entry, clock.Elapsed.TotalSeconds);
    }

    private async void FindPeers(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TransferRow row }) await FindPeersAsync(row);
    }

    private async Task FindPeersAsync(TransferRow row)
    {
        Tell(Ui.T("Procurando mais fontes…"));
        try
        {
            var search = await queue.FindPeersAsync(row.Entry.Id, listenerStop.Token);
            Tell(string.Format(Ui.T(search.Found switch
            {
                0 => "Nenhuma fonte nova por enquanto. O RBDM continua procurando sozinho.",
                1 => "1 fonte nova encontrada. Conexões agora: {1}.",
                _ => "{0} fontes novas encontradas. {1} conexões agora."
            }), search.Found, search.Connected));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { Problem = Ui.T(ex.Message); }
    }

    // Ícones do menu, desenhados na mesma grade de 16 pontos dos demais.
    private const string PauseIcon = "M5,3 V13 M11,3 V13", PlayIcon = "M5,3 L12.5,8 5,13 Z", FolderIcon = "M2,4 H6.5 L8,6 H14 V13 H2 Z",
        SearchIcon = "M11,6.5 A4.5,4.5 0 1 1 2,6.5 A4.5,4.5 0 1 1 11,6.5 M9.8,9.8 L14,14 M6.5,4.5 V8.5 M4.5,6.5 H8.5",
        ShareIcon = "M8,10 V2 M5,5 L8,2 11,5 M3,9 V13.5 H13 V9", LinkIcon = "M6.5,9.5 L9.5,6.5 M7,5 L9,3 A2.8,2.8 0 0 1 13,7 L11,9 M9,11 L7,13 A2.8,2.8 0 0 1 3,9 L5,7",
        CloseIcon = "M4,4 L12,12 M12,4 L4,12", PhoneIcon = "M4.5,1.5 H11.5 V14.5 H4.5 Z M7.3,12.3 H8.7", ShowIcon = "M2,8 C4,4.8 6,3.6 8,3.6 C10,3.6 12,4.8 14,8 C12,11.2 10,12.4 8,12.4 C6,12.4 4,11.2 2,8 M10,8 A2,2 0 1 1 6,8 A2,2 0 1 1 10,8", HideIcon = "M2,8 C4,4.8 6,3.6 8,3.6 C10,3.6 12,4.8 14,8 C12,11.2 10,12.4 8,12.4 C6,12.4 4,11.2 2,8 M3,13.5 L13,2.5", TrashIcon = "M3,4.5 H13 M6,4.5 V3 H10 V4.5 M4.2,4.5 L5,13.5 H11 L11.8,4.5";

    /// <summary>Menu do botão direito, da tecla de menu e do botão de mais opções. No de mais opções, Ocultar só aparece em torrents.</summary>
    internal ContextMenu MenuFor(TransferRow row, bool rightClick = false)
    {
        var menu = new ContextMenu { DataContext = row };
        void Add(string text, string icon, Action act, bool enabled = true)
        {
            var item = new MenuItem { Header = Ui.T(text), Tag = Geometry.Parse(icon), IsEnabled = enabled };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
        var proxy = new FrameworkElement { DataContext = row };
        var none = new RoutedEventArgs();
        var done = row.Entry.State == TransferState.Completed;
        if (done && row.CanPlay) Add(row.PlayLabel, PlayIcon, () => _ = PlayAsync(row));
        menu.Items.Add(new MenuItem { Header = row.ActionText, IsEnabled = row.CanAct, Tag = Geometry.Parse(row.Entry.State switch
            { TransferState.Completed => FolderIcon, TransferState.Running or TransferState.Queued or TransferState.Pausing => PauseIcon, _ => PlayIcon }) });
        ((MenuItem)menu.Items[^1]!).Click += (_, _) => PrimaryAction(proxy, none);
        if (done && !row.Missing) Add("Enviar para o celular…", PhoneIcon, () => ShowPhone(row.Entry.Output!));
        if (row.IsTorrent)
        {
            if (!done && row.CanPlay) Add("Assistir", PlayIcon, () => _ = WatchAsync(row));
            menu.Items.Add(new Separator());
            Add(row.Searching ? "Procurando mais fontes…" : "Procurar mais fontes", SearchIcon, () => _ = FindPeersAsync(row), row.CanSearch && !row.Searching);
            if (row.ShareVisibility == Visibility.Visible)
                Add(row.Sharing ? "Desligar compartilhamento" : "Ligar compartilhamento", ShareIcon, () => _ = ShareAsync(row));
            Add("Copiar link magnet", LinkIcon, () => CopyMagnet(proxy, none));
        }
        else
        {
            menu.Items.Add(new Separator());
            Add("Copiar link do download", LinkIcon, () =>
            {
                try { Clipboard.SetDataObject(row.Entry.Request.Url, true); Tell(Ui.T("Link copiado.")); }
                catch (System.Runtime.InteropServices.ExternalException) { Problem = Ui.T("Outro programa está usando a área de transferência. Tente de novo."); }
            });
        }
        menu.Items.Add(new Separator());
        if (rightClick || row.IsTorrent) Add(row.Veiled ? "Mostrar item" : "Ocultar item", row.Veiled ? ShowIcon : HideIcon, () => RunAction(() => queue.SetHidden(!row.Veiled, row.Entry.Id)));
        if (row.Unfinished) Add("Cancelar download…", CloseIcon, () => CancelTransfer(proxy, none), row.CanAct);
        else Add("Remover da lista…", TrashIcon, () => Remove(proxy, none));
        ((MenuItem)menu.Items[^1]!).SetResourceReference(ForegroundProperty, "Bad");
        return menu;
    }

    private void OpenRowMenu(object sender, ContextMenuEventArgs e)
    {
        // Pelo teclado, o evento vem da linha em foco; pelo mouse, do que está embaixo do cursor.
        if (e.OriginalSource is not DependencyObject source || ItemsControl.ContainerFromElement(TransferList, source) is not ListBoxItem { DataContext: TransferRow row } line) return;
        e.Handled = true;
        var menu = MenuFor(row, rightClick: true);
        if (e.CursorLeft < 0) (menu.PlacementTarget, menu.Placement) = (line, System.Windows.Controls.Primitives.PlacementMode.Center);
        menu.IsOpen = true;
    }

    private void MoreOptions(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TransferRow row } button) return;
        var menu = MenuFor(row);
        (menu.PlacementTarget, menu.Placement) = (button, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        menu.IsOpen = true;
    }

    /// <summary>A lista de conexões rola por dentro; ao chegar na ponta, a roda do mouse volta a rolar os downloads.</summary>
    private void PassWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (sender is not ListBox list || VisualTreeHelper.GetChildrenCount(list) == 0) return;
        DependencyObject part = list;
        while (part is not ScrollViewer) { if (VisualTreeHelper.GetChildrenCount(part) == 0) return; part = VisualTreeHelper.GetChild(part, 0); }
        var scroll = (ScrollViewer)part;
        if (e.Delta > 0 ? scroll.VerticalOffset > 0 : scroll.VerticalOffset < scroll.ScrollableHeight) return;
        e.Handled = true;
        ((UIElement)list.Parent).RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = ex.Message; }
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
            Problem = canceled ? "" : Ui.T("O download terminou antes de ser cancelado.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { Problem = ex.Message; }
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
        try { action(); Problem = ""; Refresh(); }
        catch (Exception ex) { Problem = ex.Message; }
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = ex.Message; }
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
        // Tema e idioma trocados juntos deixavam botões com a largura do texto anterior.
        TransferList.Items.Refresh();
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
        var menu = new TrayMenu();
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
            Problem = "";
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
            Problem = "";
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
        Problem = "Salvando a fila e pausando as transferências…";
        foreach (var phone in Application.Current.Windows.OfType<PhoneDialog>().ToArray()) phone.Close();
        if (player is not null) await player.FinishAsync();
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
