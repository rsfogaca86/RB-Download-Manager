using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Rbdm.Core;

/// <summary>
/// Vídeo salvo pelo player do navegador: a extensão entrega, em ordem, os trechos de imagem e de som que o player da
/// pessoa recebe do YouTube. Não há consulta ao YouTube aqui: só gravação das faixas e junção sem converter.
/// O download aparece na lista desde o começo e acompanha a chegada das partes.
/// </summary>
public static class PlayerCapture
{
    /// <summary>Maior trecho aceito por mensagem.</summary>
    public const int MaxPart = 8 * 1024 * 1024;

    public static string Folder => Path.Combine(Path.GetDirectoryName(BrowserLink.Folder)!, "captura");

    public static bool IsId(string? id) => id != null && Regex.IsMatch(id, @"\A[0-9a-f]{32}\z");

    private static string Home(string id) => IsId(id) ? Path.Combine(Folder, id) : throw new ArgumentException("Captura inválida.");

    // Um vídeo longo chega por até três players ao mesmo tempo: video, video1 e video2 são a mesma faixa, nessa ordem.
    private static string TrackPath(string id, string? track) => track != null && Regex.IsMatch(track, @"\A(video|audio)[12]?\z")
        ? Path.Combine(Home(id), track) : throw new ArgumentException("Faixa inválida.");

    private static string[] Pieces(string id, string track) => new[] { track, track + 1, track + 2 }.Select(name => TrackPath(id, name)).Where(File.Exists).ToArray();

    /// <summary>A faixa inteira para o FFmpeg, sem copiar: ele lê as partes em sequência, como um arquivo só.</summary>
    private static string Whole(string id, string track) => Pieces(id, track) is { Length: > 1 } pieces ? "concat:" + string.Join('|', pieces) : TrackPath(id, track);

    private static long Received(string id, string track) => Pieces(id, track).Sum(Length);

    // Recados entre a ponte, que grava, e o RBDM, que acompanha: um arquivo pequeno na pasta da captura.
    private const string Ready = "pronto", Stopped = "parou", Alive = "vivo";

    /// <summary>Tempo sem nenhum sinal da página até considerar que ela foi fechada.</summary>
    internal static TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(150);

    public static void Open(string id) => Directory.CreateDirectory(Home(id));

    /// <summary>
    /// A página continua aberta e conta quanto já recebeu, com o trecho que ainda está pela metade. Em 4K cada trecho
    /// inteiro tem até 10 MB: só com eles o progresso andaria aos saltos.
    /// </summary>
    public static void Touch(string id, long arrived = 0)
    {
        EnsureWanted(id);
        // Sempre o mesmo tamanho, numa gravação só: o RBDM lê ao mesmo tempo e nunca vê um número pela metade.
        using var file = new FileStream(Path.Combine(Home(id), Alive), FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
        file.Write(System.Text.Encoding.ASCII.GetBytes(Math.Max(0, arrived).ToString("D19", CultureInfo.InvariantCulture)));
    }

    private static long Arrived(string id)
    {
        try
        {
            using var file = new FileStream(Path.Combine(Home(id), Alive), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var text = new byte[19];
            return file.Read(text) == text.Length && long.TryParse(text, CultureInfo.InvariantCulture, out var size) ? size : 0;
        }
        catch (IOException) { return 0; }
    }

    /// <summary>As partes guardadas não servem e recomeçam: todas, ou só as de um dos players (0, 1 ou 2).</summary>
    public static void Reset(string id, string? lane = null)
    {
        EnsureWanted(id);
        foreach (var name in lane is null ? ["", "1", "2"] : new[] { lane == "0" ? "" : lane })
            foreach (var track in new[] { "video", "audio" }) File.Delete(TrackPath(id, track + name));
        Touch(id);
    }

    /// <summary>Todas as partes chegaram. Os tamanhos informados pela página precisam ser os gravados.</summary>
    public static void Finish(string id, long video, long audio)
    {
        EnsureWanted(id);
        if (video <= 0 || audio <= 0 || Received(id, "video") != video || Received(id, "audio") != audio)
            throw new IOException("Um trecho do vídeo se perdeu. Tente de novo.");
        TransferEngine.WriteAtomic(Path.Combine(Home(id), Ready), "");
    }

    /// <summary>Encerra a captura dos dois lados: a ponte recusa as próximas partes e o RBDM para de esperar.</summary>
    public static void Stop(string id, string reason)
    {
        var home = Directory.CreateDirectory(Home(id)).FullName;
        TransferEngine.WriteAtomic(Path.Combine(home, Stopped), reason);
        foreach (var piece in Pieces(id, "video").Concat(Pieces(id, "audio")))
            try { File.Delete(piece); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // CleanLeftovers apaga depois.
    }

    private static string? StopReason(string id)
    {
        try { return File.ReadAllText(Path.Combine(Home(id), Stopped)); }
        catch (IOException) { return null; }
    }

    private static void EnsureWanted(string id)
    {
        if (StopReason(id) is { } reason) throw new IOException(reason);
    }

    private static bool ToolsPending() => YouTube.Tool("ffmpeg.exe") is null || YouTube.Tool("ffprobe.exe") is null ||
        VideoTools.Status().Installing && VideoTools.Missing().Any(tool => tool.Files.Contains("ffmpeg.exe"));

    private static long Length(string path) => new FileInfo(path) is { Exists: true } file ? file.Length : 0;

    /// <summary>Acrescenta um trecho. A posição precisa ser o fim do que já existe: um trecho perdido não passa despercebido.</summary>
    public static void Append(string id, string? track, long offset, byte[] data)
    {
        var path = TrackPath(id, track);
        if (data.Length is 0 or > MaxPart) throw new ArgumentException("O RBDM recebeu um pedaço do vídeo fora do tamanho esperado.");
        EnsureWanted(id);
        Directory.CreateDirectory(Home(id));
        using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (file.Length != offset) throw new IOException("Um trecho do vídeo se perdeu. Tente de novo.");
        file.Position = offset;
        file.Write(data);
    }

    public static void Discard(string id)
    {
        var home = Home(id);
        if (Directory.Exists(home)) Directory.Delete(home, true);
    }

    /// <summary>Junta as duas faixas, conferindo antes que chegaram inteiras.</summary>
    internal static async Task<string> AssembleAsync(DownloadRequest request, string assembled, SourceMeter source,
        ConnectionMeter connection, Action<string, long?, long> report, CancellationToken token)
    {
        var selection = request.Video!;
        selection.Validate();
        var id = selection.Capture!;
        var name = request.FileName!;
        long total = selection.Bytes!.Value, video = selection.VideoBytes!.Value;
        source.Start();
        connection.Start(source.Host, 0, total, 1);
        var status = "Falha";
        try
        {
            source.State = "Recebendo do navegador";
            total = await ReceiveAsync(id, video, total - video, received => { source.Add(received); connection.Add(received); },
                (expected, received) => report(name, expected, received), token);
            report(name, total, total - 1);
            // Instalação nova: o FFmpeg pode ainda estar chegando. O vídeo já está guardado e espera por ele.
            for (var waited = Stopwatch.StartNew(); ToolsPending(); await Task.Delay(500, token))
            {
                source.State = "Preparando o suporte a vídeo";
                if (!VideoTools.Supported || waited.Elapsed > TimeSpan.FromMinutes(20))
                    throw new IOException("O suporte a vídeo ainda não está pronto. Confira a internet e tente de novo: o vídeo já foi recebido.");
            }
            source.State = "Combinando áudio e vídeo";
            string picture = Whole(id, "video"), sound = Whole(id, "audio");
            var ends = await Task.WhenAll(CheckAsync(picture, selection.Height, token), CheckAsync(sound, null, token));
            if (Math.Abs(ends[0] - ends[1]) > 3) throw new IOException(Damaged);
            var output = Path.Combine(Path.GetDirectoryName(assembled)!, "video." + selection.Ext);
            await YouTube.MergeAsync(picture, sound, output, token);
            if (!File.Exists(output) || new FileInfo(output).Length == 0) throw new IOException("Arquivo de vídeo incompleto.");
            File.Move(output, assembled, true);
            status = source.State = "Concluído";
        }
        catch { source.State = token.IsCancellationRequested ? "Pausado" : "Falha"; throw; }
        finally { source.Stop(); connection.Stop(token.IsCancellationRequested ? "Pausada" : status == "Falha" ? status : "Concluída"); }
        // As partes ficam até o arquivo ser entregue: fechar o RBDM antes de confirmar não perde o vídeo.
        return name;
    }

    /// <summary>
    /// Acompanha as partes que a ponte grava até a página avisar que terminou. Os tamanhos informados no começo são
    /// estimativas. Devolve o total recebido. Pausar só deixa de acompanhar: a página continua entregando.
    /// </summary>
    private static async Task<long> ReceiveAsync(string id, long video, long audio, Action<long> add, Action<long, long> report, CancellationToken token)
    {
        var home = Home(id);
        long before = Received(id, "video") + Received(id, "audio");
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (StopReason(id) is { } reason) throw new IOException(reason);
            if (!Directory.Exists(home)) throw new IOException("As partes do vídeo não existem mais. Baixe de novo pela página do vídeo.");
            var ready = File.Exists(Path.Combine(home, Ready));
            // Só o que está gravado vale para terminar. O avisado pela página serve para mostrar o andamento.
            long seen = Received(id, "video"), heard = Received(id, "audio"), now = Math.Max(seen + heard, Arrived(id));
            if (now > before) add(now - before);
            before = now;
            if (ready && seen > 0 && heard > 0 || seen == video && heard == audio) return seen + heard;
            report(Math.Max(video + audio, now + 1), now);
            var last = Directory.GetFiles(home).Append(home).Max(File.GetLastWriteTimeUtc);
            if (DateTime.UtcNow - last > Patience)
                throw new IOException("O download ficou incompleto: a página do vídeo foi fechada. Abra o vídeo e baixe de novo.");
            await Task.Delay(200, token);
        }
    }

    private const string Damaged = "O vídeo salvo pelo player veio com partes faltando. Baixe de novo pela página do vídeo.";

    /// <summary>
    /// Lê a faixa inteira antes de entregar: altura pedida, início no zero, tempo sempre para a frente e sem buracos.
    /// Devolve o tempo final. É o que garante que nenhum trecho se perdeu ou se repetiu.
    /// </summary>
    private static async Task<double> CheckAsync(string track, int? height, CancellationToken token)
    {
        var start = new ProcessStartInfo(YouTube.Tool("ffprobe.exe") ?? throw new IOException("FFmpeg indisponível."))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "-v", "quiet", "-show_entries", "stream=height:packet=pts_time,dts_time", "-of", "compact", track })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Não foi possível conferir o vídeo.");
        try
        {
            double last = -1, end = 0;
            var found = height is null;
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                var fields = line.Split('|').Select(part => part.Split('=', 2)).Where(part => part.Length == 2).ToDictionary(part => part[0], part => part[1]);
                double? Time(string name) => double.TryParse(fields.GetValueOrDefault(name), CultureInfo.InvariantCulture, out var value) ? value : null;
                if (line.StartsWith("stream|")) { found |= Time("height") == height; continue; }
                if ((Time("dts_time") ?? Time("pts_time")) is not { } now) continue;
                if (last < 0 ? now > 1.5 : now < last - .001 || now > last + (height is null ? .5 : 6)) throw new IOException(Damaged);
                last = now;
                end = Math.Max(end, Time("pts_time") ?? now);
            }
            await process.WaitForExitAsync(token);
            return process.ExitCode == 0 && found && last >= 0 ? end : throw new IOException(Damaged);
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    /// <summary>Apaga capturas abandonadas (aba fechada no meio). Um dia dá folga a vídeos longos e a itens pausados.</summary>
    public static void CleanLeftovers()
    {
        try
        {
            foreach (var home in Directory.Exists(Folder) ? Directory.GetDirectories(Folder) : [])
                if (IsId(Path.GetFileName(home)) && Directory.GetFiles(home).Append(home)
                    .All(path => DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromDays(1))) Directory.Delete(home, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
