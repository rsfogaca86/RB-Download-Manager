using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.IO.Pipes;
using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Rbdm.Core;
using Rbdm.Desktop;

internal static class Program
{
    private static bool passed;
    private static readonly byte[] Payload = new byte[512 * 1024];

    [STAThread]
    private static int Main(string[] args)
    {
        if (Mutex.TryOpenExisting(@"Local\" + BrowserWire.PipeName, out var mutex))
        {
            mutex.Dispose();
            Console.Error.WriteLine("Saia do RBDM antes do teste de bandeja.");
            return 2;
        }
        var root = Directory.CreateTempSubdirectory("rbdm-check-").FullName;
        Environment.SetEnvironmentVariable("RBDM_DATA_DIR", Path.Combine(root, "state"));
        Environment.SetEnvironmentVariable("RBDM_DOWNLOAD_DIR", Path.Combine(root, "downloads"));
        var app = new App();
        app.InitializeComponent();
        app.Dispatcher.InvokeAsync(async () =>
        {
            try { await CheckAsync((Dashboard)app.MainWindow, root, args); }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        }, DispatcherPriority.ApplicationIdle);
        var code = app.Run();
        if (code != 0 || !passed) return 1;
        var saved = JsonSerializer.Deserialize<Transfer[]>(File.ReadAllText(Path.Combine(root, "state", "queue.json")))!;
        if (saved[^1].State != TransferState.Paused) throw new Exception("Sair não persistiu a pausa.");
        Console.WriteLine("Sair encerrou a aplicação e salvou o download ativo como pausado.");
        Directory.Delete(root, recursive: true);
        return 0;
    }

    /// <summary>Vídeo 4K: 9 MB de uma vez a cada 1,8 s. A velocidade não pode piscar em zero, mas uma parada de verdade aparece.</summary>
    private static void CheckSpeed()
    {
        var window = new SpeedWindow();
        double now = 10;
        for (; now < 14; now += .6) window.Add(now, 0);
        if (window.Speed != 0) throw new Exception("Velocidade sem receber nada.");
        long bytes = 0;
        for (var tick = 0; tick < 40; tick++, now += .6)
        {
            if (tick % 3 == 0) bytes += 9_000_000;
            window.Add(now, bytes);
            if (window.Speed < 2_000_000 || tick > 6 && window.Speed is < 2_900_000 or > 6_100_000)
                throw new Exception($"Velocidade {window.Speed:0} no instante {tick}.");
        }
        for (var tick = 0; tick < 7; tick++, now += .6) window.Add(now, bytes);
        if (window.Speed != 0) throw new Exception("Download parado continua com velocidade.");
        window.Add(now, 1000);
        window.Add(now += .6, 601_000);
        if (Math.Abs(window.Speed - 1_000_000) > 1) throw new Exception("Recomeço com velocidade antiga: " + window.Speed);
        Console.WriteLine("Velocidade: trechos grandes sem cair a zero, parada e recomeço: OK.");
    }

    private static async Task CheckAsync(Dashboard window, string root, string[] args)
    {
        CheckSpeed();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var tray = (NotifyIcon)typeof(Dashboard).GetField("tray", flags)!.GetValue(window)!;
        var version = typeof(Dashboard).Assembly.GetName().Version!.ToString(3);
        var label = (System.Windows.Controls.TextBlock)window.FindName("VersionLabel");
        if (label.Text != $"Versão {version}" || !label.IsVisible || !tray.Text.EndsWith($"v{version}"))
            throw new Exception("Versão ausente ou divergente na barra lateral ou bandeja.");
        Console.WriteLine($"Versão {version} visível na barra lateral e na bandeja.");
        using var expected = new Icon(Path.Combine(AppContext.BaseDirectory, "Rbdm.ico"), SystemInformation.SmallIconSize);
        using var logo = expected.ToBitmap();
        using var shown = tray.Icon!.ToBitmap();
        if (shown.Size != logo.Size) throw new Exception("Tamanho incorreto no ícone da bandeja.");
        for (int y = 0; y < logo.Height; y++)
            for (int x = 0; x < logo.Width; x++)
                if (shown.GetPixel(x, y) != logo.GetPixel(x, y)) throw new Exception("Ícone diferente do logo.");
        Console.WriteLine($"Logo da bandeja idêntico ao Rbdm.ico em {shown.Width}x{shown.Height}.");
        var menu = tray.ContextMenuStrip!.Items;
        if (!tray.Visible || menu[0].Text != "Abrir" || menu[1].Text != "Verificar atualizações" || menu[2].Text != "Sair") throw new Exception("Menu");
        window.Close();
        if (window.IsVisible || !tray.Visible) throw new Exception("Fechar");
        menu[0].PerformClick();
        if (!window.IsVisible) throw new Exception("Abrir");
        window.Close();
        typeof(NotifyIcon).GetMethod("OnMouseDoubleClick", flags)!.Invoke(tray,
            [new MouseEventArgs(MouseButtons.Left, 2, 0, 0, 0)]);
        if (!window.IsVisible) throw new Exception("Duplo clique");
        Console.WriteLine("Fechar, ícone, comando Abrir e duplo clique OK.");
        await Task.Delay(100);
        window.WindowState = System.Windows.WindowState.Maximized;
        await Task.Delay(200);
        window.Close();
        menu[0].PerformClick();
        if (window.WindowState != System.Windows.WindowState.Maximized)
            throw new Exception("Estado maximizado perdido na bandeja.");
        var prefs = Path.Combine(root, "state", "preferences.json");
        if (!JsonDocument.Parse(File.ReadAllText(prefs)).RootElement.GetProperty("Maximized").GetBoolean())
            throw new Exception("Maximização não salva.");
        window.WindowState = System.Windows.WindowState.Normal;
        window.Width = 1010;
        window.Height = 600;
        await Task.Delay(200);
        window.Close();
        if (JsonDocument.Parse(File.ReadAllText(prefs)).RootElement.GetProperty("Maximized").GetBoolean())
            throw new Exception("Estado normal não salvo.");
        menu[0].PerformClick();
        var settings = new SettingsDialog(0);
        settings.ContentRendered += (_, _) =>
        {
            ((System.Windows.Controls.ComboBox)settings.FindName("Locale")).SelectedIndex = 1;
            ((System.Windows.Controls.Button)settings.FindName("Apply")).RaiseEvent(
                new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        };
        if (settings.ShowDialog() != true || new SettingsDialog(0).Title != "Settings")
            throw new Exception("Idioma não aplicado.");
        foreach (var (installer, windows, first) in new[] { (null, "pt", "pt-BR"), (null, "es", "es"), (null, "de", "en"), ("es", "pt", "es"), ("pt-BR", "en", "pt-BR"), ("xx", "en", "en"), ((string?)"", "pt", "pt-BR") })
            if (UserSettings.FirstLanguage(installer, windows) != first) throw new Exception($"Idioma inicial: {installer}/{windows}.");
        Console.WriteLine("Janela normal, maximizada, bandeja e troca de idioma OK.");
        var help = new HelpDialog();
        help.Show();
        var topics = ((System.Windows.Controls.StackPanel)help.FindName("Topics")).Children.OfType<System.Windows.Controls.TextBlock>().ToArray();
        if (help.Title != "Help" || topics.Length < 12 || !topics[0].Text.Contains("Alt + click") ||
            topics.Any(topic => topic.Text.Contains("você") || topic.Text.Contains("não")))
            throw new Exception("Ajuda incompleta ou sem tradução.");
        if (Environment.GetEnvironmentVariable("RBDM_RENDER_HELP") is { } helpPng)
        {
            await Task.Delay(300);
            var content = (System.Windows.FrameworkElement)help.Content;
            var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight,
                96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(content);
            var helpEncoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            helpEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using var helpFile = File.Create(helpPng);
            helpEncoder.Save(helpFile);
        }
        help.Close();
        Console.WriteLine("Ajuda com mini manual traduzido: OK.");
        // Navegadores com um perfil falso do Chrome. O link Liberar não é clicado: abriria um navegador de verdade.
        var fakeProfile = Directory.CreateDirectory(Path.Combine(root, "perfil", "Default")).FullName;
        void Allow(bool allowed) => File.WriteAllText(Path.Combine(fakeProfile, "Secure Preferences"), JsonSerializer.Serialize(new
        {
            extensions = new { settings = new Dictionary<string, object> { [BrowserSetup.ChromiumId()] =
                new { path = BrowserSetup.FolderFor("chromium"), location = 4, incognito = allowed } } }
        }));
        Allow(false);
        BrowserLink.Record("chrome", BrowserSetup.ChromiumId(), BrowserSetup.PackageVersion("chromium"));
        var browsers = new IntegrationDialog([new("Google Chrome", "nenhum.exe", "chrome://extensions/", "chromium", [Path.Combine(root, "perfil")])]);
        browsers.Show();
        string Lines() => string.Join("|", Texts((System.Windows.DependencyObject)browsers.FindName("Browsers")));
        IEnumerable<string> Texts(System.Windows.DependencyObject item) => item is System.Windows.Controls.TextBlock text
            ? [string.Concat(text.Inlines.Select(Words))]
            : Enumerable.Range(0, System.Windows.Media.VisualTreeHelper.GetChildrenCount(item))
                .SelectMany(index => Texts(System.Windows.Media.VisualTreeHelper.GetChild(item, index)));
        static string Words(System.Windows.Documents.Inline part) => part switch
        {
            System.Windows.Documents.Run run => run.Text,
            System.Windows.Documents.Span span => string.Concat(span.Inlines.Select(Words)),
            _ => ""
        };
        if (!Lines().Contains("Incognito windows: blocked by the browser. Allow")) throw new Exception("Liberação: " + Lines());
        if (Environment.GetEnvironmentVariable("RBDM_RENDER_BROWSERS") is { } browsersPng)
        {
            await Task.Delay(300);
            var content = (System.Windows.FrameworkElement)browsers.Content;
            var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight,
                96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(content);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using var picture = File.Create(browsersPng);
            encoder.Save(picture);
        }
        Allow(true);
        await UntilAsync(() => Lines().Contains("Incognito windows: allowed.") && !Lines().Contains("blocked"));
        browsers.Close();
        Console.WriteLine("Navegadores mostra e acompanha a liberação em janelas anônimas: OK.");
        window.Close();
        if (args.Length > 0)
        {
            using var second = Process.Start(new ProcessStartInfo(args[0]) { UseShellExecute = false })!;
            await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(7));
            await UntilAsync(() => window.IsVisible);
            Console.WriteLine("Segunda execução restaurou a janela.");
            window.Close();
        }
        if (args.Length > 1 && args[1] == "--edge")
        {
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "edge.cjs"));
            start.Environment["RBDM_PACKAGE"] = Path.GetDirectoryName(Path.GetFullPath(args[0]));
            start.Environment["RBDM_TEST_ROOT"] = root;
            if (args.Contains("--video")) start.Environment["RBDM_VIDEO_TEST"] = "1";
            using var edge = Process.Start(start)!;
            var until = DateTime.UtcNow.AddSeconds(175);
            int confirmations = 0;
            while (!edge.HasExited && DateTime.UtcNow < until)
            {
                if (Capture() is { } prompt)
                {
                    if (window.IsVisible) throw new Exception("A janela principal saiu da bandeja");
                    Click(prompt, "Confirm");
                    if (!prompt.Accepted) throw new Exception("Falha na confirmação.");
                    confirmations++;
                }
                await Task.Delay(120);
            }
            if (!edge.HasExited || edge.ExitCode != 0 || confirmations != (args.Contains("--video") ? 3 : 2))
                throw new Exception($"Edge com {confirmations} confirmações.");
            Console.WriteLine("Edge mostrou a confirmação com a janela principal oculta.");
        }

        static CaptureDialog? Capture() => System.Windows.Application.Current.Windows.OfType<CaptureDialog>()
            .FirstOrDefault(dialog => dialog.IsVisible);
        static void Click(CaptureDialog dlg, string name) =>
            ((System.Windows.Controls.Button)dlg.FindName(name)).RaiseEvent(
                new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));

        var other = new System.Windows.Window { Title = "Teste de foco", Width = 400, Height = 240 };
        other.Show();
        other.Activate();
        var video = new VideoSelection(144, 256, 30, "160+140", "mp4", null, "pt");
        await SendAsync("https://www.youtube.com/watch?v=aqz-KE-bpKQ", video);
        await UntilAsync(() => Capture() is { IsActive: true });
        var promptVideo = Capture()!;
        other.Activate();
        await Task.Delay(450);
        if (!promptVideo.Topmost || !promptVideo.IsVisible || window.IsVisible)
            throw new Exception("A confirmação ficou atrás da outra janela.");
        promptVideo.Activate();
        promptVideo.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = System.Windows.UIElement.PreviewMouseDownEvent });
        if (promptVideo.Topmost) throw new Exception("A confirmação continuou fixada após interação.");
        Click(promptVideo, "Reject");
        await UntilAsync(() => Capture() == null);
        other.Close();
        Console.WriteLine("Confirmação do vídeo acima da janela concorrente até o primeiro clique: OK.");
        if (YouTube.ToolsFound) await CapturedAsync(root, Capture, dialog => Click(dialog, "Confirm"));
        else Console.WriteLine("Vídeo salvo pelo player até o arquivo: PULADO (FFmpeg ausente).");

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = builder.Build();
        new Random(42).NextBytes(Payload);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Run(async context =>
        {
            context.Response.ContentType = "application/octet-stream";
            context.Response.ContentLength = Payload.Length;
            await context.Response.Body.WriteAsync(Payload.AsMemory(0, 1024), context.RequestAborted);
            if (context.Request.Path == "/active.bin")
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
            await release.Task.WaitAsync(context.RequestAborted);
            await context.Response.Body.WriteAsync(Payload.AsMemory(1024), context.RequestAborted);
        });
        await server.StartAsync();
        await SendAsync(server.Urls.Single() + "/hidden.bin");
        await UntilAsync(() => Capture() != null);
        var capture = Capture()!;
        if (!capture.Topmost) throw new Exception("A confirmação de arquivo não ficou à frente.");
        var folders = Path.Combine(root, "downloads", "RBDM Downloads");
        var auto = Path.Combine(folders, "Programas");
        foreach (var cat in new[] { "Documentos", "PDFs", "Musicas", "Videos", "Programas", "Torrents" })
            if (!Directory.Exists(Path.Combine(folders, cat))) throw new Exception(cat);
        release.SetResult();
        await UntilAsync(() => ((System.Windows.Controls.ProgressBar)capture.FindName("Bar")).Value == 100);
        if (File.Exists(Path.Combine(auto, "hidden.bin"))) throw new Exception("Publicado antes da confirmação.");
        if (Environment.GetEnvironmentVariable("RBDM_RENDER") is { } png)
        {
            var view = (System.Windows.FrameworkElement)capture.Content;
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight,
                96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(view);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var output = File.Create(png);
            encoder.Save(output);
        }
        ((System.Windows.Controls.TextBox)capture.FindName("FileName")).Text = "renomeado";
        ((System.Windows.Controls.TextBox)capture.FindName("Folder")).Text = Path.Combine(root, "outro");
        Click(capture, "Confirm");
        var file = Path.Combine(root, "outro", "renomeado.bin");
        await UntilAsync(() => File.Exists(file));
        if (window.IsVisible || !File.ReadAllBytes(file).SequenceEqual(Payload)) throw new Exception("Segundo plano");
        Console.WriteLine("Arquivo concluído na bandeja com bytes idênticos.");
        menu[0].PerformClick();
        var transferList = (System.Windows.Controls.ListBox)window.FindName("TransferList");
        TransferRow? Listed() => transferList.Items.OfType<TransferRow>().FirstOrDefault(row => row.Title == "renomeado.bin");
        await UntilAsync(() => Listed() is { Status: "Completed", Missing: false });
        if (Listed() is not { NoticeVisibility: System.Windows.Visibility.Collapsed, Entry.Notice: { Reason: ConnectionLimit.NoRanges, Used: 1 } } single)
            throw new Exception("Aviso de conexões: " + Listed()?.Entry.Notice);
        single.Expanded = true;
        if (single.NoticeVisibility != System.Windows.Visibility.Visible || single.NoticeText !=
            $"Using 1 of {single.Entry.Notice!.Wanted} connections. The server does not allow splitting this file.")
            throw new Exception("Texto do aviso: " + single.NoticeText);
        Console.WriteLine("Aviso de conexões com o motivo: OK.");
        var aside = file + ".fora";
        File.Move(file, aside);
        await UntilAsync(() => Listed() is { Missing: true, Status: "Deleted", Tone: "bad", HasError: true, CanAct: false });
        if (Environment.GetEnvironmentVariable("RBDM_RENDER_LIST") is { } listPng)
        {
            await Task.Delay(400);
            var board = (System.Windows.FrameworkElement)window.Content;
            var shot = new System.Windows.Media.Imaging.RenderTargetBitmap((int)board.ActualWidth, (int)board.ActualHeight,
                96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            shot.Render(board);
            var listEncoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            listEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(shot));
            using var listFile = File.Create(listPng);
            listEncoder.Save(listFile);
        }
        File.Move(aside, file);
        await UntilAsync(() => Listed() is { Missing: false, Status: "Completed" });
        if (TransferRow.FileGone(@"\\.\sem-unidade\a.bin")) throw new Exception("Unidade ausente tratada como exclusão.");
        window.Close();
        Console.WriteLine("Arquivo excluído fica em vermelho com a etiqueta e volta ao normal se reaparecer: OK.");
        foreach (var (name, dir) in new[] { ("teste.pdf", "PDFs"), ("teste.mp3", "Musicas"), ("teste.docx", "Documentos"), ("teste.mp4", "Videos"),
            ("teste.zip","Programas"), ("teste.iso","Programas"), ("active.bin","Programas") })
        {
            await SendAsync(server.Urls.Single() + "/" + name);
            await UntilAsync(() => Capture() != null);
            var prompt = Capture()!;
            var folder = ((System.Windows.Controls.TextBox)prompt.FindName("Folder")).Text;
            if (folder != Path.Combine(folders,dir)) throw new Exception("Destino incorreto " + folder);
            if (name == "teste.pdf") await UntilAsync(() =>
                ((System.Windows.Controls.ProgressBar)prompt.FindName("Bar")).Value == 100);
            if (name == "teste.iso") prompt.Close();
            else Click(prompt, "Reject");
            await UntilAsync(() => Capture() == null);
            if (File.Exists(Path.Combine(folder, name)) || Directory.EnumerateDirectories(folder, ".rbdm-*").Any())
                throw new Exception("Restaram dados após cancelar " + name);
        }
        Console.WriteLine("Categorias, recusa em andamento, X e descarte após 100% OK.");
        menu[0].PerformClick();
        await TorrentsAsync(window, root, folders);
        await LookAsync(window, root);
        await PrivacyAsync(window, root);
        await OrderAsync(window, root);
        await PhoneAsync(root);
        await PlayerAsync(root);
        window.Close();
        await SendAsync(server.Urls.Single() + "/active.bin");
        await UntilAsync(() => Capture() != null);
        Click(Capture()!, "Confirm");
        passed = true;
        menu[2].PerformClick();
    }

    /// <summary>Torrent recebido pela ponte: janela, escolha de arquivos, etiqueta, magnet e categoria. Sem rede: só 127.0.0.1.</summary>
    private static async Task TorrentsAsync(Dashboard window, string root, string folders)
    {
        var hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        TorrentService.LocalOnly = true;
        var content = Directory.CreateDirectory(Path.Combine(root, "Curso de exemplo")).FullName;
        foreach (var (name, size) in new[] { ("01 - Abertura.mp4", 5_000_000), ("02 - Primeira aula.mp4", 9_000_000), ("Material.pdf", 700_000), ("Leia-me.txt", 900) })
            File.WriteAllBytes(Path.Combine(content, name), new byte[size]);
        using var data = new MemoryStream();
        var creator = new MonoTorrent.TorrentCreator(MonoTorrent.TorrentType.V1Only);
        creator.Announces.Add(["http://127.0.0.1:9/announce"]);
        await creator.CreateAsync(new MonoTorrent.TorrentFileSource(content), data);
        async Task<TorrentDialog> OpenAsync(BrowserCommand command)
        {
            await CommandAsync(command);
            await UntilAsync(() => System.Windows.Application.Current.Windows.OfType<TorrentDialog>().Any());
            return System.Windows.Application.Current.Windows.OfType<TorrentDialog>().Single();
        }
        T Find<T>(System.Windows.FrameworkElement owner, string name) where T : class => (T)owner.FindName(name);
        var dialog = await OpenAsync(new("torrent", Torrent: data.ToArray()));
        await UntilAsync(() => Find<System.Windows.Controls.ListBox>(dialog, "Files").Items.Count == 4);
        var items = Find<System.Windows.Controls.ListBox>(dialog, "Files").Items.OfType<TorrentDialog.Item>().ToArray();
        items.Single(item => item.Path.EndsWith(".txt")).Selected = false;
        Find<System.Windows.Controls.TextBox>(dialog, "Folder").Text += " ";
        await Task.Delay(300);
        if (!dialog.Topmost || dialog.Title != "Download torrent" || Find<System.Windows.Controls.TextBlock>(dialog, "Heading").Text != "Curso de exemplo" ||
            Find<System.Windows.Controls.CheckBox>(dialog, "All").IsChecked != null || !Find<System.Windows.Controls.TextBlock>(dialog, "Count").Text.StartsWith("3 of 4") ||
            Find<System.Windows.Controls.TextBox>(dialog, "Folder").Text.Trim() != Path.Combine(folders, "Torrents"))
            throw new Exception("Janela do torrent: " + Find<System.Windows.Controls.TextBlock>(dialog, "Count").Text);
        Render((System.Windows.FrameworkElement)dialog.Content, "RBDM_RENDER_TORRENT");
        Press(Find<System.Windows.Controls.Button>(dialog, "Add"));
        await UntilAsync(() => !dialog.IsVisible);
        var list = Find<System.Windows.Controls.ListBox>(window, "TransferList");
        TransferRow? Row() => list.Items.OfType<TransferRow>().FirstOrDefault(row => row.IsTorrent);
        await UntilAsync(() => Row() is { Status: "Finding peers", WatchVisibility: System.Windows.Visibility.Visible });
        if (Row() is not { Title: "Curso de exemplo", Format: "TOR", MagnetText: "Copy magnet", ShareVisibility: System.Windows.Visibility.Collapsed, CanSearch: true })
            throw new Exception("Linha do torrent.");
        var queue = (DownloadQueue)typeof(Dashboard).GetField("queue", hidden)!.GetValue(window)!;
        var link = queue.ShareLink(Row()!.Entry.Id);
        if (!link.StartsWith("magnet:?xt=urn:btih:")) throw new Exception("Magnet: " + link);
        var category = Find<System.Windows.Controls.StackPanel>(window, "Categories").Children.OfType<System.Windows.Controls.Button>().Single(b => (string)b.Tag == "torrent");
        Press(category);
        if (list.Items.Count != 1) throw new Exception("Categoria Torrents com " + list.Items.Count);
        await Task.Delay(300);
        Render((System.Windows.FrameworkElement)window.Content, "RBDM_RENDER_TORRENTS");
        var again = await OpenAsync(new("torrent", link));
        await UntilAsync(() => Find<System.Windows.Controls.TextBlock>(again, "Validation").Text == "This torrent is already in the list.");
        if (Find<System.Windows.Controls.Button>(again, "Add").IsEnabled) throw new Exception("Torrent repetido aceito.");
        again.Close();
        var entry = Row()!.Entry;
        if (!await queue.CancelAsync(entry.Id) || Directory.EnumerateDirectories(Path.Combine(folders, "Torrents")).Any()) throw new Exception("Cancelar torrent.");
        // Com arquivo desmarcado faltam partes: a chave não aparece.
        if (new TransferRow(entry with { State = TransferState.Completed, Output = content }).ShareVisibility != System.Windows.Visibility.Collapsed) throw new Exception("Chave em torrent parcial.");
        entry = entry with { Request = entry.Request with { Torrent = entry.Request.Torrent! with { Files = null } } };
        var seeding = new TransferRow(entry with { State = TransferState.Completed, Seeding = true, Output = content, Swarm = new("", 2, 0, 3_145_728, 1_048_576, true) });
        if (seeding is not { Status: "Completed", Sharing: true, Origin: "2 people connected · ↑ 1 MB/s · 3 MB uploaded", ActionText: "Show in folder", ShareVisibility: System.Windows.Visibility.Visible, SourceLabel: "2 connections" })
            throw new Exception("Compartilhando: " + seeding.Origin);
        Press((System.Windows.Controls.Button)Find<System.Windows.Controls.StackPanel>(window, "Categories").Children[0]);
        var options = new SettingsDialog(0);
        options.Show();
        await Task.Delay(300);
        if (Find<System.Windows.Controls.ComboBox>(options, "Seed").SelectedIndex != 1 || Find<System.Windows.Controls.ComboBox>(options, "Upload").SelectedIndex != 1)
            throw new Exception("Ajustes de torrent.");
        Render((System.Windows.FrameworkElement)options.Content, "RBDM_RENDER_SETTINGS");
        options.Close();
        CheckRegistration();
        Console.WriteLine("Torrent: janela, escolha de arquivos, etiqueta, magnet, categoria, repetido, cancelamento e ajustes: OK.");
    }

    /// <summary>Ocultar borra o item, que continua na lista e nas contagens, e continua valendo depois de reabrir.</summary>
    private static async Task PrivacyAsync(Dashboard window, string root)
    {
        var hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var queue = (DownloadQueue)typeof(Dashboard).GetField("queue", hidden)!.GetValue(window)!;
        void Refresh() => typeof(Dashboard).GetMethod("Refresh", hidden)!.Invoke(window, null);
        var list = (System.Windows.Controls.ListBox)window.FindName("TransferList");
        var button = (System.Windows.Controls.Button)window.FindName("HideAll");
        string Count() => System.Windows.Controls.TextSearch.GetText(((System.Windows.Controls.StackPanel)window.FindName("Navigation")).Children[0]);
        Refresh();
        var total = list.Items.Count;
        if (total == 0 || (string)button.Content != "Hide all" || !button.IsEnabled) throw new Exception("Ocultar: lista com " + total);
        var one = (TransferRow)list.Items[0]!;
        System.Windows.Controls.MenuItem? Option(string text, bool right = true) => window.MenuFor(one, right).Items.OfType<System.Windows.Controls.MenuItem>().SingleOrDefault(item => item.Header is string header && header == text);
        static void Choose(System.Windows.Controls.MenuItem item) => item.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
        // Partes borradas do cartão, e se o nome está dentro de uma delas.
        (int Parts, bool Title) Blurred(TransferRow row)
        {
            list.ScrollIntoView(row);
            list.UpdateLayout();
            var (parts, title) = (0, false);
            void Walk(System.Windows.DependencyObject from, bool inside)
            {
                for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(from); i++)
                {
                    var child = System.Windows.Media.VisualTreeHelper.GetChild(from, i);
                    var blur = child is System.Windows.UIElement { Effect: System.Windows.Media.Effects.BlurEffect };
                    if (blur) parts++;
                    if (child is System.Windows.Controls.Button && (inside || blur)) throw new Exception("Botão borrado.");
                    if (child is System.Windows.Controls.TextBlock text && text.Text == row.Title && (inside || blur)) title = true;
                    Walk(child, inside || blur);
                }
            }
            Walk(list.ItemContainerGenerator.ContainerFromItem(row), false);
            return (parts, title);
        }
        if (Option("Hide item", false) is null != !one.IsTorrent || Option("Show item") is not null || Option("Hide item") is not { } hide) throw new Exception("Ocultar item: no clique direito e, em torrents, também no menu de mais opções.");
        if (Blurred(one) != (0, false)) throw new Exception("Item à mostra borrado.");
        Choose(hide);
        if (list.Items.Count != total || Count() != total.ToString() || (string)button.Content != "Show all") throw new Exception("O item oculto saiu da lista: " + list.Items.Count);
        if (Blurred(one) is not { Parts: > 0, Title: true } || one.SpokenTitle != "Hidden item") throw new Exception("Item oculto sem desfoque.");
        if (total > 1 && Blurred((TransferRow)list.Items[1]!) != (0, false)) throw new Exception("O desfoque alcançou outro item.");
        var saved = JsonSerializer.Deserialize<Transfer[]>(File.ReadAllText(Path.Combine(root, "state", "queue.json")))!;
        if (!saved.Single(item => item.Id == one.Entry.Id).Hidden) throw new Exception("Ocultar não ficou guardado.");
        Choose(Option("Show item")!);
        if (one.Veiled || Blurred(one) != (0, false) || (string)button.Content != "Hide all") throw new Exception("Mostrar item.");
        Press(button);
        if (list.Items.Count != total || !list.Items.OfType<TransferRow>().All(row => Blurred(row).Title) || !queue.Snapshot().Where(item => !item.Pending).All(item => item.Hidden)) throw new Exception("Ocultar todos.");
        Press(button);
        if (list.Items.Count != total || list.Items.OfType<TransferRow>().Any(row => Blurred(row) != (0, false))) throw new Exception("Mostrar todos.");
        Console.WriteLine("Ocultar com desfoque um item e todos, mostrar de novo, contagem e gravação: OK.");
    }

    /// <summary>YouTube sem conta: as faixas já entregues pela extensão, o pedido final pela ponte, a confirmação e o arquivo pronto.</summary>
    private static async Task CapturedAsync(string root, Func<CaptureDialog?> shown, Action<CaptureDialog> confirm)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "player")).FullName;
        foreach (var (name, args) in new[] { ("v.mp4", "-f lavfi -i testsrc2=s=640x360:r=24:d=3 -c:v libaom-av1 -cpu-used 8 -movflags frag_keyframe+empty_moov+default_base_moof"), ("a.webm", "-f lavfi -i sine=440:d=3 -c:a libopus") })
        {
            using var make = Process.Start(new ProcessStartInfo(YouTube.Tool("ffmpeg.exe")!, $"-nostdin -v error {args} {name}") { WorkingDirectory = folder, CreateNoWindow = true })!;
            await make.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }
        byte[] picture = File.ReadAllBytes(Path.Combine(folder, "v.mp4")), sound = File.ReadAllBytes(Path.Combine(folder, "a.webm"));
        var id = Guid.NewGuid().ToString("N");
        PlayerCapture.Append(id, "video", 0, picture);
        PlayerCapture.Append(id, "audio", 0, sound);
        await SendAsync("https://www.youtube.com/watch?v=AAAAAAAAAAA", new VideoSelection(360, 640, 24, VideoSelection.CaptureFormat, "webm",
            picture.Length + sound.Length, "pt", picture.Length, Capture: id));
        await UntilAsync(() => shown() != null);
        var dialog = shown()!;
        await UntilAsync(() => ((System.Windows.Controls.ProgressBar)dialog.FindName("Bar")).Value == 100);
        var output = Path.Combine(((System.Windows.Controls.TextBox)dialog.FindName("Folder")).Text, ((System.Windows.Controls.TextBox)dialog.FindName("FileName")).Text);
        confirm(dialog);
        await UntilAsync(() => File.Exists(output) && !Directory.Exists(Path.Combine(PlayerCapture.Folder, id)));
        if (!output.EndsWith(" - 360p.webm") || new FileInfo(output).Length < (picture.Length + sound.Length) * .9) throw new Exception("Vídeo do player: " + output);
        Console.WriteLine("Vídeo do YouTube salvo pelo player, da entrega ao arquivo confirmado: OK.");
    }

    /// <summary>Arrastar cartões: troca com os vizinhos, gravação só ao soltar, desistência e a fila mudando no meio.</summary>
    private static async Task OrderAsync(Dashboard window, string root)
    {
        var hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var queue = (DownloadQueue)typeof(Dashboard).GetField("queue", hidden)!.GetValue(window)!;
        var drag = (CardDrag)typeof(Dashboard).GetField("drag", hidden)!.GetValue(window)!;
        void Refresh() => typeof(Dashboard).GetMethod("Refresh", hidden)!.Invoke(window, null);
        var list = (System.Windows.Controls.ListBox)window.FindName("TransferList");
        // Torrents parados: não usam rede e chegam para a lista precisar rolar.
        queue.Configure(3, false);
        var added = queue.AddBatch(Enumerable.Range(1, 9).Select(i => $"magnet:?xt=urn:btih:{i:x40}&dn=ordem{i}"), Path.Combine(root, "ordem"), 1);
        Refresh();
        Guid[] Shown() => list.Items.OfType<TransferRow>().Select(row => row.Entry.Id).ToArray();
        Guid[] Saved() => JsonSerializer.Deserialize<Transfer[]>(File.ReadAllText(Path.Combine(root, "state", "queue.json")))!.Where(item => !item.Pending).Select(item => item.Id).ToArray();
        var before = Shown();
        list.ScrollIntoView(list.Items[0]);
        list.UpdateLayout();
        System.Windows.Controls.ListBoxItem Item(int at) => (System.Windows.Controls.ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(at);
        double Y(int at) { list.UpdateLayout(); return Item(at).TranslatePoint(default, list).Y; }
        var first = (TransferRow)list.Items[0]!;
        double top = Y(0), second = Item(1).ActualHeight;
        if (!drag.Begin(first, 60)) throw new Exception("Arrastar não começou.");
        drag.Follow(60 + second / 2 - 4);
        if (list.Items.IndexOf(first) != 0) throw new Exception("Trocou de lugar cedo demais.");
        drag.Follow(60 + second * .75);
        if (list.Items.IndexOf(first) != 1 || Math.Abs(Y(1) - top - second * .75) > 1.5) throw new Exception($"O cartão não acompanhou o mouse: {list.Items.IndexOf(first)} {Y(1)}");
        Refresh();
        if (list.Items.IndexOf(first) != 1 || !Saved().SequenceEqual(before)) throw new Exception("A ordem mudou antes de soltar.");
        drag.End(false);
        if (!Shown().SequenceEqual(before) || !Saved().SequenceEqual(before)) throw new Exception("Desistir não devolveu a ordem.");
        drag.Begin(first, 60);
        drag.Follow(60 + second * .75);
        drag.End(true);
        var swapped = before.ToArray();
        (swapped[0], swapped[1]) = (swapped[1], swapped[0]);
        if (!Shown().SequenceEqual(swapped) || !Saved().SequenceEqual(swapped)) throw new Exception("A nova ordem não ficou guardada.");
        // Segurar perto da borda rola a lista até o fim; o cartão vai junto.
        drag.Begin(first, Y(1) + 30);
        for (var i = 0; i < 400 && list.Items.IndexOf(first) != before.Length - 1; i++) drag.Follow(list.ActualHeight - 4);
        queue.Remove(added[3]);
        drag.End(true);
        if (Shown()[^1] != before[0] || Shown().Length != before.Length - 1 || !Saved().SequenceEqual(Shown())) throw new Exception("Arrastar até o fim da lista.");
        // Alt + seta para cima, com a lista filtrada: a posição é relativa ao vizinho que aparece.
        typeof(Dashboard).GetMethod("MoveByKeyboard", hidden)!.Invoke(window, [Item(before.Length - 2), first, -1]);
        if (Shown()[^2] != before[0] || !Saved().SequenceEqual(Shown())) throw new Exception("Mover pelo teclado.");
        foreach (var id in added.Where(id => id != added[3])) queue.Remove(id);
        queue.Move(before[0], before[1], false);
        queue.Configure(3, true);
        Refresh();
        if (!Shown().SequenceEqual(before[..^9])) throw new Exception("Ordem original.");
        Console.WriteLine("Arrastar cartões: vizinhos, rolagem na borda, desistência, item removido no meio, teclado e gravação: OK.");
    }

    /// <summary>Envio ao celular: endereço sorteado, só o arquivo escolhido, retomada e fim do acesso ao fechar. Só 127.0.0.1.</summary>
    private static async Task PhoneAsync(string root)
    {
        var file = Path.Combine(root, "Vídeo <de> teste.mp4".Replace("<", "(").Replace(">", ")"));
        var data = new byte[3_000_000];
        new Random(7).NextBytes(data);
        File.WriteAllBytes(file, data);
        var dialog = new PhoneDialog(file, System.Net.IPAddress.Loopback);
        dialog.Show();
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var page = await client.GetStringAsync(dialog.Address);
        var link = System.Text.RegularExpressions.Regex.Match(page, "href=\"(baixar/[^\"]+)\"").Groups[1].Value;
        if (link.Length == 0 || !page.Contains("Download") || page.Contains(root)) throw new Exception("Página do celular.");
        var uri = new Uri(dialog.Address);
        foreach (var wrong in new[] { "/", "/" + new string('A', 32) + "/", uri.AbsolutePath + "baixar/1/x", uri.AbsolutePath + "baixar/../../x" })
            if ((await client.GetAsync(new Uri(uri, wrong))).IsSuccessStatusCode) throw new Exception("Endereço errado aceito: " + wrong);
        var part = new HttpRequestMessage(HttpMethod.Get, dialog.Address + link);
        part.Headers.Range = new(1_000_000, 1_000_099);
        if (!(await (await client.SendAsync(part)).Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(data.AsSpan(1_000_000, 100))) throw new Exception("Retomada no celular.");
        var whole = await client.GetAsync(dialog.Address + link);
        if (!(await whole.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(data) || whole.Content.Headers.ContentDisposition?.DispositionType != "attachment") throw new Exception("Arquivo do celular.");
        await UntilAsync(() => ((System.Windows.Controls.TextBlock)dialog.FindName("State")).Text.StartsWith("Sent"));
        var address = dialog.Address;
        dialog.Close();
        try { await client.GetStringAsync(address); throw new Exception("O endereço continuou aberto."); }
        catch (HttpRequestException) { }
        File.Delete(file);
        Console.WriteLine("Envio ao celular: página, endereço secreto, retomada, conteúdo e encerramento: OK.");
    }

    /// <summary>Player: áudio e imagem gerados aqui e, com RBDM_MEDIA, todos os arquivos daquela pasta. Sem som.</summary>
    private static async Task PlayerAsync(string root)
    {
        PlayerEngine.Silent = true;
        var folder = Directory.CreateDirectory(Path.Combine(root, "midia")).FullName;
        var wave = Path.Combine(folder, "faixa 2.wav");
        using (var writer = new BinaryWriter(File.Create(wave)))
        {
            const int rate = 8000, seconds = 6;
            writer.Write("RIFF"u8); writer.Write(36 + rate * seconds * 2); writer.Write("WAVEfmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(rate * seconds * 2);
            for (var i = 0; i < rate * seconds; i++) writer.Write((short)(8000 * Math.Sin(i * .3)));
        }
        File.Copy(wave, Path.Combine(folder, "faixa 10.wav"));
        File.WriteAllText(Path.Combine(folder, "leia.txt"), "x");
        using (var picture = new Bitmap(64, 48)) picture.Save(Path.Combine(folder, "capa.png"));
        if (string.Join("|", MediaFiles.In(folder).Select(item => item.Title)) != "faixa 2.wav|faixa 10.wav" || MediaFiles.Of(folder) != MediaKind.Audio) throw new Exception("Ordem da pasta no player.");
        var window = new PlayerWindow();
        window.Open(MediaFiles.In(folder), 0);
        await UntilAsync(() => window.Report() is { State: LibVLCSharp.Shared.VLCState.Playing, Length: > 5000, Time: > 200 });
        if (Environment.GetEnvironmentVariable("RBDM_RENDER_LOOK") is { } target)
        {
            // Só para a tela do manual: em português.
            var language = UserSettings.Current.Language;
            Ui.Language("pt-BR");
            window.Open(MediaFiles.In(folder), 0);
            await Task.Delay(2200);
            Picture((System.Windows.FrameworkElement)window.Content, Path.Combine(target, "player-audio.png"));
            Ui.Language(language);
        }
        if (!((System.Windows.UIElement)window.FindName("Sound")).IsVisible) throw new Exception("Mostrador de áudio.");
        await SizesAsync(window);
        window.Open([new("capa.png", Path.Combine(folder, "capa.png"), MediaKind.Image)], 0);
        await UntilAsync(() => window.ShowsPicture);
        File.WriteAllBytes(Path.Combine(folder, "quebrado.mp4"), new byte[5000]);
        window.Open([new("quebrado.mp4", Path.Combine(folder, "quebrado.mp4"), MediaKind.Video)], 0);
        await UntilAsync(() => window.HasTrouble);
        if (Environment.GetEnvironmentVariable("RBDM_MEDIA") is { Length: > 0 } samples)
        {
            var bad = new List<string>();
            foreach (var path in Directory.GetFiles(samples).Order())
            {
                var kind = MediaFiles.Kind(path);
                window.Open([new(Path.GetFileName(path), path, kind)], 0);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                bool Good() => kind == MediaKind.Image && window.ShowsPicture || window.Report() is var now && now.State is (LibVLCSharp.Shared.VLCState.Playing or LibVLCSharp.Shared.VLCState.Paused) && (kind == MediaKind.Audio ? now.Time > 200 : now.Width > 0);
                while (!Good() && !window.HasTrouble && watch.Elapsed < TimeSpan.FromSeconds(6)) await Task.Delay(30);
                if (!Good()) bad.Add(Path.GetFileName(path) + " " + window.Report() + " " + ((System.Windows.Controls.TextBlock)window.FindName("TroubleText")).Text);
                Console.WriteLine($"  {Path.GetFileName(path)}: {(Good() ? "abre" : "NÃO ABRE")} em {watch.ElapsedMilliseconds} ms");
            }
            // Janela de verdade, com a área de vídeo que o WPF não desenha: normal, tela cheia e imagem.
            if (Environment.GetEnvironmentVariable("RBDM_RENDER_LOOK") is { } gallery)
                foreach (var (sample, name, full) in new[] { ("h264.mp4", "player-video", false), ("h264.mp4", "player-cheia", true), ("i.jpg", "player-imagem", false) })
                {
                    if (!File.Exists(Path.Combine(samples, sample))) continue;
                    window.Open([new(sample, Path.Combine(samples, sample), MediaFiles.Kind(sample))], 0);
                    if (full) typeof(PlayerWindow).GetMethod("FullScreen", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [true]);
                    await Task.Delay(1500);
                    var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                    GetWindowRect(handle, out var area);
                    using var shot = new Bitmap(area.Right - area.Left, area.Bottom - area.Top);
                    using (var canvas = Graphics.FromImage(shot)) { var target2 = canvas.GetHdc(); PrintWindow(handle, target2, 2); canvas.ReleaseHdc(target2); }
                    shot.Save(Path.Combine(gallery, name + ".png"));
                    if (full) typeof(PlayerWindow).GetMethod("FullScreen", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [false]);
                }
            if (bad.Count > 0) Console.WriteLine("Formatos sem suporte: " + string.Join(", ", bad));
        }
        await window.FinishAsync();
        window.Close();
        File.Delete(wave);
        Console.WriteLine("Player: áudio, imagem, ordem da pasta, arquivo quebrado e arquivo solto ao fechar: OK.");
    }

    /// <summary>Em qualquer largura, os controles do player ficam inteiros e sem se tocar, e o que sai da barra vai para o menu.</summary>
    private static async Task SizesAsync(PlayerWindow window)
    {
        System.Windows.FrameworkElement Part(string name) => (System.Windows.FrameworkElement)window.FindName(name);
        var speed = (System.Windows.Controls.Button)Part("Speed");
        speed.Content = "0,75×";
        var bar = Part("Bar");
        string[] names = ["Mute", "Volume", "Names", "Previous", "Back", "Play", "Ahead", "Next", "Speed", "Tracks", "Full", "More"];
        foreach (var width in new[] { 440, 500, 546, 620, 694, 700, 860, 994, 1010, 1120, 1700 })
            foreach (var height in new[] { 320, 720 })
            {
                (window.Width, window.Height) = (width, height);
                await Task.Delay(60);
                window.UpdateLayout();
                var parts = names.Select(name => (name, part: Part(name))).Where(item => item.part.IsVisible)
                    .Select(item => (item.name, area: item.part.TransformToAncestor(bar).TransformBounds(new System.Windows.Rect(item.part.RenderSize)))).OrderBy(item => item.area.Left).ToArray();
                if (parts[0].area.Left < 0 || parts[^1].area.Right > bar.ActualWidth) throw new Exception($"Player com {width}: controle cortado.");
                for (var i = 1; i < parts.Length; i++)
                    if (parts[i].area.Left < parts[i - 1].area.Right - .5) throw new Exception($"Player com {width}: {parts[i - 1].name} sobre {parts[i].name}.");
                var play = parts.Single(item => item.name == "Play").area;
                if (Math.Abs(play.Left + play.Width / 2 - bar.ActualWidth / 2) > 1) throw new Exception($"Player com {width}: reproduzir fora do centro.");
                var sound = Part("Sound");
                if (sound.ActualHeight > Part("Theater").ActualHeight || sound.ActualWidth > Part("Theater").ActualWidth) throw new Exception($"Player com {width}x{height}: mostrador cortado.");
                if (speed.IsVisible == window.MoreMenu().Items.OfType<System.Windows.Controls.MenuItem>().Any(item => item.Header is System.Windows.Controls.TextBlock { Text: "Speed" }))
                    throw new Exception($"Player com {width}: velocidade fora da barra e do menu.");
            }
        speed.Content = "1×";
        // Etiqueta do tempo: centrada no ponto apontado e logo acima da barra.
        var tip = (System.Windows.Controls.Primitives.Popup)Part("PeekTip");
        typeof(PlayerWindow).GetField("peeked", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, .5);
        ((System.Windows.Controls.TextBlock)Part("PeekTime")).Text = "1:23";
        tip.IsOpen = true;
        await Task.Delay(80);
        var label = (System.Windows.FrameworkElement)tip.Child;
        var position = Part("Position");
        System.Windows.Point at = label.PointToScreen(new(label.ActualWidth / 2, label.ActualHeight)), top = position.PointToScreen(new(position.ActualWidth / 2, 0));
        tip.IsOpen = false;
        if (Math.Abs(at.X - top.X) > 2 || at.Y > top.Y || top.Y - at.Y > 16) throw new Exception($"Etiqueta do tempo em {at}, barra em {top}.");
        Console.WriteLine("Player de 440 a 1700 de largura: nada cortado nem sobreposto, reproduzir no centro e etiqueta do tempo: OK.");
    }

    /// <summary>Temas, chave Compartilhando, menu do botão direito e lista de conexões, com dados de exemplo. Pode salvar imagens.</summary>
    private static async Task LookAsync(Dashboard window, string root)
    {
        var hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var timer = (System.Windows.Threading.DispatcherTimer)typeof(Dashboard).GetField("timer", hidden)!.GetValue(window)!;
        var list = (System.Windows.Controls.ListBox)window.FindName("TransferList");
        var real = list.ItemsSource;
        // Nas telas do manual, um caminho neutro no lugar da pasta temporária desta conta.
        var folder = Environment.GetEnvironmentVariable("RBDM_RENDER_LOOK") is null ? Path.Combine(root, "exemplo") : @"D:\Downloads";
        const long MB = 1024 * 1024;
        var magnet = new TorrentSelection(new string('a', 40));
        var peers = Enumerable.Range(1, 84).Select(i => new PeerStats($"203.0.113.{i}:{50000 + i}", i % 3 == 0 ? "qBittorrent 5.1" : i % 3 == 1 ? "µTorrent 3.6" : "Transmission 4.1",
            i % 3 == 0, i % 4 == 0, i % 3 == 0 ? 100 : i, i * MB, i * MB / 9, i < 30 ? 900_000 - i * 20_000 : 0, i % 5 == 0 ? 90_000 : 0)).ToArray();
        var parts = Enumerable.Range(0, 8).Select(i => new ConnectionStats(i + 1, "releases.exemplo.com", i * 800 * MB, 800 * MB, (300 + i * 40) * MB, (300 + i * 40) * MB, 50, "Recebendo")).ToArray();
        TransferRow Sample(string name, TransferState state, long done, long? total, TorrentStats? swarm = null, string? error = null, bool seeding = false, ConnectionStats[]? connections = null, bool torrent = false) =>
            new(new Transfer(Guid.NewGuid(), new DownloadRequest(torrent ? "magnet:?xt=urn:btih:" + new string('a', 40) : "https://releases.exemplo.com/" + Uri.EscapeDataString(name), folder, name, Torrent: torrent ? magnet : null),
                state, done, total, name, state == TransferState.Completed ? Path.Combine(folder, name) : null, error,
                connections is null ? null : [new("releases.exemplo.com", done, 8, 0, 50, "Ativa")], connections, Added: DateTimeOffset.Now, Finished: DateTimeOffset.Now, Seeding: seeding) { Swarm = swarm });
        TransferRow[] rows =
        [
            Sample("ubuntu-26.04-desktop-amd64.iso", TransferState.Running, 3900 * MB, 6100 * MB, connections: parts),
            Sample("Sintel (2010) 4K", TransferState.Running, 1800 * MB, 4900 * MB, new("", 84, 28, 120 * MB, 2 * MB) { Connected = peers, Waiting = 41 }, torrent: true),
            Sample("debian-13-netinst.iso", TransferState.Completed, 795 * MB, 795 * MB, new("", 12, 3, 1100 * MB, 3 * MB, true) { Connected = peers[..12] }, seeding: true, torrent: true),
            Sample("Curso de fotografia", TransferState.Completed, 795 * MB, 795 * MB, torrent: true),
            Sample("Aula 07 - Arquitetura de redes.mp4", TransferState.Paused, 412 * MB, 790 * MB),
            Sample("Relatório anual 2026.pdf", TransferState.Completed, 18 * MB, 18 * MB),
            Sample("Fotos da viagem.zip", TransferState.Failed, 1400 * MB, 2000 * MB, error: Ui.T("Falha"))
        ];
        timer.Stop();
        list.ItemsSource = rows;
        window.WindowState = System.Windows.WindowState.Normal;
        (window.Width, window.Height) = (1240, 1000);
        ((System.Windows.UIElement)window.FindName("Empty")).Visibility = System.Windows.Visibility.Collapsed;
        await Task.Delay(300);
        System.Windows.FrameworkElement Line(TransferRow row) => (System.Windows.FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(row);
        static IEnumerable<T> Parts<T>(System.Windows.DependencyObject from) where T : System.Windows.DependencyObject
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(from); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(from, i);
                if (child is T found) yield return found;
                foreach (var deeper in Parts<T>(child)) yield return deeper;
            }
        }
        System.Windows.Media.Color Shade(string key) => ((System.Windows.Media.SolidColorBrush)System.Windows.Application.Current.Resources.MergedDictionaries[^1][key]).Color;
        System.Windows.Media.Color Pill(TransferRow row) => ((System.Windows.Media.SolidColorBrush)Parts<System.Windows.Controls.Border>(Parts<SwitchButton>(Line(row)).Single()).Single(part => part.Name == "Track").Background).Color;
        System.Windows.Controls.Border Off(TransferRow row) => Parts<System.Windows.Controls.Border>(Parts<SwitchButton>(Line(row)).Single()).Single(part => part.Name == "Off");
        foreach (var theme in new[] { Theme.Dark, Theme.Light })
        {
            Theme.Apply(theme);
            await Task.Delay(150);
            if (Theme.IsDark != (theme == Theme.Dark) || ((System.Windows.Controls.RadioButton)window.FindName(Theme.IsDark ? "ThemeDark" : "ThemeLight")).IsChecked != true ||
                ((System.Windows.Media.SolidColorBrush)window.Background).Color != Shade("Canvas")) throw new Exception("Tema " + theme);
            if (Pill(rows[2]) != Shade("Share") || Off(rows[2]).IsVisible || Shade("Share").G <= Math.Max(Shade("Share").R, Shade("Share").B) ||
                Pill(rows[3]) != Shade("Muted") || !Off(rows[3]).IsVisible || Parts<SwitchButton>(Line(rows[1])).Single().IsVisible || Parts<SwitchButton>(Line(rows[5])).Single().IsVisible)
                throw new Exception("Chave Compartilhando no tema " + theme);
        }
        // Reproduzir: o disco toma o lugar da porcentagem; em lista estreita, o nome ganha a largura e a régua desce.
        rows[5].Playable = MediaKind.Video;
        foreach (var width in new[] { 970, 1240 })
        {
            window.Width = width;
            await Task.Delay(150);
            var card = Line(rows[5]);
            var disc = Parts<System.Windows.Controls.Button>(card).Single(button => button.ToolTip as string == "Play");
            var name = Parts<System.Windows.Controls.TextBlock>(card).Single(text => text.Text == rows[5].Title);
            var bar = Parts<DialBar>(Line(rows[0])).Single();
            var below = bar.TranslatePoint(default, Line(rows[0])).Y > 60;
            if (!disc.IsVisible || System.Windows.Automation.AutomationProperties.GetName(disc) != "Play" || below != (width == 970) || width == 970 && bar.ActualWidth < 500 ||
                Parts<System.Windows.Controls.Button>(Line(rows[4])).Any(button => button.IsVisible && button.ToolTip as string == "Play") || name.ActualWidth < 100)
                throw new Exception($"Lista com {width}: disco {disc.IsVisible}, régua {bar.ActualWidth} {below}.");
        }
        rows[5].Playable = MediaKind.None;
        string Menu(TransferRow row) => string.Join("|", window.MenuFor(row).Items.OfType<System.Windows.Controls.MenuItem>().Select(item => item.Header + (item.IsEnabled ? "" : "*")));
        if (Menu(rows[1]) != "Pause|Find more sources|Copy magnet link|Hide item|Cancel download…" ||
            Menu(rows[2]) != "Show in folder|Send to phone…|Find more sources|Turn sharing off|Copy magnet link|Hide item|Remove from list…" ||
            Menu(rows[3]) != "Show in folder|Send to phone…|Find more sources*|Turn sharing on|Copy magnet link|Hide item|Remove from list…" ||
            Menu(rows[4]) != "Resume|Copy download link|Cancel download…") throw new Exception("Menus: " + string.Join(" // ", rows.Select(Menu)));
        // Oculto: só a barra de quem ainda não terminou continua nítida; nome, tamanho e velocidade ficam borrados.
        foreach (var row in rows) row.Update(row.Entry with { Hidden = true }, 1);
        if (!Menu(rows[1]).Contains("Show item")) throw new Exception("Menu do torrent oculto: " + Menu(rows[1]));
        foreach (var width in new[] { 970, 1240 })
        {
            window.Width = width;
            await Task.Delay(150);
            foreach (var row in rows)
            {
                bool Veiled(System.Windows.DependencyObject part)
                {
                    for (var at = part; at != Line(row); at = System.Windows.Media.VisualTreeHelper.GetParent(at))
                        if (at is System.Windows.UIElement { Effect: System.Windows.Media.Effects.BlurEffect }) return true;
                    return false;
                }
                var texts = Parts<System.Windows.Controls.TextBlock>(Line(row)).Where(text => text.IsVisible && (text.Text == row.Title || text.Text == row.AmountText || text.Text != "" && text.Text == row.LiveRate)).ToArray();
                if (Veiled(Parts<DialBar>(Line(row)).Single()) == row.Unfinished || texts.Length < 1 || !texts.All(Veiled)) throw new Exception($"Item oculto com {width}: {row.Title} {row.Status}.");
            }
        }
        foreach (var row in rows) row.Update(row.Entry with { Hidden = false }, 1);
        rows[1].Expanded = true;
        await Task.Delay(300);
        var table = Parts<System.Windows.Controls.ListBox>(Line(rows[1])).Single();
        if (rows[1].Peers.Count != 84 || table.Items.Count != 84 || Parts<System.Windows.Controls.ListBoxItem>(table).Count() is 0 or > 40)
            throw new Exception("Lista de conexões: " + Parts<System.Windows.Controls.ListBoxItem>(table).Count());
        var first = rows[1].Peers[0];
        rows[1].Update(rows[1].Entry with { Swarm = rows[1].Entry.Swarm! with { Peers = 10, Connected = peers[..10] } }, 1);
        if (rows[1].Peers.Count != 10 || rows[1].Peers[0] != first) throw new Exception("Conexões encerradas continuam na lista.");
        rows[1].Update(rows[1].Entry with { Swarm = rows[1].Entry.Swarm! with { Peers = 84, Connected = peers } }, 2);
        rows[1].Expanded = false;
        // Prévia do tema em Configurações: aparece na hora e cancelar devolve o salvo.
        var before = Theme.IsDark;
        var preview = new SettingsDialog(0);
        preview.Show();
        ((System.Windows.Controls.ListBox)preview.FindName("Look")).SelectedIndex = before ? 1 : 2;
        if (Theme.IsDark == before) throw new Exception("Prévia do tema.");
        preview.Close();
        var after = Theme.IsDark;
        Theme.Apply(UserSettings.Current.Theme);
        if (Theme.IsDark != after) throw new Exception("Tema salvo não voltou.");
        Console.WriteLine("Temas ao vivo, chave verde e cinza, menu do botão direito e lista de conexões: OK.");
        if (Environment.GetEnvironmentVariable("RBDM_RENDER_LOOK") is { } target)
        {
            Directory.CreateDirectory(target);
            var language = UserSettings.Current.Language;
            Ui.Language("pt-BR");
            typeof(Dashboard).GetMethod("Refresh", hidden)!.Invoke(window, null);
            list.ItemsSource = rows;
            ((System.Windows.UIElement)window.FindName("Empty")).Visibility = System.Windows.Visibility.Collapsed;
            foreach (var row in rows) row.Update(row.Entry, 3);
            foreach (var (name, value) in new[] { ("Summary", "2 em andamento, restam 46 s"), ("SpeedMetric", "70 MB/s"), ("CountLabel", "7 itens") })
                ((System.Windows.Controls.TextBlock)window.FindName(name)).Text = value;
            var trend = (System.Windows.Shapes.Polyline)window.FindName("Trend");
            trend.Points = new(Enumerable.Range(0, 51).Select(i => new System.Windows.Point(i * 3, 26 - i * .4 + 4 * Math.Sin(i / 3d))));
            trend.Visibility = System.Windows.Visibility.Visible;
            var queue = (DownloadQueue)typeof(Dashboard).GetField("queue", hidden)!.GetValue(window)!;
            foreach (var theme in new[] { Theme.Light, Theme.Dark })
            {
                Theme.Apply(theme);
                async Task Save(System.Windows.Window dialog, string name)
                {
                    dialog.Show();
                    await Task.Delay(350);
                    Picture((System.Windows.FrameworkElement)dialog.Content, Path.Combine(target, $"{name}-{theme}.png"));
                    dialog.Close();
                }
                async Task Board(string name)
                {
                    await Task.Delay(350);
                    Picture((System.Windows.FrameworkElement)window.Content, Path.Combine(target, $"{name}-{theme}.png"));
                }
                rows[3].Playable = MediaKind.Video;
                await Board("principal");
                // Custo dos efeitos com dois downloads animados na tela, em % de um núcleo.
                using (var me = System.Diagnostics.Process.GetCurrentProcess())
                {
                    var spent = me.TotalProcessorTime;
                    await Task.Delay(3000);
                    me.Refresh();
                    Console.WriteLine($"Efeitos na lista ({theme}): {(me.TotalProcessorTime - spent).TotalMilliseconds / 30:0.0}% de um núcleo.");
                }
                rows[3].Playable = MediaKind.None;
                foreach (var row in new[] { rows[0], rows[2], rows[6] }) row.Update(row.Entry with { Hidden = true }, 3);
                rows[0].Expanded = true;
                await Board("ocultos");
                rows[0].Expanded = false;
                foreach (var row in rows) row.Update(row.Entry with { Hidden = false }, 3);
                rows[1].Expanded = true;
                await Board("conexoes");
                rows[1].Expanded = false;
                rows[0].Expanded = true;
                (window.Width, window.Height) = (970, 700);
                await Board("estreita");
                rows[0].Expanded = false;
                (window.Width, window.Height) = (1240, 1000);
                foreach (var section in new[] { "General", "Files", "Pace", "Sharing" })
                {
                    var options = new SettingsDialog(0);
                    options.Loaded += (_, _) => Theme.Apply(theme);
                    ((System.Windows.Controls.RadioButton)options.FindName(section)).IsChecked = true;
                    ((System.Windows.Controls.ComboBox)options.FindName("Locale")).SelectedIndex = 0;
                    await Save(options, "ajustes-" + section);
                    Theme.Apply(theme);
                }
                var send = new PhoneDialog(typeof(Dashboard).Assembly.Location, System.Net.IPAddress.Loopback);
                send.Loaded += (_, _) => send.Dispatcher.InvokeAsync(() => ((System.Windows.Controls.TextBlock)send.FindName("Target")).Text = "Viagem ao litoral.mp4");
                await Save(send, "celular");
                await Save(new PlaylistDialog(queue, "PLexemplo", _ => { }, false), "playlist");
                await Save(new HelpDialog(), "ajuda");
                await Save(new IntegrationDialog(), "navegadores");
                await Save(new NewDownload("https://releases.exemplo.com/ubuntu.iso"), "novo");
                await Save(new ClearDialog(rows.Select(row => row.Entry).ToArray()), "limpar");
                await Save(new RemoveDialog(rows[5].Entry), "remover");
                await Save(new RemoveDialog(rows[0].Entry, true), "cancelar");
                await Save(new CaptureDialog(queue, rows[0].Entry), "confirmar");
                await Save((System.Windows.Window)Activator.CreateInstance(typeof(MessageDialog), hidden, null,
                    [Ui.T("Os downloads em andamento serão pausados e poderão ser retomados após a atualização. Continuar?"), Ui.T("Atualizar agora"), Ui.T("Cancelar")], null)!, "mensagem");
                var menu = window.MenuFor(rows[2]);
                menu.IsOpen = true;
                await Task.Delay(350);
                Picture(menu, Path.Combine(target, $"menu-{theme}.png"));
                menu.IsOpen = false;
                var tray = ((NotifyIcon)typeof(Dashboard).GetField("tray", hidden)!.GetValue(window)!).ContextMenuStrip!;
                tray.Show(0, 0);
                tray.Items[0].Select();
                await Task.Delay(150);
                using (var picture = new Bitmap(tray.Width, tray.Height))
                {
                    tray.DrawToBitmap(picture, new Rectangle(0, 0, tray.Width, tray.Height));
                    picture.Save(Path.Combine(target, $"bandeja-{theme}.png"));
                }
                tray.Close();
            }
            Ui.Language(language);
        }
        Theme.Apply(UserSettings.Current.Theme);
        list.ItemsSource = real;
        timer.Start();
    }

    private static void Picture(System.Windows.FrameworkElement view, string path)
    {
        var bounds = new System.Windows.Rect(0, 0, view.ActualWidth, view.ActualHeight);
        var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(view);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private struct Area { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Area area);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr target, uint flags);

    [System.Runtime.InteropServices.DllImport("advapi32.dll")]
    private static extern int RegOverridePredefKey(IntPtr key, IntPtr replacement);

    /// <summary>Registro de magnet e .torrent dentro de uma chave descartável no lugar de HKEY_CURRENT_USER.</summary>
    private static void CheckRegistration()
    {
        var user = new IntPtr(unchecked((int)0x80000001));
        var sandbox = @"Software\RBDM-teste-" + Guid.NewGuid().ToString("N");
        var methods = typeof(TorrentHandler).GetMethods(BindingFlags.Static | BindingFlags.NonPublic).ToDictionary(m => m.Name + m.GetParameters().Length);
        string? Value(string key, string? name = null) { using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key); return k?.GetValue(name) as string; }
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(sandbox))
        {
            if (RegOverridePredefKey(user, key.Handle.DangerousGetHandle()) != 0) throw new Exception("Chave de teste.");
            try
            {
                const string classes = @"Software\Classes\";
                using (var other = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(classes + "magnet\\shell\\open\\command")) other.SetValue(null, "\"C:\\outro.exe\" \"%1\"");
                using (var other = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(classes + ".torrent")) other.SetValue(null, "Outro.Torrent");
                methods["WriteProgram0"].Invoke(null, null);
                if (Value(classes + @"magnet\shell\open\command")!.Contains("RBDM") || Value(classes + ".torrent") != "Outro.Torrent" ||
                    Value(@"Software\RegisteredApplications", "RBDM") != @"Software\RBDM\Capabilities") throw new Exception("Registro tomou o lugar de outro programa.");
                TorrentHandler.Unregister();
                if (!Value(classes + @"magnet\shell\open\command")!.Contains("outro.exe") || Value(classes + ".torrent") != "Outro.Torrent" ||
                    Value(@"Software\RegisteredApplications", "RBDM") != null) throw new Exception("Remoção mexeu no registro de outro programa.");
                foreach (var name in new[] { "WriteProgram0", "TakeLink0", "TakeFile0" }) methods[name].Invoke(null, null);
                if (!Value(classes + @"magnet\shell\open\command")!.EndsWith("RBDM.exe\" \"%1\"") || Value(classes + "magnet", "URL Protocol") != "" ||
                    Value(classes + ".torrent") != "RBDM.Torrent" || !Value(classes + @"RBDM.Torrent\shell\open\command")!.Contains("RBDM.exe"))
                    throw new Exception("Registro incompleto.");
                TorrentHandler.Unregister();
                if (Value(classes + @"magnet\shell\open\command") != null || Value(classes + ".torrent") != null || Value(classes + @"RBDM.Magnet\shell\open\command") != null)
                    throw new Exception("Sobrou registro depois de remover.");
            }
            finally { RegOverridePredefKey(user, IntPtr.Zero); }
        }
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(sandbox);
        Console.WriteLine("Registro de magnet e .torrent: respeita outro programa, assume e devolve: OK.");
    }

    private static void Press(System.Windows.Controls.Button button) =>
        button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));

    private static void Render(System.Windows.FrameworkElement view, string variable)
    {
        if (Environment.GetEnvironmentVariable(variable) is not { } path) return;
        var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(view);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static Task SendAsync(string url, VideoSelection? video = null) => CommandAsync(new(video == null ? "add" : "video", url, Video: video));

    private static async Task CommandAsync(BrowserCommand command)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = new NamedPipeClientStream(".", BrowserWire.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(deadline.Token);
        await BrowserWire.WriteAsync(client, command, deadline.Token);
        var reply = await BrowserWire.ReadAsync<BrowserReply>(client, deadline.Token);
        if (!reply.Ok) throw new Exception(reply.Message);
    }

    private static async Task UntilAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!ready()) await Task.Delay(40, timeout.Token);
    }
}
