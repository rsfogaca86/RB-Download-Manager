using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rbdm.Core;

public sealed record AudioTrack(string Language, bool Original, string Id, string Ext, long? Bytes);

public sealed record VideoSelection(int Height, int Width, int Fps, string Format, string Ext, long? Bytes,
    string? Language = null, long? VideoBytes = null, string? VideoExt = null, bool Premium = false,
    string? Audio = null, string? Capture = null)
{
    /// <summary>Formato escolhido só na hora de baixar: o maior até a altura indicada (itens de playlist).</summary>
    public const string AutoFormat = "auto";

    public static VideoSelection Auto(int maxHeight) => new(maxHeight, maxHeight, 0, AutoFormat, "mp4", null);

    /// <summary>Manifesto HLS ou DASH: a altura é o limite, e o yt-dlp escolhe a faixa.</summary>
    public const string StreamFormat = "stream";

    public static VideoSelection Stream(int maxHeight = 16384) => new(maxHeight, maxHeight, 0, StreamFormat, "mp4", null);

    /// <summary>Imagem e som em endereços separados (Facebook, Instagram): o RBDM baixa os dois e entrega um MP4.</summary>
    public static VideoSelection Pair(string audio) => Stream() with { Audio = DownloadRequest.ValidateUrl(audio) };

    /// <summary>Faixas já entregues pelo player do navegador (<see cref="PlayerCapture"/>): falta só juntar.</summary>
    public const string CaptureFormat = "captured";

    [System.Text.Json.Serialization.JsonIgnore] public bool IsCaptured => Format == CaptureFormat;
    [System.Text.Json.Serialization.JsonIgnore] public bool IsAuto => Format == AutoFormat;
    [System.Text.Json.Serialization.JsonIgnore] public bool IsStream => Format == StreamFormat;

    public void Validate()
    {
        if (Language != null && !Regex.IsMatch(Language, @"\A[a-zA-Z0-9-]{1,35}\z"))
            throw new ArgumentException("Idioma de áudio inválido.");
        if (Audio != null && (!IsStream || DownloadRequest.ValidateUrl(Audio) != Audio))
            throw new ArgumentException("Faixa de áudio inválida.");
        if (IsCaptured != (Capture != null) || IsCaptured && (!PlayerCapture.IsId(Capture) || VideoBytes is not > 0 || !(Bytes > VideoBytes)))
            throw new ArgumentException("Captura de vídeo inválida.");
        if (Height is < 1 or > 16384 || Width is < 1 or > 16384 || Fps is < 0 or > 1000 ||
            Ext is not ("mp4" or "webm" or "mkv") || Format is null ||
            Format is not (AutoFormat or StreamFormat or CaptureFormat) && !Regex.IsMatch(Format, @"\A[0-9]{1,6}(?:-[0-9]{1,3})?(?:\+[0-9]{1,6}(?:-[0-9]{1,3})?)?\z"))
            throw new ArgumentException("Formato de vídeo inválido.");
    }
}

public sealed record PlaylistEntry(string Id, string Title, int? Seconds)
{
    public string Url => "https://www.youtube.com/watch?v=" + Id;
}

public sealed record PlaylistInfo(string Id, string Title, PlaylistEntry[] Entries);

public static class YouTube
{
    /// <summary>Última sessão autorizada pelo usuário. Sem ela, as consultas são anônimas.</summary>
    public static YouTubeSession? Session { get; set; }

    public sealed class SignInRequiredException() : IOException(
        "O YouTube está recusando downloads sem conta nesta rede, em qualquer resolução. Tente mais tarde.");

    public static bool RequiresSignIn(string error) =>
        error.Contains("[youtube]", StringComparison.OrdinalIgnoreCase) &&
        (error.Contains("sign in to confirm", StringComparison.OrdinalIgnoreCase) ||
         error.Contains("login required", StringComparison.OrdinalIgnoreCase));

    /// <summary>Explica a falha com o motivo informado pelo yt-dlp, sem endereços nem caminhos (links assinados, sessão).</summary>
    public static string Explain(string error)
    {
        var reason = error.Split('\n').Select(line => line.Trim())
            .LastOrDefault(line => line.StartsWith("ERROR:", StringComparison.Ordinal))?[6..] ?? "";
        reason = Regex.Replace(reason, @"https?://\S+", "[link]", RegexOptions.IgnoreCase);
        // Caminhos têm espaços ("RBDM Downloads"): corta dali em diante.
        reason = Regex.Replace(reason, @"['""]?[a-z]:[\\/].*", "[arquivo]", RegexOptions.IgnoreCase);
        reason = new string(reason.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (reason.Length > 200) reason = reason[..200].TrimEnd() + "…";
        var lead = reason.Contains("HTTP Error 403", StringComparison.OrdinalIgnoreCase)
            ? "O YouTube mostrou o vídeo, mas recusou a entrega do arquivo."
            : reason.Contains("HTTP Error 429", StringComparison.OrdinalIgnoreCase)
            ? "O YouTube limitou os pedidos desta rede. Aguarde e tente de novo."
            : "O YouTube não entregou o vídeo.";
        return reason.Length == 0 ? lead + " Verifique a conexão e tente de novo." : lead + " Motivo: " + reason;
    }

    public static string Canonical(string value)
    {
        var uri = new Uri(DownloadRequest.ValidateUrl(value));
        if (uri.Scheme != "https" || !uri.IsDefaultPort ||
            uri.Host is not ("www.youtube.com" or "youtube.com" or "m.youtube.com" or "youtu.be"))
            throw new ArgumentException("Link do YouTube inválido.");
        var id = uri.Host == "youtu.be" ? uri.AbsolutePath.Trim('/') :
            uri.AbsolutePath == "/watch" ? uri.Query.TrimStart('?').Split('&').FirstOrDefault(k => k.StartsWith("v="))?[2..] :
            uri.AbsolutePath.StartsWith("/shorts/") ? uri.AbsolutePath[8..] : null;
        if (id == null || !Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{11}\z"))
            throw new ArgumentException("Abra a página de um vídeo do YouTube.");
        return "https://www.youtube.com/watch?v=" + id;
    }

    /// <summary>Maior playlist aceita de uma vez.</summary>
    public const int PlaylistLimit = 500;

    /// <summary>ID da playlist num link do YouTube (watch?v=…&amp;list=… ou playlist?list=…), ou null.</summary>
    public static string? PlaylistId(string? value)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
            uri.Host is not ("www.youtube.com" or "youtube.com" or "m.youtube.com") ||
            uri.AbsolutePath is not ("/watch" or "/playlist"))
            return null;
        var list = uri.Query.TrimStart('?').Split('&').Where(pair => pair.StartsWith("list="))
            .Select(pair => Uri.UnescapeDataString(pair[5..])).FirstOrDefault();
        return list != null && Regex.IsMatch(list, @"\A[A-Za-z0-9_-]{2,64}\z") ? list : null;
    }

    public static string PlaylistUrl(string id) => "https://www.youtube.com/playlist?list=" + id;

    public static async Task<PlaylistInfo> PlaylistAsync(string id, CancellationToken token)
    {
        if (!Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{2,64}\z")) throw new ArgumentException("Playlist do YouTube inválida.");
        string json = "";
        Task QueryAsync(YouTubeSession? account) => RunAsync(PlaylistUrl(id), ["--yes-playlist", "--flat-playlist",
            "--dump-single-json", "--playlist-end", PlaylistLimit.ToString()], line => json = line, token,
            _ => "Playlist indisponível. Confira se ela é pública ou não listada.", account);
        if (Session is { } session)
        {
            try { await QueryAsync(session); }
            catch (IOException) { await QueryAsync(null); }
        }
        else await QueryAsync(null);
        using var data = JsonDocument.Parse(json);
        return ReadPlaylist(id, data.RootElement);
    }

    public static PlaylistInfo ReadPlaylist(string id, JsonElement info)
    {
        static string Text(JsonElement e, string field) =>
            e.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var entries = new List<PlaylistEntry>();
        if (info.TryGetProperty("entries", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var entry in list.EnumerateArray())
            {
                var video = Text(entry, "id");
                var title = Text(entry, "title").Trim();
                // Vídeos privados ou removidos continuam na lista do YouTube, mas não podem ser baixados.
                if (!Regex.IsMatch(video, @"\A[A-Za-z0-9_-]{11}\z") || title is "[Private video]" or "[Deleted video]" ||
                    entries.Any(e => e.Id == video))
                    continue;
                int? seconds = entry.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number
                    ? (int)Math.Round(d.GetDouble()) : null;
                entries.Add(new(video, title.Length == 0 ? video : title, seconds));
                if (entries.Count == PlaylistLimit) break;
            }
        var name = Text(info, "title").Trim();
        return new(id, name.Length == 0 ? "Playlist do YouTube" : name, entries.ToArray());
    }

    /// <summary>Para um item de playlist: a maior resolução até o limite, preferindo MP4; se nenhuma couber, a menor.</summary>
    public static VideoSelection? PickAuto(VideoSelection[] formats, int maxHeight)
    {
        static int Short(VideoSelection f) => Math.Min(f.Width, f.Height);
        return formats.Where(f => Short(f) <= maxHeight).OrderByDescending(Short).ThenBy(f => f.Premium).ThenByDescending(f => f.Ext == "mp4")
                   .FirstOrDefault() ??
               formats.OrderBy(Short).ThenBy(f => f.Premium).ThenByDescending(f => f.Ext == "mp4").FirstOrDefault();
    }

    /// <summary>
    /// Primeiro quadro de uma imagem em PNG, para formatos que o Windows não abre (WebP, AVIF, HEIC).
    /// Nulo quando o FFmpeg ainda não está neste computador ou não reconhece o arquivo.
    /// </summary>
    public static byte[]? PictureAsPng(string path)
    {
        if (Tool("ffmpeg.exe") is not { } tool) return null;
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var part in new[] { "-v", "quiet", "-nostdin", "-protocol_whitelist", "file", "-i", "file:" + path, "-frames:v", "1", "-c:v", "png", "-f", "image2pipe", "-" }) start.ArgumentList.Add(part);
        using var process = Process.Start(start);
        if (process is null) return null;
        // Arquivo malformado não pode prender o processo para sempre.
        using var limit = new Timer(_ => { try { process.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }, null, 20_000, Timeout.Infinite);
        using var png = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(png);
        process.WaitForExit();
        return process.ExitCode == 0 && png.Length > 0 ? png.ToArray() : null;
    }

    internal static string? Tool(string file) =>
        new[] { VideoTools.Folder }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            .Where(Path.IsPathFullyQualified).Select(dir => Path.Combine(dir, file)).FirstOrDefault(File.Exists);

    private static Task RunAsync(string url, string[] options, Action<string> line, CancellationToken token,
        YouTubeSession? session) => RunAsync(Canonical(url), ["--no-playlist", .. options], line, token, null, session);

    /// <summary>Executa o yt-dlp. A sessão só pode acompanhar endereços do YouTube montados aqui.</summary>
    internal static async Task RunAsync(string target, string[] options, Action<string> line, CancellationToken token,
        Func<string, string>? explain, YouTubeSession? session = null)
    {
        if (session != null && !target.StartsWith("https://www.youtube.com/", StringComparison.Ordinal))
            throw new ArgumentException("A sessão vale só para o YouTube.");
        const string preparing = "O RBDM está preparando o suporte a vídeo. Tente de novo em instantes.";
        var exe = Tool("yt-dlp.exe") ?? throw new IOException(preparing);
        var ffmpeg = Tool("ffmpeg.exe") ?? throw new IOException(preparing);
        var node = Tool("node.exe") ?? throw new IOException(preparing);
        var start = new ProcessStartInfo(exe) {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        // O yt-dlp percorre o PATH e para se achar um atalho de pasta que o Windows não deixa atravessar (WinError 448). Isso
        // acontece com o RBDM aberto pelo instalador, que passa essa proteção adiante. Os programas já vão com caminho completo.
        start.Environment["PATH"] = string.Join(Path.PathSeparator, Path.GetDirectoryName(ffmpeg), Environment.SystemDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        foreach (var arg in new[] { "--ignore-config", "--no-plugin-dirs", "--no-cache-dir",
            "--encoding", "utf-8", "--js-runtimes", "node:" + node, "--ffmpeg-location", ffmpeg,
            "--socket-timeout", "12", "--extractor-retries", "1", "--no-warnings" }.Concat(options))
            start.ArgumentList.Add(arg);
        using var cookies = session?.Open();
        if (cookies != null)
        {
            start.ArgumentList.Add("--cookies");
            start.ArgumentList.Add(cookies.Path);
        }
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(target);
        using var process = Process.Start(start) ?? throw new IOException("Não foi possível iniciar o yt-dlp.");
        try
        {
            var errors = process.StandardError.ReadToEndAsync(token);
            while (await process.StandardOutput.ReadLineAsync(token) is { } text) line(text);
            await process.WaitForExitAsync(token);
            var detail = await errors;
            if (process.ExitCode != 0 && explain == null && RequiresSignIn(detail))
                throw new SignInRequiredException();
            if (process.ExitCode != 0)
                throw new IOException(detail.Contains("format is not available", StringComparison.OrdinalIgnoreCase)
                    ? "A resolução expirou. Consulte os formatos novamente."
                    : explain?.Invoke(detail) ?? Explain(detail));
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
            }
        }
    }

    /// <summary>Verdadeiro quando yt-dlp, FFmpeg e Node.js podem ser usados (pasta do RBDM ou PATH).</summary>
    public static bool ToolsFound => Tool("yt-dlp.exe") != null && Tool("ffmpeg.exe") != null && Tool("node.exe") != null;

    /// <summary>Com sessão, lista o que a conta oferece (inclusive Premium). Se ela falhar, consulta sem conta.</summary>
    public static async Task<BrowserReply> FormatsAsync(string url, CancellationToken token)
    {
        async Task<BrowserReply> QueryAsync(YouTubeSession? account)
        {
            string json = "";
            await RunAsync(url, ["--dump-single-json", "--skip-download"], line => json = line, token, account);
            using var data = JsonDocument.Parse(json);
            return ReadFormats(data.RootElement, account != null);
        }
        if (Session is { } session)
        {
            try { return await QueryAsync(session); }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }
        try { return await QueryAsync(null); }
        catch (SignInRequiredException ex) { return new(false, ex.Message, NeedsSignIn: true); }
    }

    public static BrowserReply ReadFormats(JsonElement info, bool account = false)
    {
        if (info.TryGetProperty("is_live", out var live) && live.ValueKind == JsonValueKind.True)
            return new(false, "Aguarde o fim da transmissão ao vivo.");
        static string Text(JsonElement e, string field) => e.TryGetProperty(field, out var v) ? v.ToString() : "";
        static long Number(JsonElement e, string field) =>
            e.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.Number ? (long)Math.Round(v.GetDouble()) : 0;
        static long Size(JsonElement e) => Number(e, "filesize") is > 0 and var size ? size : Number(e, "filesize_approx");
        static bool Premium(JsonElement f) => Regex.IsMatch(Text(f, "format_note"), @"\bpremium\b", RegexOptions.IgnoreCase);
        var all = info.GetProperty("formats").EnumerateArray().Where(f => (account || !Premium(f)) &&
            Text(f, "has_drm") is "" or "False" && Regex.IsMatch(Text(f, "format_id"), @"^[0-9]{1,6}(-[0-9]{1,3})?$")
            && Text(f, "protocol") is "https" or "m3u8_native").ToArray();
        var audio = all.Where(f => Text(f, "vcodec") == "none" && Text(f,"acodec") is not ("" or "none")).ToArray();
        static string Language(JsonElement f) =>
            Regex.IsMatch(Text(f, "language"), @"\A[a-zA-Z0-9-]{1,35}\z") ? Text(f, "language") : "und";
        static bool Original(JsonElement f) => Regex.IsMatch(Text(f, "format_note"), @"\boriginal\b", RegexOptions.IgnoreCase);
        static int Rank(string language) => language.ToLowerInvariant() switch
        {
            "pt-br" => 0, "pt" => 1, var l when l.StartsWith("pt-") => 2, _ => 3
        };
        var tracks = audio.GroupBy(a => (Language(a), Text(a,"ext")))
            .Select(group => group.OrderByDescending(a => Text(a,"protocol") == "https")
                .ThenByDescending(Original).ThenByDescending(a => Number(a,"audio_channels") == 2)
                .ThenByDescending(a => Number(a,"abr")).First())
            .OrderBy(a => Rank(Language(a))).ThenByDescending(Original)
            .ThenByDescending(a => Number(a,"language_preference"))
            .Select(a => new AudioTrack(Language(a), Original(a), Text(a,"format_id"), Text(a,"ext"),
                Size(a) > 0 ? Size(a) : null)).ToArray();
        var choices = new List<VideoSelection>();
        foreach (var group in all.Where(f => Number(f, "height") > 0 && Number(f,"width") > 0 &&
                     Text(f, "vcodec") is not ("" or "none"))
                     // Premium é uma opção à parte, ao lado da mesma resolução comum.
                     .GroupBy(f => (Height: Number(f, "height"), Premium: Premium(f)))
                     .OrderByDescending(g => g.Key.Height).ThenBy(g => g.Key.Premium))
        {
            var video = group.OrderByDescending(f => tracks.Length > 0 && Text(f,"acodec") is ("" or "none"))
                .ThenByDescending(f => Text(f,"protocol") == "https")
                .ThenByDescending(f => Number(f,"fps")).ThenByDescending(f => Text(f, "vcodec").StartsWith("avc"))
                .ThenByDescending(f => Number(f,"tbr")).First();
            var fmt = Text(video, "format_id");
            var ext = Text(video, "ext") == "mp4" ? "mp4" : "webm";
            var videoExt = ext;
            long? videoBytes = Size(video) > 0 ? Size(video) : null;
            long? size = videoBytes;
            var language = Language(video);
            if (Text(video, "acodec") is "" or "none")
            {
                if (tracks.Length == 0) continue;
                var target = ext == "mp4" ? "m4a" : "webm";
                language = tracks[0].Language;
                var track = tracks.Where(t => t.Language == language).OrderByDescending(t => t.Ext == target).First();
                fmt += "+" + track.Id;
                if (track.Ext != target) ext = "mkv";
                size += track.Bytes;
            }
            choices.Add(new((int)group.Key.Height, (int)Number(video,"width"), (int)Number(video,"fps"),
                fmt, ext, size, language, videoBytes, videoExt, group.Key.Premium));
        }
        return choices.Count == 0 ? new(false, "Nenhuma resolução pública disponível.") :
            new(true, "Escolha a resolução.", choices.Take(40).ToArray(), Text(info, "title"), tracks,
                Account: account ? true : null);
    }

    internal static async Task MergeAsync(string video, string audio, string output, CancellationToken token)
    {
        // As faixas já estão inteiras no disco: uma falha passageira do FFmpeg não pode custar um download novo.
        for (var attempt = 1; ; attempt++)
        {
            try { await MergeOnceAsync(video, audio, output, token); return; }
            catch (IOException) when (attempt < 3) { await Task.Delay(TimeSpan.FromSeconds(attempt * 2 - 1), token); }
        }
    }

    private static async Task MergeOnceAsync(string video, string audio, string output, CancellationToken token)
    {
        var start = new ProcessStartInfo(Tool("ffmpeg.exe") ?? throw new IOException("FFmpeg indisponível."))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { "-nostdin", "-loglevel", "error", "-y", "-i", video, "-i", audio,
            "-map", "0:v:0", "-map", "1:a:0", "-c", "copy", output })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Falha ao combinar as faixas.");
        try
        {
            var errors = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
            var reason = (await errors).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "sem detalhes";
            if (process.ExitCode != 0) throw new IOException($"Não foi possível combinar as faixas (FFmpeg {process.ExitCode}: {reason}).");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
            }
        }
    }

    /// <summary>Baixa o vídeo e devolve o nome final do arquivo.</summary>
    internal static async Task<string> DownloadAsync(DownloadRequest request, string assembled, SourceMeter source,
        ConnectionMeter[] connections, Action<string,long?,long> report, CancellationToken token,
        Action<ConnectionNotice?>? notify = null)
    {
        var selection = request.Video!;
        selection.Validate();
        var name = request.FileName!;
        var session = Session;
        if (selection.IsAuto)
        {
            source.State = "Consultando formatos";
            var reply = await FormatsAsync(request.Url, token);
            if (!reply.Ok || reply.Formats is not { Length: > 0 } formats) throw new IOException(reply.Message);
            if (reply.Account != true) session = null;
            selection = PickAuto(formats, selection.Height)!;
            selection.Validate();
            // O nome da fila não traz resolução nem extensão reais: completa agora.
            name = DownloadRequest.CleanName(Path.GetFileNameWithoutExtension(name) + " - " +
                Math.Min(selection.Width, selection.Height) + "p." + selection.Ext);
            report(name, selection.Bytes, 0);
        }
        var root = Path.GetDirectoryName(assembled)!;
        var output = Path.Combine(root, "video");
        var gate = new object();
        long total = 0;
        var ids = selection.Format.Split('+');
        var parallel = connections.Length > 1;
        source.State = "Baixando";

        async Task FetchAsync(int index, string format, string stem, long? length, bool combined,
            int fragments, CancellationToken ct)
        {
            var args = new List<string> { "--newline", "--quiet", "--progress", "--progress-template",
                "download:RBDM|%(info.format_id)s|%(progress.downloaded_bytes)s", "--progress-delta", "0.4",
                "--concurrent-fragments", fragments.ToString(), "--abort-on-unavailable-fragments",
                "-f", format, "-o", stem.Replace("%","%%") + ".%(ext)s" };
            // Uma faixa https sai em uma conexão só. "dashy" pede ao yt-dlp a mesma faixa em partes simultâneas.
            if (fragments > 1) args.AddRange(["--extractor-args", "youtube:formats=dashy"]);
            if (combined) args.AddRange(["--merge-output-format", selection.Ext, "--remux-video", selection.Ext]);
            var counts = new Dictionary<string,long>();
            var connection = connections[index];
            var status = "Falha";
            source.Start();
            connection.Start(source.Host, 0, length, fragments);
            try
            {
                await RunAsync(request.Url, args.ToArray(), line =>
                {
                    var parts = line.Split('|');
                    if (parts.Length != 3 || parts[0] != "RBDM" || !long.TryParse(parts[2], out var bytes)) return;
                    var delta = bytes - counts.GetValueOrDefault(parts[1]);
                    if (delta <= 0) return;
                    counts[parts[1]] = bytes;
                    source.Add(delta);
                    connection.Add(delta);
                    lock (gate)
                    {
                        total += delta;
                        report(name, selection.Bytes, total);
                    }
                }, ct, session);
                status = "Concluída";
            }
            finally { source.Stop(); connection.Stop(ct.IsCancellationRequested ? "Pausada" : status); }
        }

        async Task AccelerateAsync()
        {
            if (ids.Length == 1)
            {
                await FetchAsync(0, selection.Format, output, selection.Bytes, true, connections.Length, token);
                return;
            }
            // O áudio é bem menor: fica com um quarto das conexões e o vídeo com o resto.
            var forSound = Math.Max(1, connections.Length / 4);
            var picture = Path.Combine(root, "parallel-picture");
            var sound = Path.Combine(root, "parallel-sound");
            using var pair = CancellationTokenSource.CreateLinkedTokenSource(token);
            async Task TrackAsync(int index, string stem, long? size, int fragments)
            {
                try { await FetchAsync(index, ids[index], stem, size, false, fragments, pair.Token); }
                catch { await pair.CancelAsync(); throw; }
            }
            await Task.WhenAll(TrackAsync(0, picture, selection.VideoBytes, connections.Length - forSound),
                TrackAsync(1, sound, selection.Bytes - selection.VideoBytes, forSound));
            static string Locate(string stem) => new[] { ".mp4", ".webm", ".m4a", ".mkv", ".opus" }
                .Select(ext => stem + ext).FirstOrDefault(File.Exists) ?? throw new IOException("Faixa incompleta.");
            token.ThrowIfCancellationRequested();
            source.State = "Combinando áudio e vídeo";
            await MergeAsync(Locate(picture), Locate(sound), output + "." + selection.Ext, token);
        }

        var path = output + "." + selection.Ext;
        try
        {
            if (parallel)
            {
                try
                {
                    await AccelerateAsync();
                    if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new IOException("Vídeo incompleto.");
                }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is not SignInRequiredException &&
                    ex is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
                {
                    parallel = false;
                    source.State = "Tentando em modo tradicional";
                    notify?.Invoke(new(ConnectionLimit.VideoFallback, 1, connections.Length));
                    total = 0;
                    report(name, selection.Bytes, 0);
                    File.Delete(path);
                }
            }
            if (!parallel)
                await FetchAsync(0, selection.Format, output, selection.Bytes, true, 1, token);
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new IOException("Arquivo de vídeo incompleto.");
            File.Move(path, assembled, true);
            source.State = "Concluído";
            return name;
        }
        catch { source.State = token.IsCancellationRequested ? "Pausado" : "Falha"; throw; }
    }
}
