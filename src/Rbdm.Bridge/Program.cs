using System.IO.Pipes;
using System.Runtime.InteropServices;
using Rbdm.Core;

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
var input = Console.OpenStandardInput();
var output = Console.OpenStandardOutput();
try
{
    var command = await BrowserWire.ReadAsync<BrowserCommand>(input, deadline.Token);
    if (command.Command == "version")
    {
        // Responde sem abrir o RBDM: a extensão usa a versão para se recarregar depois de uma atualização.
        var version = typeof(BrowserWire).Assembly.GetName().Version!.ToString(3);
        await BrowserWire.WriteAsync(output, new BrowserReply(true, version), CancellationToken.None);
        return;
    }
    if (command is { Command: "checkin" or "checkout", Client: { } browser, ClientVersion: { } running })
    {
        // A extensão se apresenta: fica registrado quem está ativo e com qual versão. Também não abre o RBDM.
        BrowserLink.Record(browser, BrowserLink.CallerId(args) ?? throw new IOException("Origem desconhecida."), running,
            left: command.Command == "checkout");
        await BrowserWire.WriteAsync(output, new BrowserReply(true, typeof(BrowserWire).Assembly.GetName().Version!.ToString(3),
            Order: BrowserLink.Pending(browser)), CancellationToken.None);
        return;
    }
    var receiving = false;
    while (command is { Command: "capturePart" or "captureReset" or "captureWait" or "captureDone" or "captureDrop", Capture: { } capture })
    {
        // Trechos do vídeo que o player da pessoa recebe. Vão direto para a pasta temporária, sem abrir o RBDM.
        // A extensão deixa a conexão aberta enquanto o vídeo chega: abrir a ponte a cada trecho limitava a velocidade.
        receiving = true;
        BrowserReply saved = new(true, "Trecho salvo.");
        try
        {
            switch (command.Command)
            {
                case "captureDrop": PlayerCapture.Stop(capture, "O download foi interrompido na página do vídeo."); break;
                case "captureReset": PlayerCapture.Reset(capture, command.Track); break;
                case "captureWait": PlayerCapture.Touch(capture, command.Size ?? 0); break;
                case "captureDone": PlayerCapture.Finish(capture, command.Size ?? 0, command.Offset ?? 0); break;
                default: PlayerCapture.Append(capture, command.Track, command.Offset ?? -1, command.Data ?? []); break;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        { saved = new(false, ex is UnauthorizedAccessException ? "Sem acesso à pasta temporária do RBDM." : ex.Message); }
        await BrowserWire.WriteAsync(output, saved, CancellationToken.None);
        try { command = await BrowserWire.ReadAsync<BrowserCommand>(input, CancellationToken.None); }
        catch (EndOfStreamException) { return; }
    }
    if (receiving) return;
    if (command is { Command: "formats", Url: not null })
    {
        BrowserReply result;
        if (!VideoTools.Supported)
        {
            await BrowserWire.WriteAsync(output, new BrowserReply(false, "O download de vídeos precisa do Windows 64 bits."), CancellationToken.None);
            return;
        }
        if (VideoTools.Missing().Length > 0)
        {
            // O RBDM baixa as ferramentas em segundo plano; a extensão tenta de novo sozinha enquanto isso.
            var status = VideoTools.Status();
            if (!status.Installing) await RequestPrepareAsync(deadline.Token);
            if (!YouTube.ToolsFound)
            {
                var text = status.Error is { } error && !status.Installing
                    ? "Preparando o suporte a vídeo… nova tentativa em andamento (" + error + ")"
                    : $"Preparando o suporte a vídeo do RBDM… {status.Percent}%. Só acontece na primeira vez.";
                await BrowserWire.WriteAsync(output, new BrowserReply(false, text, Pending: true), CancellationToken.None);
                return;
            }
        }
        YouTube.Session = YouTubeSession.From(command.Session);
        try { result = await YouTube.FormatsAsync(command.Url, deadline.Token); }
        catch (Exception ex) { result = new(false, ex is IOException or ArgumentException ? ex.Message :
            "Não foi possível consultar os formatos. Tente novamente."); }
        await BrowserWire.WriteAsync(output, result, CancellationToken.None);
        return;
    }
    if (command is { Command: "add" or "torrent", Automatic: true } && BypassClick.AltDown)
    {
        await BrowserWire.WriteAsync(output, BrowserReply.Bypassed, CancellationToken.None);
        return;
    }
    using var client = new NamedPipeClientStream(".", BrowserWire.PipeName, PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    try { await client.ConnectAsync(450, deadline.Token); }
    catch (TimeoutException) when (command.Command is "ping" or "add" or "torrent" or "video" or "playlist")
    {
        DesktopLauncher.Start(command.Command != "ping");
        await client.ConnectAsync(6500, deadline.Token);
    }
    if (command.Command is "add" or "torrent" or "video" or "playlist")
        DesktopLauncher.GrantForeground(client);
    await BrowserWire.WriteAsync(client, command, deadline.Token);
    var reply = await BrowserWire.ReadAsync<BrowserReply>(client, deadline.Token);
    await BrowserWire.WriteAsync(output, reply, deadline.Token);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"RBDM Native Messaging: {ex.GetType().Name} (0x{ex.HResult:X8}).");
    try
    {
        await BrowserWire.WriteAsync(output, new BrowserReply(false,
            "Abra o RB Download Manager e confira a integração do navegador."), CancellationToken.None);
    }
    catch (IOException) { }
}

static async Task RequestPrepareAsync(CancellationToken token)
{
    try
    {
        using var pipe = new NamedPipeClientStream(".", BrowserWire.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(450, token); }
        catch (TimeoutException)
        {
            DesktopLauncher.Start(true);
            await pipe.ConnectAsync(6500, token);
        }
        await BrowserWire.WriteAsync(pipe, new BrowserCommand("prepare"), token);
        await BrowserWire.ReadAsync<BrowserReply>(pipe, token);
    }
    catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException) { }
}

internal static class DesktopLauncher
{
    public static void GrantForeground(NamedPipeClientStream pipe)
    {
        // Windows can decline the handoff. The prompt also sets Topmost until input.
        if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) && pid != 0 && pid != uint.MaxValue)
            AllowSetForegroundWindow(pid);
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint pid);

    public static void Start(bool background)
    {
        var app = Path.Combine(AppContext.BaseDirectory, "RBDM.exe");
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        // Native hosts can be placed in a browser job that is terminated when messaging ends.
        const uint breakawayFromJob = 0x01000000;
        if (!CreateProcess(app, background ? $"\"{app}\" --background" : null, IntPtr.Zero, IntPtr.Zero, false, breakawayFromJob, IntPtr.Zero,
            AppContext.BaseDirectory, ref startup, out var process))
            throw new IOException("Não foi possível iniciar o RBDM.");
        CloseHandle(process.Process);
        CloseHandle(process.Thread);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string application, string? commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string currentDirectory,
        ref StartupInfo startup, out ProcessInfo process);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public ushort ShowWindow, ReservedSize;
        public IntPtr ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }
}
