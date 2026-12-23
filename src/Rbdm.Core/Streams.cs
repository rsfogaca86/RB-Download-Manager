using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rbdm.Core;

/// <summary>O que o manifesto oferece: as resoluções (lado menor), a duração e se é transmissão ao vivo.</summary>
public sealed record StreamInfo(int[] Heights, int? Seconds, bool Live);

/// <summary>
/// Vídeos em partes: HLS (.m3u8) e DASH (.mpd). O yt-dlp lê só o manifesto informado, sem extratores de sites,
/// cookies ou sessão do navegador, e o FFmpeg entrega um MP4. Conteúdo com DRM é recusado.
/// </summary>
public static class Streams
{
    private const string LiveMessage = "Aguarde o fim da transmissão ao vivo.";
    // Áudio em português quando houver faixas separadas; depois a faixa padrão do vídeo.
    private const string Format = "bv*+ba[language=pt-BR]/bv*+ba[language~='^(pt|por)']/bv*+ba/b/bv*/ba";
    private static readonly string[] CommonNames =
        ["master", "index", "playlist", "manifest", "main", "chunklist", "stream", "prog_index", "video", "hls", "dash"];

    public static bool IsManifest(string? url) => Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) &&
        uri.Scheme is "https" or "http" &&
        Path.GetExtension(uri.AbsolutePath.TrimEnd('/')).ToLowerInvariant() is ".m3u8" or ".mpd";

    public static bool IsManifestType(string? mime) => mime?.ToLowerInvariant() is
        "application/vnd.apple.mpegurl" or "application/x-mpegurl" or "application/dash+xml";

    /// <summary>Nome do MP4. Manifestos costumam se chamar master ou index: nesse caso vale a pasta do endereço.</summary>
    public static string NameFor(string url, string? custom = null)
    {
        string stem;
        if (!string.IsNullOrWhiteSpace(custom))
        {
            stem = DownloadRequest.CleanName(custom);
            if (Path.GetExtension(stem).ToLowerInvariant() is ".mp4" or ".m3u8" or ".mpd")
                stem = Path.GetFileNameWithoutExtension(stem);
        }
        else
            stem = new Uri(url).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse()
                .Select(part => Path.GetFileNameWithoutExtension(DownloadRequest.CleanName(Uri.UnescapeDataString(part))))
                .FirstOrDefault(part => part.Length > 0 && !CommonNames.Contains(part.ToLowerInvariant())) ?? "video";
        return DownloadRequest.CleanName(stem[..Math.Min(150, stem.Length)] + ".mp4");
    }

    private static string Explain(string detail) =>
        detail.Contains("DRM", StringComparison.Ordinal) ? "Este vídeo tem proteção DRM e não pode ser baixado." :
        Regex.IsMatch(detail, @"HTTP Error 40[13]\b") ? "O servidor recusou o acesso. O link pode ter expirado ou exigir login." :
        Regex.IsMatch(detail, @"HTTP Error 4(04|10)\b") ? "Vídeo não encontrado. Confira se o link expirou." :
        "Não foi possível ler este vídeo. Confira o link e a conexão.";

    public static async Task<StreamInfo> ReadAsync(string url, CancellationToken token)
    {
        var json = "";
        await YouTube.RunAsync(DownloadRequest.ValidateUrl(url), ["--ies", "generic", "--no-playlist", "--dump-single-json",
            "--skip-download"], line => json = line, token, Explain);
        using var data = JsonDocument.Parse(json);
        if (data.RootElement.ValueKind != JsonValueKind.Object) throw new IOException(Explain(""));
        return Read(data.RootElement);
    }

    public static StreamInfo Read(JsonElement info)
    {
        static int Number(JsonElement e, string field) =>
            e.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.Number ? (int)Math.Round(v.GetDouble()) : 0;
        var heights = new SortedSet<int>();
        if (info.TryGetProperty("formats", out var formats) && formats.ValueKind == JsonValueKind.Array)
            foreach (var format in formats.EnumerateArray())
                if (Math.Min(Number(format, "width"), Number(format, "height")) is > 0 and <= 16384 and var size &&
                    !(format.TryGetProperty("has_drm", out var drm) && drm.ValueKind == JsonValueKind.True))
                    heights.Add(size);
        var live = info.TryGetProperty("is_live", out var state) && state.ValueKind == JsonValueKind.True;
        return new(heights.Reverse().ToArray(), Number(info, "duration") is > 0 and var seconds ? seconds : null, live);
    }

    /// <summary>Descreve ao yt-dlp as duas faixas já conhecidas, sem consultar página nenhuma. Ele baixa, retoma e junta.</summary>
    private static string Tracks(string video, string audio) => JsonSerializer.Serialize(new
    {
        id = "video", title = "video", extractor = "rbdm", extractor_key = "Rbdm", _type = "video",
        formats = new object[]
        {
            new { format_id = "v", url = video, ext = "mp4", vcodec = "unknown", acodec = "none", protocol = "https" },
            new { format_id = "a", url = audio, ext = "m4a", vcodec = "none", acodec = "unknown", protocol = "https" }
        }
    });

    internal static async Task<string> DownloadAsync(DownloadRequest request, string assembled, SourceMeter source,
        ConnectionMeter connection, int fragments, Action<string, long?, long> report, CancellationToken token)
    {
        var selection = request.Video ?? VideoSelection.Stream();
        selection.Validate();
        var name = NameFor(request.Url, request.FileName);
        var stem = Path.Combine(Path.GetDirectoryName(assembled)!, "video");
        var path = stem + ".mp4";
        source.State = "Consultando formatos";
        report(name, null, 0);
        try
        {
            var pair = selection.Audio is null ? null : Path.Combine(Path.GetDirectoryName(assembled)!, "faixas.json");
            if (pair is not null) await File.WriteAllTextAsync(pair, Tracks(request.Url, selection.Audio!), token);
            else if ((await ReadAsync(request.Url, token)).Live) throw new IOException(LiveMessage);
            source.State = "Baixando";
            // Ao retomar, o yt-dlp continua das partes que já estão na pasta temporária.
            File.Delete(path);
            var counts = new Dictionary<string, (long Received, long Total)>();
            var status = "Falha";
            source.Start();
            fragments = pair is null ? Math.Clamp(fragments, 1, DownloadRequest.MaxConnections) : 1;
            connection.Start(source.Host, 0, null, fragments);
            try
            {
                await YouTube.RunAsync(request.Url, ["--ies", "generic", "--no-playlist", "--match-filters", "!is_live",
                    "--newline", "--quiet", "--progress", "--progress-delta", "0.4", "--progress-template",
                    "download:RBDM|%(info.format_id)s|%(progress.downloaded_bytes)s|%(progress.total_bytes,progress.total_bytes_estimate)s",
                    "--concurrent-fragments", fragments.ToString(), "--abort-on-unavailable-fragments",
                    .. pair is null ? new[] { "-f", Format, "-S", $"res:{selection.Height},vcodec:h264" } : ["--load-info-json", pair, "-f", "v+a"],
                    "--merge-output-format", "mp4", "--remux-video", "mp4",
                    "-o", stem.Replace("%", "%%") + ".%(ext)s"], line =>
                {
                    var parts = line.Split('|');
                    if (parts.Length < 4 || parts[0] != "RBDM" || !long.TryParse(parts[^2], out var bytes)) return;
                    var id = string.Join('|', parts[1..^2]);
                    var previous = counts.GetValueOrDefault(id);
                    if (bytes < previous.Received) return;
                    var estimate = double.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var total)
                        ? (long)total : 0;
                    counts[id] = (bytes, estimate);
                    source.Add(bytes - previous.Received);
                    connection.Add(bytes - previous.Received);
                    var received = counts.Values.Sum(c => c.Received);
                    // O tamanho é estimado: fica acima do recebido, porque igual significa arquivo pronto.
                    report(name, counts.Values.All(c => c.Total > 0)
                        ? Math.Max(received + 1, counts.Values.Sum(c => c.Total)) : null, received);
                }, token, Explain);
                status = "Concluída";
            }
            finally { source.Stop(); connection.Stop(token.IsCancellationRequested ? "Pausada" : status); }
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new IOException("Arquivo de vídeo incompleto.");
            File.Move(path, assembled, true);
            source.State = "Concluído";
            return name;
        }
        catch { source.State = token.IsCancellationRequested ? "Pausado" : "Falha"; throw; }
    }
}
