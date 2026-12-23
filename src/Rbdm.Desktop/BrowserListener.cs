using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Rbdm.Core;

namespace Rbdm.Desktop;

internal static class BrowserListener
{
    public static async Task ListenAsync(DownloadQueue queue, Action<Guid?> restore, Action<string> playlist, CancellationToken token)
    {
        var handlers = new List<Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var pipe = new NamedPipeServerStream(BrowserWire.PipeName, PipeDirection.InOut, 8,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await pipe.WaitForConnectionAsync(token); }
                catch { pipe.Dispose(); throw; }
                handlers.RemoveAll(task => task.IsCompleted);
                handlers.Add(HandleAsync(pipe, queue, restore, playlist, token));
                if (handlers.Count >= 7)
                    await Task.WhenAny(handlers);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { await Task.WhenAll(handlers); }
    }

    private static async Task HandleAsync(NamedPipeServerStream pipe, DownloadQueue queue, Action<Guid?> restore,
        Action<string> playlist, CancellationToken token)
    {
        using (pipe)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(18));
            BrowserReply reply;
            try
            {
                var message = await BrowserWire.ReadAsync<BrowserCommand>(pipe, deadline.Token);
                if (message.Command == "show")
                    restore(null);
                // Só na memória. Uma escolha feita sem conta também encerra a sessão anterior.
                if (message.Command is "video" or "playlist")
                    YouTube.Session = YouTubeSession.From(message.Session);
                reply = message.Command switch
                {
                    "show" => new(true, "Janela solicitada."),
                    "ping" => new(true, $"RBDM {App.CurrentVersion} conectado."),
                    "prepare" => PrepareVideo(),
                    "video" when message is { Url: not null, Video: not null } => await AddAsync(message, queue, restore, deadline.Token),
                    "add" when message.Automatic == true && AltClickWatcher.Take(message.Client) => BrowserReply.Bypassed,
                    "add" when message.Url is not null => await AddAsync(message, queue, restore, deadline.Token),
                    "playlist" when YouTube.PlaylistId(message.Url) is { } list => OpenPlaylist(list, playlist),
                    _ => new(false, "Comando inválido.")
                };
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { reply = new(false, "A consulta demorou demais. Continue pelo navegador."); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
                or System.Text.Json.JsonException or ObjectDisposedException or System.Net.Http.HttpRequestException)
            { reply = new(false, ex is ArgumentException or IOException ? ex.Message : "Não foi possível enviar para o RBDM."); }
            try { await BrowserWire.WriteAsync(pipe, reply, deadline.Token); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
    }

    private static BrowserReply OpenPlaylist(string list, Action<string> playlist)
    {
        playlist(list);
        return new(true, "Escolha os vídeos da playlist no RBDM.");
    }

    private static BrowserReply PrepareVideo()
    {
        VideoSupport.Start();
        return new(true, "Preparando o suporte a vídeo.");
    }

    private static async Task<BrowserReply> AddAsync(BrowserCommand message, DownloadQueue queue, Action<Guid?> restore, CancellationToken token)
    {
        var name = message.FileName;
        var video = message.Command == "video" ? message.Video : null;
        if (video != null)
        {
            video.Validate();
            var title = DownloadRequest.CleanName((name ?? "Vídeo").Replace('/', '-').Replace('\\', '-'));
            name = $"{title[..Math.Min(125, title.Length)]} - {video.Height}p{(video.Premium ? " Premium" : "")}.{video.Ext}";
        }
        var id = await queue.CaptureAsync(new DownloadRequest(message.Url!, DownloadsFolder(), name,
            Connections: UserSettings.Current.Connections, ExpectedSize: video?.Bytes ?? message.Size, Video: video), token, UserSettings.Current.Categorize);
        restore(id);
        return new BrowserReply(true, "Confirme o arquivo e a pasta no RBDM.");
    }

    public static string DefaultFolder => Path.Combine(SystemDownloads(), "RBDM Downloads");

    public static string DownloadsFolder()
    {
        var settings = UserSettings.Current;
        var root = settings.Folder.Length == 0 ? DefaultFolder : settings.Folder;
        if (settings.Categorize) return DownloadFolders.Prepare(root);
        return Directory.CreateDirectory(root).FullName;
    }

    private static string SystemDownloads()
    {
        if (Environment.GetEnvironmentVariable("RBDM_DOWNLOAD_DIR") is { } folderOverride &&
            Path.IsPathFullyQualified(folderOverride))
            return folderOverride;
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        var result = SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var path);
        try
        {
            return result == 0 && Marshal.PtrToStringUni(path) is { } folder ? folder :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid folderId, uint flags, IntPtr token, out IntPtr path);
}
