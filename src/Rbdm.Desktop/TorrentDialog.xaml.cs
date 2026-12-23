using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using Rbdm.Core;

namespace Rbdm.Desktop;

/// <summary>Um torrent do navegador, do Explorador, colado ou arrastado: link magnet, arquivo .torrent ou o endereço dele.</summary>
internal sealed record TorrentSource(string? Magnet, byte[]? Data = null, string? Url = null)
{
    public static TorrentSource From(byte[] data) => new(null, data);
    public static TorrentSource FromLink(string link) => TorrentLinks.IsMagnet(link) ? new(link) : new(null, null, link);
}

/// <summary>Escolha dos arquivos e da pasta de um torrent. Dá para confirmar antes de a lista chegar: baixa tudo.</summary>
public partial class TorrentDialog : Window
{
    public sealed class Item(TorrentFile file) : INotifyPropertyChanged
    {
        private bool selected = true;
        public TorrentFile File => file;
        public string Path => file.Path;
        public string Size => TransferRow.Bytes(file.Size);
        public bool Selected
        {
            get => selected;
            set
            {
                if (selected == value) return;
                selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly DownloadQueue queue;
    private readonly Action<Guid> added;
    private readonly CancellationTokenSource lookup = new();
    private string magnet = "";
    private Item[] items = [];
    private Task reading = Task.CompletedTask;

    internal TorrentDialog(DownloadQueue queue, TorrentSource source, Action<Guid> added, bool front)
    {
        this.queue = queue;
        this.added = added;
        InitializeComponent();
        Title = Heading.Text = Ui.T("Baixar torrent");
        All.Content = Ui.T("Todos os arquivos");
        Sequential.Content = Ui.T("Baixar em ordem, para assistir durante o download");
        FolderLabel.Content = Ui.T("Salvar em");
        BrowseButton.Content = Ui.T("Alterar…");
        CancelButton.Content = Ui.T("Cancelar");
        Add.Content = Ui.T("Baixar");
        SearchingText.Text = Ui.T(source.Magnet is null ? "Lendo o arquivo .torrent…" :
            "Buscando a lista de arquivos nos outros computadores. Você já pode clicar em Baixar para receber tudo.");
        var root = BrowserListener.DownloadsFolder();
        Folder.Text = UserSettings.Current.Categorize ? DownloadFolders.ForTorrent(root) : root;
        if (front)
        {
            Topmost = true;
            PreviewMouseDown += (_, _) => Topmost = false;
            PreviewKeyDown += (_, _) => Topmost = false;
        }
        Loaded += (_, _) => { Add.Focus(); reading = ReadAsync(source); };
        Closed += (_, _) => lookup.Cancel();
    }

    private async Task ReadAsync(TorrentSource source)
    {
        try
        {
            TorrentInfo info;
            var data = source.Url is { } url ? await Task.Run(() => BrowserListener.ReadTorrentAsync(url, lookup.Token)) : source.Data;
            if (data is not null) info = await Task.Run(() => queue.Torrents.Import(data));
            else
            {
                magnet = TorrentLinks.Normalize(source.Magnet) ?? throw new ArgumentException(Ui.T("O link magnet não é válido."));
                Heading.Text = TorrentLinks.NameOf(magnet);
                if (Repeated(TorrentLinks.HashOf(magnet))) return;
                info = await Task.Run(() => queue.Torrents.FetchAsync(magnet, lookup.Token));
            }
            if (lookup.IsCancellationRequested) return;
            magnet = info.Magnet;
            Heading.Text = info.Name;
            if (Repeated(info.Hash)) return;
            items = info.Files.Select(file => new Item(file)).ToArray();
            Files.ItemsSource = items;
            Files.IsEnabled = All.IsEnabled = items.Length > 1;
            Searching.Visibility = Visibility.Collapsed;
            Info.Text = string.Join("   ·   ", new[] { TransferRow.Bytes(info.Size),
                items.Length == 1 ? Ui.T("1 arquivo") : string.Format(Ui.T("{0} arquivos"), items.Length),
                info.Private ? Ui.T("Torrent privado") : "" }.Where(text => text.Length > 0));
            Update();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or
            ObjectDisposedException or System.Net.Http.HttpRequestException)
        {
            Searching.Visibility = Visibility.Collapsed;
            Validation.Text = Ui.T(ex.Message);
            Add.IsEnabled = magnet.Length > 0;
        }
    }

    private bool Repeated(string hash)
    {
        if (queue.FindTorrent(hash) is null) return false;
        Searching.Visibility = Visibility.Collapsed;
        Validation.Text = Ui.T("Este torrent já está na lista.");
        Add.IsEnabled = false;
        return true;
    }

    private void AllClick(object sender, RoutedEventArgs e)
    {
        // O terceiro estado só indica seleção parcial; o clique sempre marca ou desmarca tudo.
        var on = All.IsChecked != false;
        foreach (var item in items) item.Selected = on;
        Update();
    }

    private void ItemClick(object sender, RoutedEventArgs e) => Update();

    private void FolderChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) Update();
    }

    private void Update()
    {
        if (items.Length == 0) return;
        var chosen = items.Where(item => item.Selected).ToArray();
        var size = chosen.Sum(item => item.File.Size);
        All.IsChecked = chosen.Length == items.Length ? true : chosen.Length == 0 ? false : null;
        Count.Text = string.Format(Ui.T("{0} de {1} · {2}"), chosen.Length, items.Length, TransferRow.Bytes(size));
        Sequential.Visibility = chosen.Any(item => item.File.IsMedia) ? Visibility.Visible : Visibility.Collapsed;
        Add.IsEnabled = chosen.Length > 0;
        try
        {
            var free = new DriveInfo(Path.GetPathRoot(Folder.Text.Trim())!).AvailableFreeSpace;
            Space.Text = string.Format(Ui.T("{0} livres no disco"), TransferRow.Bytes(free));
            Space.Foreground = free > size ? (System.Windows.Media.Brush)FindResource("Muted") : System.Windows.Media.Brushes.Firebrick;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { Space.Text = ""; }
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        var browser = new OpenFolderDialog();
        if (Directory.Exists(Folder.Text)) browser.InitialDirectory = Folder.Text;
        if (browser.ShowDialog(this) == true) Folder.Text = browser.FolderName;
    }

    private async void AddClick(object sender, RoutedEventArgs e)
    {
        Validation.Text = "";
        Add.IsEnabled = false;
        try
        {
            var folder = Folder.Text.Trim();
            if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException(Ui.T("Escolha uma pasta válida."));
            // Todos marcados equivale ao torrent inteiro, que pode ser compartilhado depois.
            var files = items.Length == 0 || items.All(item => item.Selected) ? null : items.Where(item => item.Selected).Select(item => item.File.Index).ToArray();
            if (magnet.Length == 0) await reading;
            if (magnet.Length == 0) return;
            var id = queue.AddTorrent(magnet, folder, files, Sequential.IsVisible && Sequential.IsChecked == true);
            // O download assume a busca da lista de arquivos no lugar desta janela.
            await lookup.CancelAsync();
            Close();
            added(id);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            Validation.Text = Ui.T(ex.Message);
            Add.IsEnabled = true;
        }
    }

    private void CancelClick(object sender, RoutedEventArgs e) => Close();
}
