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

    public string[] Links => Url.Text.Split(['\r', '\n'],
        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
    public DownloadRequest? Request { get; private set; }
    /// <summary>ID da playlist do YouTube quando o link colado é de uma playlist.</summary>
    public string? Playlist { get; private set; }

    public NewDownload()
    {
        InitializeComponent();
        Folder.Text = root;
        AutoFolder = UserSettings.Current.Categorize;
        Connections.Text = UserSettings.Current.Connections.ToString();
        Folder.TextChanged += (_, _) => { if (!editingSuggestions) AutoFolder = false; };
        Loaded += (_, _) => Url.Focus();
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
                Connections.Text = Math.Min(connections, UserSettings.Current.Connections).ToString();
        }
        finally { editingSuggestions = false; }
    }

    private void ShowPreview(DownloadPreview info)
    {
        Suggest(info.Name, info.SuggestConnections(UserSettings.Current.Connections));
        var size = info.Length is { } bytes ? TransferRow.Bytes(bytes) : Ui.T("Tamanho desconhecido");
        var mode = !info.Ranges || info.SuggestConnections(UserSettings.Current.Connections) == 1 ? Ui.T("Fluxo único") :
            info.StrongTag || Hash.Text.Trim().Length == 64 ? Ui.T("Aceita conexões paralelas") : Ui.T("Paralelismo requer SHA-256");
        PreviewInfo.Text = $"{info.Host}   ·   {size}   ·   {mode}";
    }

    private async void UrlChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        lookup?.Cancel();
        preview = null;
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
            var info = await previewEngine.PreviewAsync(url, current.Token);
            current.Token.ThrowIfCancellationRequested();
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

    protected override void OnClosed(EventArgs e)
    {
        lookup?.Cancel();
        previewEngine.Dispose();
        base.OnClosed(e);
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        var browser = new OpenFolderDialog { Title = "Pasta de destino" };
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
                throw new ArgumentException("Escolha entre 1 e 16 conexões.");
            var links = Links;
            if (links.Length == 0)
                throw new ArgumentException("Cole um link HTTP ou HTTPS.");
            if (links.Length == 1 && YouTube.PlaylistId(links[0]) is { } list)
            {
                Playlist = list;
                DialogResult = true;
                return;
            }
            for (var i = 0; i < links.Length; i++)
            {
                try { DownloadRequest.ValidateUrl(links[i]); }
                catch (ArgumentException) { throw new ArgumentException($"Confira o link {i + 1}. Use HTTP ou HTTPS."); }
            }
            Request = links.Length > 1
                ? new DownloadRequest(links[0], Folder.Text, Connections: count).Validate()
                : new DownloadRequest(links[0], Folder.Text, customName ? FileName.Text : null,
                Mirrors.Text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                Hash.Text, count).Validate();
            DialogResult = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        { Validation.Text = ex.Message; }
    }
}
