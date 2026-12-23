using System.Diagnostics;
using System.IO;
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

    private static async Task CheckAsync(Dashboard window, string root, string[] args)
    {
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
        foreach (var cat in new[] { "Documentos", "PDFs", "Musicas", "Videos", "Programas" })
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
        await UntilAsync(() => Listed() is { Missing: true, Status: "Deleted", TitleBrush: "#AD3424", CanAct: false });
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
        await SendAsync(server.Urls.Single() + "/active.bin");
        await UntilAsync(() => Capture() != null);
        Click(Capture()!, "Confirm");
        passed = true;
        menu[2].PerformClick();
    }

    private static async Task SendAsync(string url, VideoSelection? video = null)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = new NamedPipeClientStream(".", BrowserWire.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(deadline.Token);
        await BrowserWire.WriteAsync(client, new BrowserCommand(video == null ? "add" : "video", url, Video: video), deadline.Token);
        var reply = await BrowserWire.ReadAsync<BrowserReply>(client, deadline.Token);
        if (!reply.Ok) throw new Exception(reply.Message);
    }

    private static async Task UntilAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!ready()) await Task.Delay(40, timeout.Token);
    }
}
