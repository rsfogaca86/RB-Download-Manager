using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Rbdm.Core;

/// <summary>HLS e DASH: nomes e detecção sempre; downloads reais contra um servidor local quando há yt-dlp e FFmpeg.</summary>
static class StreamChecks
{
    private static void Check(bool ok, string detail) { if (!ok) throw new InvalidOperationException(detail); }

    public static void Offline()
    {
        Check(Streams.IsManifest("https://a.example/v/master.m3u8?t=1") && Streams.IsManifest("http://a.example/v.MPD") &&
              !Streams.IsManifest("https://a.example/v.mp4?x=.m3u8") && !Streams.IsManifest("file:///c:/v.m3u8") &&
              !Streams.IsManifest(null), "links de manifesto");
        Check(Streams.IsManifestType("Application/Vnd.Apple.MpegURL") && !Streams.IsManifestType("video/mp4"), "tipo do manifesto");
        Check(Streams.NameFor("https://a.example/aulas/Aula%2001/master.m3u8") == "Aula 01.mp4" &&
              Streams.NameFor("https://a.example/filme.mpd") == "filme.mp4" && Streams.NameFor("https://a.example/index.m3u8") == "video.mp4" &&
              Streams.NameFor("https://a.example/x.m3u8", "Minha aula 1.5") == "Minha aula 1.5.mp4" &&
              Streams.NameFor("https://a.example/x.m3u8", "aula.mp4") == "aula.mp4", "nome do vídeo");
        var folder = Path.GetTempPath();
        var request = new DownloadRequest("https://a.example/aula/master.m3u8", folder, ExpectedSize: 900).Validate();
        Check(request is { Video.IsStream: true, FileName: "aula.mp4", ExpectedSize: null }, "manifesto vira vídeo");
        Check(request.Validate() == request with { Mirrors = request.Validate().Mirrors } || request.Validate().FileName == request.FileName,
            "validação repetida");
        Check(new DownloadRequest("https://a.example/x.m3u8", folder, Sha256: new string('a', 64)).Validate().Video is null,
            "com SHA-256 vale o arquivo exato");
        var saved = JsonSerializer.Deserialize<DownloadRequest>(JsonSerializer.Serialize(request))!;
        Check(saved.Video is { IsStream: true, Height: 16384 }, "vídeo preservado na fila salva");
        using var sample = JsonDocument.Parse("""
            {"duration":61.6,"is_live":null,"formats":[{"width":1280,"height":720},{"width":720,"height":1280},{"format_id":"audio"},
             {"width":1920,"height":1080,"has_drm":true},{"width":640,"height":360}]}
            """);
        var info = Streams.Read(sample.RootElement);
        Check(info.Heights.SequenceEqual([720, 360]) && info is { Seconds: 62, Live: false }, "resoluções do manifesto");
        Console.WriteLine("HLS e DASH: detecção, nomes, fila e resoluções: OK.");
    }

    private static string Tool(string file) => new[] { VideoTools.Folder }
        .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        .Select(dir => Path.Combine(dir, file)).First(File.Exists);

    private static string Run(string exe, string folder, params string[] args)
    {
        var start = new ProcessStartInfo(Tool(exe)) { WorkingDirectory = folder, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Check(process.ExitCode == 0, exe + ": " + errors.Result);
        return output;
    }

    private static string Probe(string file) => Run("ffprobe.exe", Path.GetDirectoryName(file)!, "-v", "error",
        "-show_entries", "stream=codec_type,height:stream_tags=language:format=duration", "-of", "compact", file);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetProcessMitigationPolicy(int policy, ref uint flags, nint size);

    /// <summary>Liga neste processo a proteção que o instalador passa ao RBDM: o Windows recusa atalhos de pasta comuns.</summary>
    public static void Guard()
    {
        uint on = 1;
        Check(SetProcessMitigationPolicy(16, ref on, sizeof(uint)), "proteção contra redirecionamento");
    }

    /// <summary>Com a proteção ligada e um atalho de pasta no PATH, o yt-dlp parava antes do primeiro byte (WinError 448).</summary>
    private static async Task GuardedAsync(string root, string url)
    {
        var real = Directory.CreateDirectory(Path.Combine(root, "programa-1.0")).FullName;
        var link = Path.Combine(root, "atual");
        using (var make = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, real]) { CreateNoWindow = true, RedirectStandardOutput = true })!)
            await make.WaitForExitAsync();
        Check(Directory.Exists(link), "atalho de pasta");
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!, ["--url", url, "360", "--protegido"]) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["PATH"] = link + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var text = await process.StandardOutput.ReadToEndAsync() + await error;
            await process.WaitForExitAsync();
            Check(process.ExitCode == 0 && text.Contains("Completed"), "RBDM aberto pelo instalador: " + text);
        }
        finally { Directory.Delete(link); }
        Console.WriteLine("RBDM aberto pelo instalador, com atalho de pasta no PATH: baixa normalmente: OK.");
    }

    public static async Task LocalAsync()
    {
        if (!YouTube.ToolsFound)
        {
            Console.WriteLine("HLS e DASH contra servidor local: PULADO (yt-dlp, FFmpeg e Node.js ausentes).");
            return;
        }
        var root = Path.Combine(Path.GetTempPath(), "rbdm-stream-" + Guid.NewGuid().ToString("N"));
        var site = Directory.CreateDirectory(Path.Combine(root, "site")).FullName;
        var output = Path.Combine(root, "out");
        var link = BrowserLink.Folder;
        BrowserLink.Folder = Path.Combine(root, "data", "integration");
        try
        {
            Run("ffmpeg.exe", site, "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=15:d=12", "-f", "lavfi", "-i", "sine=440:d=12",
                "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-preset", "ultrafast", "-g", "15", "-c:a", "aac", "src.mp4");
            foreach (var folder in new[] { "aula", "dash", "cifrado" }) Directory.CreateDirectory(Path.Combine(site, folder));
            // HLS com duas resoluções e áudio separado em inglês (padrão) e português.
            Run("ffmpeg.exe", Path.Combine(site, "aula"), "-loglevel", "error", "-i", "../src.mp4", "-map", "0:v", "-map", "0:v", "-map", "0:a", "-map", "0:a",
                "-c:v", "libx264", "-preset", "ultrafast", "-g", "15", "-s:v:1", "320x180", "-c:a", "aac",
                "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=por",
                "-f", "hls", "-hls_time", "1", "-hls_playlist_type", "vod", "-master_pl_name", "master.m3u8",
                "-var_stream_map", "v:0,agroup:a v:1,agroup:a a:0,agroup:a,language:en,default:yes a:1,agroup:a,language:pt-BR", "v%v.m3u8");
            Run("ffmpeg.exe", Path.Combine(site, "dash"), "-loglevel", "error", "-i", "../src.mp4", "-c", "copy", "-f", "dash", "-seg_duration", "1", "manifest.mpd");
            File.WriteAllBytes(Path.Combine(site, "cifrado", "k.key"), Enumerable.Range(1, 16).Select(i => (byte)i).ToArray());
            File.WriteAllText(Path.Combine(site, "cifrado", "info.txt"), "k.key\nk.key\n");
            Run("ffmpeg.exe", Path.Combine(site, "cifrado"), "-loglevel", "error", "-i", "../src.mp4", "-c", "copy", "-f", "hls", "-hls_time", "1",
                "-hls_playlist_type", "vod", "-hls_key_info_file", "info.txt", "index.m3u8");
            var plain = File.ReadAllText(Path.Combine(site, "cifrado", "index.m3u8"));
            File.WriteAllText(Path.Combine(site, "cifrado", "vivo.m3u8"), plain.Replace("#EXT-X-ENDLIST", "").Replace("#EXT-X-PLAYLIST-TYPE:VOD", ""));
            File.WriteAllText(Path.Combine(site, "cifrado", "drm.m3u8"), plain.Replace("METHOD=AES-128", "METHOD=SAMPLE-AES,KEYFORMAT=\"com.apple.streamingkeydelivery\""));

            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            await using var server = builder.Build();
            var delay = 0;
            var segments = 0;
            server.Run(async context =>
            {
                var path = context.Request.Path.Value!;
                if (path == "/aula/assistir") path = "/aula/master.m3u8";
                var file = Path.Combine(site, path.TrimStart('/'));
                if (!File.Exists(file)) { context.Response.StatusCode = path.Contains("negado") ? 403 : 404; return; }
                context.Response.ContentType = Path.GetExtension(file) switch
                    { ".m3u8" => "application/vnd.apple.mpegurl", ".mpd" => "application/dash+xml", ".mp4" => "video/mp4", ".m4a" => "audio/mp4", _ => "application/octet-stream" };
                if (path == "/src.mp4") context.Response.ContentLength = new FileInfo(file).Length;
                if (Path.GetExtension(file) == ".ts") { Interlocked.Increment(ref segments); await Task.Delay(delay); }
                await context.Response.SendFileAsync(file);
            });
            await server.StartAsync();
            var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

            await using var queue = new DownloadQueue(Path.Combine(root, "data"));
            async Task<Transfer> EndAsync(Guid id)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                while (true)
                {
                    var item = queue.Snapshot().Single(t => t.Id == id);
                    if (item.State is TransferState.Completed or TransferState.Failed or TransferState.Paused) return item;
                    await Task.Delay(50, limit.Token);
                }
            }
            async Task<string> GoodAsync(Task<Guid> add, string name, string height)
            {
                var item = await EndAsync(await add);
                Check(item.State == TransferState.Completed, name + ": " + item.Error);
                var probe = Probe(item.Output!);
                var seconds = double.Parse(probe.Split("duration=")[1].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                Check(Path.GetFileName(item.Output) == name && probe.Contains("height=" + height) && probe.Contains("codec_type=audio") &&
                      seconds is > 11.5 and < 12.6, name + " incompleto: " + probe);
                Check(item.Received == new FileInfo(item.Output!).Length, name + ": tamanho final");
                return probe;
            }
            async Task BadAsync(string path, string message)
            {
                var item = await EndAsync(await queue.AddAsync(new(address + path, output)));
                Check(item.State == TransferState.Failed && item.Error!.Contains(message), path + ": " + item.State + " " + item.Error);
            }
            await GuardedAsync(root, address + "/aula/master.m3u8");
            // Faixas salvas pelo player do navegador: chegam em trechos e viram um arquivo só, sem consultar o YouTube.
            foreach (var (map, track) in new[] { ("0:v", "player-imagem.mp4"), ("0:a", "player-som.webm") })
                Run("ffmpeg.exe", site, ["-loglevel", "error", "-i", "src.mp4", "-map", map, .. track == "player-som.webm" ? new[] { "-c:a", "libopus" } : ["-c", "copy", "-movflags", "frag_keyframe+empty_moov+default_base_moof"], track]);
            async Task<Guid> PlayerAsync(string name, int lost = 0)
            {
                var id = Guid.NewGuid().ToString("N");
                long[] sizes = new long[2];
                foreach (var (index, track, file) in new[] { (0, "video", "player-imagem.mp4"), (1, "audio", "player-som.webm") })
                {
                    foreach (var part in File.ReadAllBytes(Path.Combine(site, file)).Chunk(50_000))
                    {
                        PlayerCapture.Append(id, track, sizes[index], part);
                        sizes[index] += part.Length;
                    }
                }
                try { PlayerCapture.Append(id, "audio", sizes[1] + 1, [1]); Check(false, "trecho fora de ordem aceito"); }
                catch (IOException) { }
                return await queue.AddAsync(new("https://www.youtube.com/watch?v=AAAAAAAAAAA", output, name, Video: new(360, 640, 15, VideoSelection.CaptureFormat, "mkv",
                    sizes[0] + sizes[1] + lost, "pt", sizes[0], "mp4", Capture: id)));
            }
            await GoodAsync(PlayerAsync("player.mkv"), "player.mkv", "360");
            Check(Directory.GetDirectories(PlayerCapture.Folder).Length == 0, "partes do player apagadas depois da entrega");
            // O item entra na lista no começo, com tamanhos estimados, e acompanha as partes até a página avisar que terminou.
            byte[] image = File.ReadAllBytes(Path.Combine(site, "player-imagem.mp4")), voice = File.ReadAllBytes(Path.Combine(site, "player-som.webm"));
            async Task<(string Id, Guid Item)> LiveAsync(string name)
            {
                var id = Guid.NewGuid().ToString("N");
                PlayerCapture.Open(id);
                PlayerCapture.Append(id, "video", 0, image[..1000]);
                return (id, await queue.AddAsync(new("https://www.youtube.com/watch?v=AAAAAAAAAAA", output, name, Video: new(360, 640, 15, VideoSelection.CaptureFormat, "mkv",
                    image.Length + voice.Length + 90_000, "pt", image.Length + 50_000, "mp4", Capture: id))));
            }
            async Task SeenAsync(Guid item, Func<Transfer, bool> ready, string what)
            {
                for (var tries = 0; tries < 100; tries++, await Task.Delay(50)) if (ready(queue.Snapshot().Single(t => t.Id == item))) return;
                Check(false, what);
            }
            void Refused(Action work, string message)
            {
                try { work(); Check(false, "aceito: " + message); } catch (IOException ex) { Check(ex.Message.Contains(message), ex.Message); }
            }
            var live = await LiveAsync("player ao chegar.mkv");
            await SeenAsync(live.Item, t => t is { State: TransferState.Running, Received: 1000 } && t.Total == image.Length + voice.Length + 90_000, "progresso inicial");
            PlayerCapture.Reset(live.Id);
            PlayerCapture.Append(live.Id, "video", 0, image[..5000]);
            await SeenAsync(live.Item, t => t.Received == 5000, "recomeço");
            // O trecho ainda pela metade aparece no andamento, mas não conta como gravado.
            PlayerCapture.Touch(live.Id, 5800);
            await SeenAsync(live.Item, t => t.Received == 5800, "trecho pela metade no andamento");
            PlayerCapture.Touch(live.Id, 10);
            await SeenAsync(live.Item, t => t.Received == 5000, "o gravado vale mais que o avisado");
            queue.Pause(live.Item);
            await SeenAsync(live.Item, t => t.State == TransferState.Paused, "pausa");
            PlayerCapture.Append(live.Id, "video", 5000, image[5000..]);
            queue.Resume(live.Item);
            await SeenAsync(live.Item, t => t.State == TransferState.Running && t.Received == image.Length, "partes recebidas durante a pausa");
            Refused(() => PlayerCapture.Finish(live.Id, image.Length, voice.Length), "se perdeu");
            PlayerCapture.Append(live.Id, "audio", 0, voice);
            PlayerCapture.Finish(live.Id, image.Length, voice.Length);
            await GoodAsync(Task.FromResult(live.Item), "player ao chegar.mkv", "360");
            // Instalação nova: o vídeo chega inteiro antes do FFmpeg e espera por ele, sem falhar.
            var (tools, paths) = (VideoTools.Folder, Environment.GetEnvironmentVariable("PATH"));
            var early = await LiveAsync("player antes do ffmpeg.mkv");
            try
            {
                VideoTools.Folder = Path.Combine(root, "sem-ferramentas");
                Environment.SetEnvironmentVariable("PATH", Environment.SystemDirectory);
                PlayerCapture.Append(early.Id, "video", 1000, image[1000..]);
                PlayerCapture.Append(early.Id, "audio", 0, voice);
                PlayerCapture.Finish(early.Id, image.Length, voice.Length);
                await SeenAsync(early.Item, t => t.State == TransferState.Running && t.Sources?.Any(x => x.State.StartsWith("Preparando")) == true, "espera pelo FFmpeg");
            }
            finally
            {
                VideoTools.Folder = tools;
                Environment.SetEnvironmentVariable("PATH", paths);
            }
            await GoodAsync(Task.FromResult(early.Item), "player antes do ffmpeg.mkv", "360");
            // Vídeo longo: três players entregam partes diferentes ao mesmo tempo, fora de ordem, e um deles recomeça.
            var laned = await LiveAsync("player em partes.mkv");
            int[] Starts(byte[] all, params byte[] mark) => Enumerable.Range(0, all.Length - 4).Where(i => all.AsSpan(i, 4).SequenceEqual(mark)).ToArray();
            int[] moofs = Starts(image, 0x6d, 0x6f, 0x6f, 0x66).Select(i => i - 4).ToArray(), clusters = Starts(voice, 0x1f, 0x43, 0xb6, 0x75);
            int one = moofs[moofs.Length / 3], two = moofs[moofs.Length * 2 / 3], half = clusters[clusters.Length / 2];
            PlayerCapture.Append(laned.Id, "video2", 0, image[two..]);
            PlayerCapture.Append(laned.Id, "video1", 0, [1, 2, 3]);
            PlayerCapture.Reset(laned.Id, "1");
            PlayerCapture.Append(laned.Id, "audio1", 0, voice[half..]);
            PlayerCapture.Append(laned.Id, "video1", 0, image[one..two]);
            PlayerCapture.Append(laned.Id, "video", 1000, image[1000..one]);
            Refused(() => PlayerCapture.Finish(laned.Id, image.Length, voice.Length), "se perdeu");
            PlayerCapture.Append(laned.Id, "audio", 0, voice[..half]);
            await SeenAsync(laned.Item, t => t.Received == image.Length + voice.Length, "progresso somado das partes");
            PlayerCapture.Finish(laned.Id, image.Length, voice.Length);
            await GoodAsync(Task.FromResult(laned.Item), "player em partes.mkv", "360");
            var dropped = await LiveAsync("player interrompido.mkv");
            PlayerCapture.Stop(dropped.Id, "O download foi interrompido na página do vídeo.");
            var gone = await EndAsync(dropped.Item);
            Check(gone.State == TransferState.Failed && gone.Error!.Contains("interrompido na página"), "interrompido na página: " + gone.Error);
            var refused = await LiveAsync("player cancelado.mkv");
            await SeenAsync(refused.Item, t => t.State == TransferState.Running, "início antes de cancelar");
            Check(await queue.CancelAsync(refused.Item), "cancelar no RBDM");
            Refused(() => PlayerCapture.Append(refused.Id, "video", 1000, [1]), "cancelado no RBDM");
            Check(Directory.GetFiles(Path.Combine(PlayerCapture.Folder, refused.Id)).Length == 1, "partes canceladas apagadas");
            PlayerCapture.Patience = TimeSpan.FromSeconds(2);
            var partial = await EndAsync(await PlayerAsync("player incompleto.mkv", 10));
            Check(partial.State == TransferState.Failed && partial.Error!.Contains("incompleto"), "captura incompleta: " + partial.Error);
            // Tamanho certo, mas com um trecho do meio trocado de lugar ou perdido: a conferência das faixas precisa recusar.
            var whole = File.ReadAllBytes(Path.Combine(site, "player-imagem.mp4"));
            var cuts = Enumerable.Range(0, whole.Length - 8).Where(i => whole[i + 4] == 'm' && whole[i + 5] == 'o' && whole[i + 6] == 'o' && whole[i + 7] == 'f').ToArray();
            File.WriteAllBytes(Path.Combine(site, "player-imagem.mp4"), [.. whole[..cuts[2]], .. whole[cuts[9]..]]);
            var holed = await EndAsync(await PlayerAsync("player com buraco.mkv"));
            Check(holed.State == TransferState.Failed && holed.Error!.Contains("partes faltando"), "buraco no meio: " + holed.State + " " + holed.Error);
            File.WriteAllBytes(Path.Combine(site, "player-imagem.mp4"), [.. whole[..cuts[4]], .. whole[cuts[2]..]]);
            var repeated = await EndAsync(await PlayerAsync("player repetido.mkv"));
            Check(repeated.State == TransferState.Failed && repeated.Error!.Contains("partes faltando"), "trecho repetido: " + repeated.State + " " + repeated.Error);
            foreach (var bad in new Action[] { () => PlayerCapture.Append("../../x", "video", 0, [1]), () => PlayerCapture.Append(new string('a', 32), "..", 0, [1]), () => PlayerCapture.Append(new string('a', 32), "video3", 0, [1]),
                () => PlayerCapture.Reset(new string('a', 32), "/../x"),
                () => (VideoSelection.Stream() with { Format = VideoSelection.CaptureFormat }).Validate(), () => (VideoSelection.Stream() with { Capture = new string('a', 32) }).Validate() })
                try { bad(); Check(false, "captura inválida aceita"); } catch (ArgumentException) { }
            Console.WriteLine("Vídeo salvo pelo player: progresso, pausa, recomeço, cancelamento dos dois lados, junção, falta de dados e caminhos: OK.");
            // Mesmo caminho da confirmação da extensão, inclusive quando a URL não tem sufixo.
            async Task<Guid> CaptureAsync(string path, string name, long? size = null)
            {
                var id = await queue.CaptureAsync(new(address + path, output, name, ExpectedSize: size), CancellationToken.None);
                var item = queue.Snapshot().Single(t => t.Id == id);
                Check(item.Pending && item.Request.Folder == Path.Combine(output, "Videos") &&
                      item.Request.FileName == name, "confirmação do vídeo " + name);
                queue.Accept(id, item.Request.Folder, name);
                return id;
            }
            var src = Path.Combine(site, "src.mp4");
            await GoodAsync(CaptureAsync("/src.mp4?x=1", "direto.mp4", new FileInfo(src).Length), "direto.mp4", "360");
            Check(File.ReadAllBytes(src).SequenceEqual(File.ReadAllBytes(Path.Combine(output, "Videos", "direto.mp4"))),
                "bytes do vídeo capturado");
            await GoodAsync(CaptureAsync("/aula/assistir?x=1", "Aula - 1.mp4"), "Aula - 1.mp4", "360");
            Console.WriteLine("Captura da extensão: MP4 direto e HLS por MIME confirmados na pasta Videos.");
            // Os casos não dependem uns dos outros; a fila roda três por vez.
            var best = GoodAsync(queue.AddAsync(new(address + "/aula/master.m3u8", output)), "aula.mp4", "360");
            await Task.WhenAll(best,
                GoodAsync(queue.AddAsync(new(address + "/aula/master.m3u8", output, "menor", Video: VideoSelection.Stream(240))), "menor.mp4", "180"),
                GoodAsync(queue.AddAsync(new(address + "/dash/manifest.mpd", output, "dash")), "dash.mp4", "360"),
                GoodAsync(queue.AddAsync(new(address + "/cifrado/index.m3u8", output)), "cifrado.mp4", "360"),
                GoodAsync(queue.AddAsync(new(address + "/aula/assistir", output)), "assistir.mp4", "360"),
                BadAsync("/cifrado/vivo.m3u8", "ao vivo"), BadAsync("/cifrado/drm.m3u8", "DRM"),
                BadAsync("/negado.m3u8", "recusou"), BadAsync("/nada.mpd", "não encontrado"));
            Check((await best).Contains("language=por"), "áudio em português preferido: " + await best);

            // Imagem e som em endereços separados, como no Facebook e no Instagram.
            Run("ffmpeg.exe", site, "-loglevel", "error", "-i", "src.mp4", "-map", "0:v", "-c", "copy", "-movflags", "frag_keyframe+empty_moov", "imagem.mp4");
            Run("ffmpeg.exe", site, "-loglevel", "error", "-i", "src.mp4", "-map", "0:a", "-c", "copy", "-movflags", "frag_keyframe+empty_moov", "som.mp4");
            async Task<Guid> PairAsync(string sound, string name)
            {
                var id = await queue.CaptureAsync(new(address + "/imagem.mp4?x=1", output, name, ExpectedSize: 5,
                    Video: VideoSelection.Pair(address + sound)), CancellationToken.None);
                queue.Accept(id, output, name);
                return id;
            }
            await GoodAsync(PairAsync("/som.mp4?y=%2B1", "par.mp4"), "par.mp4", "360");
            var broken = await EndAsync(await PairAsync("/negado.mp4", "par ruim.mp4"));
            Check(broken.State == TransferState.Failed && broken.Error!.Contains("recusou") && !File.Exists(Path.Combine(output, "par ruim.mp4")),
                "vídeo sem o som não é entregue: " + broken.Error);
            Console.WriteLine("Imagem e som separados: um MP4 completo ou nenhum: OK.");

            // Pausar e retomar: continua das partes já baixadas.
            delay = 400;
            segments = 0;
            var paused = await queue.AddAsync(new(address + "/cifrado/index.m3u8", output, "retomado", Connections: 1));
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                while (segments < 6) await Task.Delay(20, limit.Token);
            queue.Pause(paused);
            Check((await EndAsync(paused)).State == TransferState.Paused, "pausa do vídeo");
            delay = 0;
            segments = 0;
            queue.Resume(paused);
            await GoodAsync(Task.FromResult(paused), "retomado.mp4", "360");
            Check(segments < 10, $"retomada pediu {segments} de 12 partes");
            Console.WriteLine($"HLS, DASH, AES-128, idioma, resolução, recusas e retomada ({segments} partes restantes): OK.");
        }
        finally { BrowserLink.Folder = link; Directory.Delete(root, true); }
    }

    /// <summary>Uso: Rbdm.Checks --par IMAGEM SOM. Junta de verdade duas faixas públicas (Facebook, Instagram).</summary>
    public static async Task PairAsync(string picture, string sound)
    {
        var root = Path.Combine(Path.GetTempPath(), "rbdm-stream-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var queue = new DownloadQueue(Path.Combine(root, "data"));
            await queue.AddAsync(new(picture, Path.Combine(root, "out"), "Facebook.mp4", Video: VideoSelection.Pair(sound)));
            Transfer item;
            do { await Task.Delay(300); item = queue.Snapshot().Single(); }
            while (item.State is TransferState.Running or TransferState.Queued);
            Check(item.State == TransferState.Completed, "par público: " + item.Error);
            Console.WriteLine($"{Path.GetFileName(item.Output)} {item.Received} bytes\n{Probe(item.Output!)}");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    /// <summary>Uso: Rbdm.Checks --url LINK [altura]. Baixa um vídeo público de verdade e mostra o resultado.</summary>
    public static async Task PublicAsync(string url, int height)
    {
        var root = Path.Combine(Path.GetTempPath(), "rbdm-stream-" + Guid.NewGuid().ToString("N"));
        try
        {
            var info = await Streams.ReadAsync(url, CancellationToken.None);
            Console.WriteLine($"Resoluções: {string.Join(", ", info.Heights)}; duração: {info.Seconds}; ao vivo: {info.Live}");
            await using var queue = new DownloadQueue(Path.Combine(root, "data"));
            var watch = Stopwatch.StartNew();
            var id = await queue.AddAsync(new(url, Path.Combine(root, "out"), Video: VideoSelection.Stream(height)));
            Transfer item;
            do { await Task.Delay(500); item = queue.Snapshot().Single(); }
            while (item.State is TransferState.Running or TransferState.Queued);
            Console.WriteLine($"{item.State} {item.Error} {item.DisplayName} {item.Received} bytes em {watch.Elapsed.TotalSeconds:0} s");
            Check(item.State == TransferState.Completed, "download público");
            Console.WriteLine(Probe(item.Output!));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
