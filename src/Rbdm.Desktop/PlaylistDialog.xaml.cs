using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Rbdm.Core;

namespace Rbdm.Desktop;

/// <summary>Lê uma playlist do YouTube e põe os vídeos escolhidos na fila, na ordem da playlist.</summary>
public partial class PlaylistDialog : Window
{
    public sealed class Item(int number, int digits, PlaylistEntry entry) : INotifyPropertyChanged
    {
        private bool selected = true;
        public PlaylistEntry Entry { get; } = entry;
        public int Number { get; } = number;
        public string Title => Entry.Title;
        public string Label { get; } = number.ToString().PadLeft(digits, '0') + ". " + entry.Title;
        public string Length { get; } = entry.Seconds is int s and > 0
            ? (s >= 3600 ? TimeSpan.FromSeconds(s).ToString(@"h\:mm\:ss") : TimeSpan.FromSeconds(s).ToString(@"m\:ss")) : "";
        public bool Selected
        {
            get => selected;
            set { if (selected == value) return; selected = value; PropertyChanged?.Invoke(this, new(nameof(Selected))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    // Limite pelo lado menor do vídeo, como no botão do YouTube (1080p, 720p…).
    private static readonly (string Label, int Height)[] Qualities =
        [("Melhor disponível", 16384), ("Até 1080p", 1080), ("Até 720p", 720), ("Até 480p", 480), ("Até 360p", 360)];

    private readonly DownloadQueue queue;
    private readonly string listId;
    private readonly Action<Guid[]> added;
    private readonly CancellationTokenSource stop = new();
    private Item[] items = [];
    private PlaylistInfo? playlist;
    private bool customFolder, settingFolder;

    public PlaylistDialog(DownloadQueue queue, string listId, Action<Guid[]> added, bool fromBrowser)
    {
        this.queue = queue;
        this.listId = listId;
        this.added = added;
        InitializeComponent();
        Title = Heading.Text = Ui.T("Baixar playlist");
        Info.Text = Ui.T("Lendo a playlist do YouTube…");
        All.Content = Ui.T("Marcar todos");
        QualityLabel.Content = Ui.T("Qualidade");
        FolderLabel.Content = Ui.T("Salvar em");
        BrowseButton.Content = Ui.T("Escolher pasta");
        CancelButton.Content = Ui.T("Cancelar");
        Add.Content = Ui.T("Adicionar à fila");
        foreach (var (label, height) in Qualities)
            Quality.Items.Add(new ComboBoxItem { Content = Ui.T(label), Tag = height });
        Quality.SelectedIndex = 1;
        Folder.TextChanged += (_, _) => { if (!settingFolder) customFolder = true; };
        if (fromBrowser)
        {
            // Pedido vindo do navegador: fica à frente até o usuário interagir, como a confirmação de vídeo.
            Topmost = true;
            PreviewMouseDown += (_, _) => Topmost = false;
            PreviewKeyDown += (_, _) => Topmost = false;
        }
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) => stop.Cancel();
    }

    private async Task LoadAsync()
    {
        try
        {
            // Primeira vez: o RBDM baixa yt-dlp, FFmpeg e Node.js sozinho; mostra o progresso enquanto isso.
            while (VideoTools.Supported && !VideoTools.Ready)
            {
                VideoSupport.Start();
                var status = VideoTools.Status();
                Info.Text = string.Format(Ui.T("Preparando o suporte a vídeo do RBDM… {0}%. Só acontece na primeira vez."), status.Percent);
                await Task.Delay(2500, stop.Token);
            }
            if (!VideoTools.Supported) throw new IOException(Ui.T("O download de vídeos precisa do Windows 64 bits."));
            Info.Text = Ui.T("Lendo a playlist do YouTube…");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            playlist = await Task.Run(() => YouTube.PlaylistAsync(listId, deadline.Token), deadline.Token);
            if (playlist.Entries.Length == 0) throw new IOException(Ui.T("Nenhum vídeo disponível nesta playlist."));
            var digits = Math.Max(2, playlist.Entries.Length.ToString().Length);
            items = playlist.Entries.Select((entry, i) => new Item(i + 1, digits, entry)).ToArray();
            Videos.ItemsSource = items;
            Heading.Text = playlist.Title;
            Info.Text = playlist.Entries.Length == YouTube.PlaylistLimit
                ? string.Format(Ui.T("Mostrando os primeiros {0} vídeos. Escolha os que deseja baixar."), YouTube.PlaylistLimit)
                : Ui.T("Escolha os vídeos que deseja baixar.");
            Videos.IsEnabled = All.IsEnabled = true;
            if (!customFolder)
            {
                settingFolder = true;
                Folder.Text = DefaultFolder(playlist.Title);
                settingFolder = false;
            }
            UpdateCount();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or ArgumentException or OperationCanceledException or
            System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            Info.Text = ex is IOException or ArgumentException ? ex.Message : Ui.T("A playlist demorou demais para responder. Tente de novo.");
        }
    }

    private static string DefaultFolder(string title)
    {
        var root = BrowserListener.DownloadsFolder();
        var parent = UserSettings.Current.Categorize ? DownloadFolders.ForFile(root, "video.mp4") : root;
        var name = DownloadRequest.CleanName(title.Replace('/', '-').Replace('\\', '-'));
        return Path.Combine(parent, name[..Math.Min(100, name.Length)].TrimEnd(' ', '.'));
    }

    private void UpdateCount()
    {
        var chosen = items.Count(item => item.Selected);
        Count.Text = string.Format(Ui.T("{0} de {1} vídeos"), chosen, items.Length);
        All.IsChecked = chosen == items.Length ? true : chosen == 0 ? false : null;
        Add.IsEnabled = chosen > 0;
        Add.Content = chosen > 0 ? string.Format(Ui.T("Adicionar {0} à fila"), chosen) : Ui.T("Adicionar à fila");
    }

    private void AllClick(object sender, RoutedEventArgs e)
    {
        var select = items.Any(item => !item.Selected);
        foreach (var item in items) item.Selected = select;
        UpdateCount();
    }

    private void ItemClick(object sender, RoutedEventArgs e) => UpdateCount();

    private void Browse(object sender, RoutedEventArgs e)
    {
        var browser = new OpenFolderDialog { Title = Ui.T("Pasta de destino") };
        if (Directory.Exists(Folder.Text)) browser.InitialDirectory = Folder.Text;
        if (browser.ShowDialog(this) == true) Folder.Text = browser.FolderName;
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = Folder.Text.Trim();
            if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException(Ui.T("Escolha uma pasta válida."));
            var height = (int)((ComboBoxItem)Quality.SelectedItem).Tag;
            var digits = Math.Max(2, items.Length.ToString().Length);
            var requests = items.Where(item => item.Selected).Select(item =>
            {
                var title = DownloadRequest.CleanName(item.Title.Replace('/', '-').Replace('\\', '-'));
                // O número mantém a ordem da playlist na pasta; resolução e extensão entram ao baixar.
                var name = item.Number.ToString().PadLeft(digits, '0') + " - " + title[..Math.Min(120, title.Length)] + ".mp4";
                return new DownloadRequest(item.Entry.Url, folder, name, Connections: UserSettings.Current.Connections,
                    Video: VideoSelection.Auto(height));
            }).ToArray();
            var ids = queue.AddMany(requests);
            added(ids);
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        { Validation.Text = ex.Message; }
    }
}
