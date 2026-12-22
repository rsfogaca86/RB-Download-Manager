using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Rbdm.Core;

namespace Rbdm.Desktop;

public partial class CaptureDialog : Window
{
    private readonly DownloadQueue queue;
    private readonly TransferRow row;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool finished, cancelling;
    public bool Accepted { get; private set; }

    public CaptureDialog(DownloadQueue queue, Transfer item)
    {
        this.queue = queue;
        row = new TransferRow(item, 0);
        InitializeComponent();
        FileName.Text = item.DisplayName;
        Folder.Text = item.Request.Folder;
        Url.Text = item.Request.Url;
        var media = item.Request.Video;
        if (media != null)
        {
            // Rendering can finish before the browser returns focus to the player.
            // Keep the confirmation visible until the user actually interacts with it.
            Topmost = true;
            ShowActivated = true;
            PreviewMouseDown += (_, _) => Topmost = false;
            PreviewKeyDown += (_, _) => Topmost = false;
            PreviewTouchDown += (_, _) => Topmost = false;
            ContentRendered += (_, _) =>
            {
                if (!IsVisible || !Topmost) return;
                Activate();
                FileName.Focus();
            };
        }
        var format = media?.IsStream == true ? media.Ext.ToUpperInvariant() : media != null ? $"{media.Width} × {media.Height}  ·  {media.Ext.ToUpperInvariant()}" :
            Path.GetExtension(item.DisplayName).TrimStart('.').ToUpperInvariant();
        var size = item.Total is long bytes ? (media != null ? "≈ " : "") + TransferRow.Bytes(bytes) : Ui.T("Tamanho desconhecido");
        Summary.Text = string.Join("   ·   ", new[] { row.Origin, format, size,
            media?.Language is { } language && language != "und" ? "Áudio " + language.ToUpperInvariant() : "" }.Where(s => s.Length > 0));
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        Refresh();
        Loaded += (_, _) => { FileName.Focus(); FileName.Select(0, Path.GetFileNameWithoutExtension(FileName.Text).Length); };
        Closed += (_, _) => timer.Stop();
    }

    private void Refresh()
    {
        var item = queue.Snapshot().FirstOrDefault(t => t.Id == row.Entry.Id);
        if (item == null) return;
        row.Update(item, clock.Elapsed.TotalSeconds);
        var ready = item.Total.HasValue && item.Received == item.Total && item.State == TransferState.Running;
        State.Text = item.State != TransferState.Running ? row.Status :
            ready ? Ui.T("Aguardando confirmação para salvar") : Ui.T("Baixando em segundo plano");
        Bar.IsIndeterminate = item.Total is null && item.State == TransferState.Running;
        Bar.Value = ready ? 100 : row.Percent;
        Percent.Text = ready ? "100%" : row.ProgressText;
        Amount.Text = row.Amount + (row.Eta == "—" ? "" : "   ·   " + row.Remaining);
        Rate.Text = ready ? "" : row.Rate;
        if (item.Error != null)
        {
            Error.Text = item.Error;
            Confirm.Content = Ui.T("Tentar novamente");
        }
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        var browser = new OpenFolderDialog { Title = "Escolha a pasta de destino" };
        if (Directory.Exists(Folder.Text)) browser.InitialDirectory = Folder.Text;
        if (browser.ShowDialog(this) == true) Folder.Text = browser.FolderName;
    }

    private void ConfirmClick(object sender, RoutedEventArgs e)
    {
        try
        {
            queue.Accept(row.Entry.Id, Folder.Text.Trim(), FileName.Text.Trim());
            Accepted = finished = true;
            try { if (row.Entry.State is TransferState.Failed or TransferState.Paused) queue.Resume(row.Entry.Id); }
            finally { Close(); }
        }
        catch (Exception ex) { Error.Text = ex.Message; }
    }

    private void CancelClick(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (finished) return;
        e.Cancel = true;
        if (!cancelling) _ = DiscardAsync();
    }

    private async Task DiscardAsync()
    {
        cancelling = true;
        timer.Stop();
        Confirm.IsEnabled = Reject.IsEnabled = false;
        State.Text = "Descartando dados temporários…";
        await Task.Yield();
        try
        {
            await queue.DiscardAsync(row.Entry.Id);
            if (finished) return;
            finished = true;
            Close();
        }
        catch (Exception ex)
        {
            Error.Text = ex.Message;
            State.Text = "Não foi possível descartar o arquivo.";
            Reject.IsEnabled = true;
            cancelling = false;
        }
    }

    internal void StopForExit()
    {
        finished = true;
        timer.Stop();
        Close();
    }
}
