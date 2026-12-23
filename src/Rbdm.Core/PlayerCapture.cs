using System.Text.RegularExpressions;

namespace Rbdm.Core;

/// <summary>
/// Vídeo salvo pelo player do navegador: a extensão entrega, em ordem, os trechos de imagem e de som que o player da
/// pessoa recebeu ao tocar o vídeo. Não há consulta ao YouTube aqui: só gravação das faixas e junção sem converter.
/// </summary>
public static class PlayerCapture
{
    /// <summary>Maior trecho aceito por mensagem.</summary>
    public const int MaxPart = 8 * 1024 * 1024;

    public static string Folder => Path.Combine(Path.GetDirectoryName(BrowserLink.Folder)!, "captura");

    public static bool IsId(string? id) => id != null && Regex.IsMatch(id, @"\A[0-9a-f]{32}\z");

    private static string Home(string id) => IsId(id) ? Path.Combine(Folder, id) : throw new ArgumentException("Captura inválida.");

    private static string TrackPath(string id, string? track) => track is "video" or "audio"
        ? Path.Combine(Home(id), track) : throw new ArgumentException("Faixa inválida.");

    /// <summary>Acrescenta um trecho. A posição precisa ser o fim do que já existe: um trecho perdido não passa despercebido.</summary>
    public static void Append(string id, string? track, long offset, byte[] data)
    {
        var path = TrackPath(id, track);
        if (data.Length is 0 or > MaxPart) throw new ArgumentException("Trecho inválido.");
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
        string picture = TrackPath(id, "video"), sound = TrackPath(id, "audio");
        var name = request.FileName!;
        long total = selection.Bytes!.Value, video = selection.VideoBytes!.Value;
        source.Start();
        connection.Start(source.Host, 0, total, 1);
        var status = "Falha";
        try
        {
            source.State = "Combinando áudio e vídeo";
            if (!File.Exists(picture) || !File.Exists(sound))
                throw new IOException("As partes salvas pelo player não existem mais. Baixe de novo pela página do vídeo.");
            if (new FileInfo(picture).Length != video || new FileInfo(sound).Length != total - video)
                throw new IOException("O vídeo salvo pelo player ficou incompleto. Baixe de novo pela página do vídeo.");
            source.Add(total);
            connection.Add(total);
            report(name, total, Math.Max(0, total - 1));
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
