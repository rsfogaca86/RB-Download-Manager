using System.IO;
using System.Windows;
using Microsoft.Win32;
using Rbdm.Core;

namespace Rbdm.Desktop;

public partial class NewDownload : Window
{
    private readonly TransferEngine previewEngine = new();
    private CancellationTokenSource? lookup;
    private DownloadPreview? preview;
    private bool editingSuggestions;
    private bool customName;
    public bool AutoFolder { get; private set; } = true;
    private readonly string root = BrowserListener.DownloadsFolder();
    private bool customConnections;
    private bool stream;
    private string? torrent;

    public string[] Links => Url.Text.Split(['\r', '\n'],
        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
    public DownloadRequest? Request { get; private set; }
    /// <summary>ID da playlist do YouTube quando o link colado é de uma playlist.</summary>
    public string? Playlist { get; private set; }

    /// <summary>Link magnet ou endereço de um .torrent: segue para a janela de escolha dos arquivos.</summary>
    public string? Torrent { get; private set; }

    public NewDownload(string links = "")
    {
        InitializeComponent();
        QualityLabel.Content = Ui.T("Qualidade");
        Folder.Text = root;
        AutoFolder = UserSettings.Current.Categorize;
        Connections.Text = UserSettings.Current.Connections.ToString();
        Folder.TextChanged += (_, _) => { if (!editingSuggestions) AutoFolder = false; };
        Loaded += (_, _) =>
        {
            Url.Focus();
            if (links.Length == 0) return;
            Url.Text = links;
            Url.SelectAll();
        };
    }

    private void NameChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && !editingSuggestions)
        {
            customName = !string.IsNullOrWhiteSpace(FileName.Text);
            if (AutoFolder && Path.HasExtension(FileName.Text))
            {
                editingSuggestions = true;
                Folder.Text = DownloadFolders.ForFile(root, FileName.Text);
                editingSuggestions = false;
            }
        }
    }

    private void ConnectionsChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && !editingSuggestions)
            customConnections = true;
    }

    private void HashChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && preview is not null)
            ShowPreview(preview);
    }

    private void Suggest(string name, int connections)
    {
        editingSuggestions = true;
        try
        {
            if (!customName)
                FileName.Text = name;
            if (AutoFolder)
                Folder.Text = name.Length == 0 ? root : DownloadFolders.ForFile(root, customName && Path.HasExtension(FileName.Text) ? FileName.Text : name);
            if (!customConnections)
                Connections.Text = connections.ToString();
        }
        finally { editingSuggestions = false; }
    }

    private void ShowPreview(DownloadPreview info)
    {
        Suggest(info.Name, UserSettings.Current.Connections);
        var size = info.Length is { } bytes ? TransferRow.Bytes(bytes) : Ui.T("Tamanho desconhecido");
        var mode = Ui.T(info.CanSplit ? "Aceita conexões paralelas" : "O servidor só permite uma conexão");
        PreviewInfo.Text = $"{info.Host}   ·   {size}   ·   {mode}";
    }

    private async void UrlChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        lookup?.Cancel();
        torrent = null;
        preview = null;
        stream = false;
        QualityPanel.Visibility = Visibility.Collapsed;
        Validation.Text = "";
        PreviewInfo.Text = "";
        var links = Links;
        var batch = links.Length > 1;
        MirrorPanel.Visibility = NamePanel.Visibility = batch ? Visibility.Collapsed : Visibility.Visible;
        Advanced.Header = batch ? Ui.T("Conexões por arquivo") : Ui.T("Espelhos, verificação e conexões");
        Start.Content = batch ? Ui.T("Adicionar à fila") : Ui.T("Iniciar download");
        if (batch)
        {
            Suggest("", UserSettings.Current.Connections);
            PreviewInfo.Text = $"{links.Length} links distintos. Cada arquivo usará o nome enviado pela origem.";
            return;
        }
        if (YouTube.PlaylistId(links.FirstOrDefault()) != null)
        {
            Suggest("", UserSettings.Current.Connections);
            PreviewInfo.Text = Ui.T("Playlist do YouTube. Continue para escolher os vídeos e a qualidade.");
            Start.Content = Ui.T("Escolher vídeos");
            return;
        }
        if (links.FirstOrDefault() is { } link && (TorrentLinks.IsMagnet(link) || TorrentLinks.IsTorrentUrl(link)))
        {
            ShowTorrent(link);
            return;
        }
        string url;
        try { url = DownloadRequest.ValidateUrl(links.FirstOrDefault() ?? ""); }
        catch (ArgumentException)
        {
            Suggest("", UserSettings.Current.Connections);
            return;
        }

        Suggest(DownloadRequest.NameFromUrl(url), UserSettings.Current.Connections);
        PreviewInfo.Text = Ui.T("Consultando arquivo…");
        using var current = new CancellationTokenSource();
        lookup = current;
        try
        {
            await Task.Delay(450, current.Token);
            if (Streams.IsManifest(url))
            {
                await ShowStreamAsync(url, current.Token);
                return;
            }
            var info = await previewEngine.PreviewAsync(url, current.Token);
            current.Token.ThrowIfCancellationRequested();
            if (info.IsStream)
            {
                await ShowStreamAsync(url, current.Token);
                return;
            }
            if (info.IsTorrent)
            {
                ShowTorrent(url);
                return;
            }
            preview = info;
            ShowPreview(info);
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or System.Net.Http.HttpRequestException or ObjectDisposedException or ArgumentException)
        {
            if (!current.IsCancellationRequested)
                PreviewInfo.Text = "Prévia indisponível. Você ainda pode iniciar o download.";
        }
        finally
        {
            if (lookup == current)
                lookup = null;
        }
    }

    private void ShowTorrent(string link)
    {
        torrent = link;
        Suggest("", UserSettings.Current.Connections);
        MirrorPanel.Visibility = NamePanel.Visibility = Visibility.Collapsed;
        PreviewInfo.Text = Ui.T("Torrent. Continue para escolher os arquivos e a pasta.");
        Start.Content = Ui.T("Escolher arquivos");
    }

    /// <summary>Link de vídeo em partes (HLS ou DASH): mostra as resoluções do manifesto.</summary>
    private async Task ShowStreamAsync(string url, CancellationToken token)
    {
        stream = true;
        MirrorPanel.Visibility = Visibility.Collapsed;
        Suggest(Streams.NameFor(url), UserSettings.Current.Connections);
        Quality.Items.Clear();
        Quality.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = Ui.T("Melhor disponível"), Tag = 16384 });
        Quality.SelectedIndex = 0;
        QualityPanel.Visibility = Visibility.Visible;
        try
        {
            while (VideoTools.Supported && !YouTube.ToolsFound)
            {
                VideoSupport.Start();
                PreviewInfo.Text = string.Format(Ui.T("Preparando o suporte a vídeo do RBDM… {0}%. Só acontece na primeira vez."), VideoTools.Status().Percent);
                await Task.Delay(2500, token);
            }
            if (!VideoTools.Supported) throw new IOException(Ui.T("O download de vídeos precisa do Windows 64 bits."));
            PreviewInfo.Text = Ui.T("Lendo as resoluções do vídeo…");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            var info = await Task.Run(() => Streams.ReadAsync(url, deadline.Token), deadline.Token);
            token.ThrowIfCancellationRequested();
            foreach (var height in info.Heights)
                Quality.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = height + "p", Tag = height });
            var length = info.Seconds is { } seconds ? "   ·   " + TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : "";
            PreviewInfo.Text = info.Live ? Ui.T("Transmissão ao vivo. Aguarde o fim para baixar.") :
                $"{new Uri(url).Host}{length}   ·   {Ui.T("O vídeo será salvo em MP4.")}";
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or OperationCanceledException or
            System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            token.ThrowIfCancellationRequested();
            PreviewInfo.Text = ex is IOException ? ex.Message : Ui.T("O vídeo demorou demais para responder. Você ainda pode iniciar o download.");
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        lookup?.Cancel();
        previewEngine.Dispose();
        base.OnClosed(e);
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        var browser = new OpenFolderDialog { Title = Ui.T("Pasta de destino") };
        if (Directory.Exists(Folder.Text))
            browser.InitialDirectory = Folder.Text;
        if (browser.ShowDialog(this) == true)
        {
            AutoFolder = false;
            Folder.Text = browser.FolderName;
        }
    }

    private void Submit(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!int.TryParse(Connections.Text, out var count))
                throw new ArgumentException($"Escolha entre 1 e {DownloadRequest.MaxConnections} conexões.");
            var links = Links;
            if (links.Length == 0)
                throw new ArgumentException(Ui.T("Cole um link HTTP, HTTPS ou magnet."));
            if (links.Length == 1 && YouTube.PlaylistId(links[0]) is { } list)
            {
                Playlist = list;
                DialogResult = true;
                return;
            }
            if (links.Length == 1 && torrent is not null)
            {
                Torrent = torrent;
                DialogResult = true;
                return;
            }
            for (var i = 0; i < links.Length; i++)
            {
                if (links.Length > 1 && TorrentLinks.IsMagnet(links[i])) continue;
                try { DownloadRequest.ValidateUrl(links[i]); }
                catch (ArgumentException) { throw new ArgumentException($"Confira o link {i + 1}. Use HTTP, HTTPS ou magnet."); }
            }
            Request = links.Length > 1
                ? new DownloadRequest("https://localhost/", Folder.Text, Connections: count).Validate()
                : new DownloadRequest(links[0], Folder.Text, customName ? FileName.Text : null,
                stream ? null : Mirrors.Text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                stream ? null : Hash.Text, count,
                Video: stream ? VideoSelection.Stream((int)((System.Windows.Controls.ComboBoxItem)Quality.SelectedItem).Tag) : null).Validate();
            DialogResult = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        { Validation.Text = ex.Message; }
    }
}
