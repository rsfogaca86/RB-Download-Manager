using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server.Features;
using MonoTorrent;
using MonoTorrent.BEncoding;
using MonoTorrent.Client;
using MonoTorrent.PieceWriter;
using ReusableTasks;
using Rbdm.Core;

/// <summary>Torrents num enxame que só existe neste computador: rastreador, semeador e o RBDM em 127.0.0.1.</summary>
internal static class TorrentChecks
{
    private const string Hash = "0123456789ABCDEF0123456789ABCDEF01234567";

    public static async Task RunAsync()
    {
        Check(PeerTransport.Steady, "troca de fontes sem a fila que derruba o programa");
        Links();
        TorrentService.LocalOnly = true;
        var root = Path.Combine(Path.GetTempPath(), "rbdm-torrent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try { await SwarmAsync(root); }
        finally
        {
            for (var attempt = 0; Directory.Exists(root) && attempt < 20; attempt++)
                try { Directory.Delete(root, true); } catch (IOException) { await Task.Delay(200); }
        }
    }

    private static void Links()
    {
        var magnet = $"magnet:?xt=urn:btih:{Hash.ToLowerInvariant()}&dn=Um%20Filme&tr=udp%3A%2F%2Ft.example%3A80&tr=javascript%3Aalert(1)";
        Check(TorrentLinks.IsMagnet(magnet) && TorrentLinks.IsMagnet(Hash) && TorrentLinks.HashOf(magnet) == Hash, "magnet e hash reconhecidos");
        Check(!TorrentLinks.IsMagnet("https://a.example/x.torrent") && !TorrentLinks.IsMagnet("magnet:?dn=x") && !TorrentLinks.IsMagnet("") &&
            !TorrentLinks.IsMagnet("magnet:?xt=urn:btih:zzz") && !TorrentLinks.IsMagnet(null), "textos comuns recusados");
        Check(TorrentLinks.NameOf(magnet) == "Um Filme" && !TorrentLinks.Normalize(magnet)!.Contains("javascript"), "nome e rastreadores válidos");
        Check(TorrentLinks.IsTorrentUrl("https://a.example/x.TORRENT?k=1") && !TorrentLinks.IsTorrentUrl("https://a.example/x.zip"), "endereço de .torrent");
        var request = new DownloadRequest(magnet, Path.GetTempPath()).Validate();
        Check(request.Torrent is { Hash: Hash, Files: null } && request.FileName == "Um Filme" && request.Validate().Url == request.Url, "pedido de torrent estável");
        // Caminhos perigosos dentro do torrent.
        foreach (var bad in new[] { "../fora.txt", "a/../../fora.txt", "C:/fora.txt" })
        {
            var info = new BEncodedDictionary { ["name"] = (BEncodedString)"x", ["piece length"] = (BEncodedNumber)16384, ["pieces"] = new BEncodedString(new byte[20]),
                ["files"] = new BEncodedList { new BEncodedDictionary { ["length"] = (BEncodedNumber)5,
                    ["path"] = new BEncodedList(bad.Split('/').Select(part => (BEncodedValue)(BEncodedString)part)) } } };
            var refused = false;
            var temp = Path.Combine(Path.GetTempPath(), "rbdm-t-" + Guid.NewGuid().ToString("N"));
            try { new TorrentService(temp).Import(new BEncodedDictionary { ["info"] = info }.Encode()); }
            catch (IOException) { refused = true; }
            catch (InvalidDataException) { refused = true; }
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            Check(refused, "caminho recusado: " + bad);
        }
        Console.WriteLine("Torrents: links magnet, hash e caminhos perigosos: OK.");
    }

    /// <summary>
    /// Disco lento e quatro fontes, que dividem os mesmos pedaços e os entregam fora de ordem: o torrent só pode ser entregue depois que o
    /// último pedaço está gravado. Antes, ele saía com o fim ainda na memória e falhava, ou chegava com conteúdo errado.
    /// Depois, cancelado no meio e baixado de novo: nada do que o motor conferiu para a pasta antiga vale para a nova.
    /// </summary>
    private static async Task SlowDiskAsync(string root, string announce)
    {
        var content = Path.Combine(root, "origem", "Disco lento");
        Directory.CreateDirectory(content);
        var random = new Random(11);
        var files = Enumerable.Range(0, 6).ToDictionary(n => $"parte {n}.bin", _ => { var bytes = new byte[1_500_000]; random.NextBytes(bytes); return bytes; });
        foreach (var (name, bytes) in files) File.WriteAllBytes(Path.Combine(content, name), bytes);
        // Com um arquivo vazio, o motor confere o que há na pasta antes de baixar.
        File.WriteAllBytes(Path.Combine(content, "vazio.txt"), []);
        var torrents = new List<Torrent>();
        foreach (var piece in new[] { 2 * 1024 * 1024, 128 * 1024 })
        {
            var creator = new TorrentCreator(TorrentType.V1Only) { PieceLength = piece };
            creator.Announces.Add([announce]);
            await creator.CreateAsync(new TorrentFileSource(content), Path.Combine(root, piece + ".torrent"));
            torrents.Add(Torrent.Load(File.ReadAllBytes(Path.Combine(root, piece + ".torrent"))));
        }
        var seeders = new List<ClientEngine>();
        TorrentService.Parts = Factories.Default.WithPieceWriterCreator(count => new SlowWriter(count));
        try
        {
            for (var n = 0; n < 4; n++)
            {
                var engine = new ClientEngine(Local(root, "semeador" + n, n * 1024 * 1024));
                seeders.Add(engine);
                foreach (var torrent in torrents)
                {
                    var seed = await engine.AddAsync(torrent, Path.GetDirectoryName(content)!);
                    await seed.HashCheckAsync(true);
                    await UntilAsync(() => seed.State == MonoTorrent.Client.TorrentState.Seeding, "semeador do disco lento");
                }
            }
            await using var queue = new DownloadQueue(Path.Combine(root, "estado"));
            queue.ConfigureTorrents(0, 0);
            var links = torrents.Select(torrent => queue.Torrents.Import(File.ReadAllBytes(Path.Combine(root, torrent.PieceLength + ".torrent"))).Magnet).ToArray();
            for (var turn = 0; turn < 4; turn++)
            {
                var link = links[turn / 2];
                if (turn >= 2)
                {
                    SlowWriter.Started = 0;
                    var dropped = queue.AddTorrent(link, Path.Combine(root, "Torrents"));
                    await UntilAsync(() => SlowWriter.Started > 80 * turn, "gravações em andamento");
                    await queue.CancelAsync(dropped);
                }
                var done = await FinishedAsync(queue, queue.AddTorrent(link, Path.Combine(root, "Torrents")));
                foreach (var (name, bytes) in files)
                    Check(File.ReadAllBytes(Path.Combine(done.Output!, name)).SequenceEqual(bytes), "disco lento, conteúdo de " + name);
            }
        }
        finally
        {
            TorrentService.Parts = null;
            foreach (var engine in seeders) { await engine.StopAllAsync(TimeSpan.FromSeconds(2)); engine.Dispose(); }
        }
        Console.WriteLine("Torrents: disco lento e pedaços fora de ordem, entrega só depois de gravar, também depois de cancelar: OK.");
    }

    /// <summary>
    /// Link magnet com os códigos v1 e v2, compartilhado por quem só fala v1. Quando as duas listas do torrent diferem, o
    /// motor recusava em silêncio e a busca não acabava; quando são iguais, o download ficava em "Verificando" para sempre.
    /// </summary>
    private static async Task HybridAsync(string root, string announce)
    {
        var random = new Random(23);
        var state = Path.Combine(root, "estado");
        foreach (var kind in new[] { "listas iguais", "preenchimento no fim", "outra ordem" })
        {
            var content = Path.Combine(root, "origem", kind);
            Directory.CreateDirectory(Path.Combine(content, "a"));
            var files = new Dictionary<string, byte[]> { ["a.txt"] = new byte[70_000], ["a/x.bin"] = new byte[900_000], ["b.bin"] = new byte[200_000] };
            foreach (var (name, bytes) in files)
            {
                random.NextBytes(bytes);
                File.WriteAllBytes(Path.Combine(content, name), bytes);
            }
            const int piece = 65536;
            var made = await new TorrentCreator(TorrentType.V1V2Hybrid) { PieceLength = piece }.CreateAsync(new TorrentFileSource(content));
            var info = (BEncodedDictionary)made["info"];
            var list = (BEncodedList)info["files"];
            BEncodedDictionary Filler(int size) => new() { ["attr"] = (BEncodedString)"p", ["length"] = (BEncodedNumber)size,
                ["path"] = new BEncodedList { (BEncodedString)".pad", (BEncodedString)size.ToString() } };
            string[] order = kind == "outra ordem" ? ["b.bin", "a/x.bin", "a.txt"] : ["a.txt", "a/x.bin", "b.bin"];
            if (kind != "listas iguais")
            {
                // Refaz a parte v1 como outros programas fazem.
                list.Clear();
                using var joined = new MemoryStream();
                foreach (var name in order)
                {
                    list.Add(new BEncodedDictionary { ["length"] = (BEncodedNumber)files[name].Length,
                        ["path"] = new BEncodedList(name.Split('/').Select(part => (BEncodedValue)(BEncodedString)part)) });
                    joined.Write(files[name]);
                    var rest = piece - files[name].Length % piece;
                    if (name == order[^1] && kind != "preenchimento no fim") continue;
                    list.Add(Filler(rest));
                    joined.Write(new byte[rest]);
                }
                info["pieces"] = new BEncodedString(joined.ToArray().Chunk(piece).SelectMany(System.Security.Cryptography.SHA1.HashData).ToArray());
            }
            var raw = info.Encode();
            var both = new InfoHashes(InfoHash.FromMemory(System.Security.Cryptography.SHA1.HashData(raw)), InfoHash.FromMemory(System.Security.Cryptography.SHA256.HashData(raw)));
            made["announce"] = (BEncodedString)announce;
            var data = made.Encode();
            var refused = false;
            try { Torrent.Load(data); } catch (Exception) { refused = true; }
            Check(refused == (kind != "listas iguais"), "o motor sozinho, com " + kind);

            using var engine = new ClientEngine(Local(root, "semeador " + kind, 0));
            var opened = HybridTorrents.Open(data);
            Check(!opened.InfoHashes.IsHybrid && opened.InfoHashes.V1 == both.V1, "híbrido usado pela parte v1");
            var seed = await engine.AddAsync(opened, Path.GetDirectoryName(content)!);
            await seed.HashCheckAsync(true);
            await UntilAsync(() => seed.State == MonoTorrent.Client.TorrentState.Seeding, "semeador híbrido");
            await using (var queue = new DownloadQueue(state))
            {
                queue.ConfigureTorrents(0, 0);
                var magnet = TorrentLinks.Build(both, kind, [announce]);
                Check(magnet.Contains("btih") && magnet.Contains("btmh"), "link com os dois códigos");
                var done = await FinishedAsync(queue, queue.AddTorrent(magnet, Path.Combine(root, "Torrents")));
                foreach (var (name, bytes) in files)
                    Check(File.ReadAllBytes(Path.Combine(done.Output!, name)).SequenceEqual(bytes), $"híbrido, {kind}, conteúdo de {name}");
                Check(Directory.EnumerateFiles(done.Output!, "*", SearchOption.AllDirectories).Count() == files.Count, "sem arquivos de preenchimento");
                Check(TorrentLinks.HashOf(queue.ShareLink(done.Id)) == TorrentLinks.HashOf(magnet), "mesmo torrent ao compartilhar");
            }
            await engine.StopAllAsync(TimeSpan.FromSeconds(2));
        }
        Console.WriteLine("Torrents: link v1+v2 com listas iguais, com preenchimento e em outra ordem: OK.");
    }

    /// <summary>uTP direto, nos dois sentidos ao mesmo tempo: limpo, perdendo pacotes, com leitor lento, IPv6, fechamento e lixo na porta.</summary>
    internal static async Task UtpLinkAsync()
    {
        foreach (var (address, loss, mb) in new[] { (IPAddress.Loopback, 0, 40), (IPAddress.Loopback, 5, 3), (IPAddress.IPv6Loopback, 1, 4) })
        {
            UtpSocket left = new(), right = new();
            left.Open(new(address, 0));
            right.Open(new(address, 0));
            var garbage = 0;
            right.Other += (data, _) => { if (data.Length == 7) garbage++; };
            var arrived = new TaskCompletionSource<UtpConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            right.Accepted += connection => arrived.TrySetResult(connection);
            var chance = new Random(5);
            UtpSocket.Lose = loss == 0 ? null : () => { lock (chance) return chance.Next(100) < loss; };
            try
            {
                var clock = Stopwatch.StartNew();
                var one = left.Connect(right.Local!)!;
                await one.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(8));
                await left.SendAsync(new byte[7], right.Local!);
                byte[] go = new byte[mb * 1_000_000 + 13], back = new byte[go.Length / 3];
                new Random(1).NextBytes(go);
                new Random(2).NextBytes(back);
                var sending = WriteAsync(one, go, 2080);
                var two = await arrived.Task.WaitAsync(TimeSpan.FromSeconds(8));
                var reply = WriteAsync(two, back, 16397);
                var far = ReadAsync(two, go.Length, slow: true);
                var near = ReadAsync(one, back.Length, slow: false);
                await Task.WhenAll(sending, reply, far, near).WaitAsync(TimeSpan.FromSeconds(50));
                Check((await far).SequenceEqual(go) && (await near).SequenceEqual(back), $"uTP com perda de {loss}%: conteúdo idêntico");
                Console.WriteLine($"  uTP {address}, perda {loss}%: {(go.Length + back.Length) / 1e6 / clock.Elapsed.TotalSeconds:0.0} MB/s");
                UtpSocket.Lose = null;
                await Task.Delay(100);
                one.Dispose();
                Check(await two.ReceiveAsync(new byte[10]).AsTask().WaitAsync(TimeSpan.FromSeconds(3)) == 0, "uTP: fim percebido pelo outro lado");
                two.Dispose();
                Check(left.Connections.IsEmpty && right.Connections.IsEmpty && (garbage == 1 || loss > 0), "uTP: nada fica aberto e o resto vai para a DHT");
            }
            finally
            {
                UtpSocket.Lose = null;
                left.Close();
                right.Close();
            }
        }
        // Ninguém do outro lado: desiste sozinho.
        var alone = new UtpSocket();
        alone.Open(new(IPAddress.Loopback, 0));
        var nobody = alone.Connect(new(IPAddress.Loopback, 9))!;
        Check(await FailsWithSocketAsync(nobody.ConnectAsync()), "uTP: sem resposta, desiste");
        Check(alone.Connections.IsEmpty, "uTP: desistência não deixa conexão");
        alone.Close();
        Console.WriteLine("Torrents: uTP com perda de pacotes, IPv6, leitor lento, fechamento e porta dividida com a DHT: OK.");

        static async Task WriteAsync(UtpConnection to, byte[] data, int step)
        {
            for (var at = 0; at < data.Length;)
            {
                var sent = await to.SendAsync(data.AsMemory(at, Math.Min(step, data.Length - at)));
                if (sent == 0) throw new IOException("uTP fechou no envio.");
                at += sent;
            }
        }
        static async Task<byte[]> ReadAsync(UtpConnection from, int size, bool slow)
        {
            var data = new byte[size];
            var paused = !slow;
            for (var at = 0; at < size;)
            {
                var got = await from.ReceiveAsync(data.AsMemory(at, Math.Min(5000, size - at)));
                if (got == 0) throw new IOException($"uTP fechou em {at} de {size}.");
                at += got;
                // Para de ler no meio até a janela encher: o outro lado precisa esperar e voltar.
                if (paused || at < size / 2) continue;
                paused = true;
                await Task.Delay(700);
            }
            return data;
        }
        static async Task<bool> FailsWithSocketAsync(Task task)
        {
            try { await task.WaitAsync(TimeSpan.FromSeconds(9)); return false; }
            catch (System.Net.Sockets.SocketException) { return true; }
        }
    }

    /// <summary>Torrent inteiro só por uTP, com perda de pacotes, entre dois motores como os do RBDM.</summary>
    private static async Task UtpSwarmAsync(string root, string announce)
    {
        var content = Path.Combine(root, "origem", "Só UDP");
        Directory.CreateDirectory(content);
        var bytes = new byte[12_000_000];
        new Random(31).NextBytes(bytes);
        File.WriteAllBytes(Path.Combine(content, "a.bin"), bytes);
        File.WriteAllBytes(Path.Combine(content, "b.bin"), bytes[..50_000]);
        var creator = new TorrentCreator(TorrentType.V1Only) { PieceLength = 128 * 1024 };
        creator.Announces.Add([announce]);
        var torrent = Torrent.Load(await creator.CreateAsync(new TorrentFileSource(content)));
        PeerTransport.UtpOnly = true;
        var chance = new Random(8);
        UtpSocket.Lose = () => { lock (chance) return chance.Next(100) < 1; };
        try
        {
            using var engine = new ClientEngine(Local(root, "semeador", 0), new PeerTransport().Apply(new Factories()));
            var seed = await engine.AddAsync(torrent, Path.GetDirectoryName(content)!);
            await seed.HashCheckAsync(true);
            await UntilAsync(() => seed.State == MonoTorrent.Client.TorrentState.Seeding, "semeador uTP");
            var before = PeerTransport.Opened;
            await using (var queue = new DownloadQueue(Path.Combine(root, "estado")))
            {
                queue.ConfigureTorrents(0, 0);
                var done = await FinishedAsync(queue, queue.AddTorrent(TorrentLinks.Build(torrent.InfoHashes, "Só UDP", [announce]), Path.Combine(root, "Torrents")));
                Check(File.ReadAllBytes(Path.Combine(done.Output!, "a.bin")).SequenceEqual(bytes), "torrent idêntico só por uTP");
            }
            Check(PeerTransport.Opened > before, "conexões uTP usadas");
            await engine.StopAllAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            UtpSocket.Lose = null;
            PeerTransport.UtpOnly = false;
        }
        Console.WriteLine("Torrents: link magnet e download inteiros só por uTP, com perda de pacotes: OK.");
    }

    private sealed class SlowWriter(int count) : IPieceWriter
    {
        public static volatile int Started;
        private readonly DiskWriter disk = new(count);
        public int OpenFiles => disk.OpenFiles;
        public int MaximumOpenFiles => disk.MaximumOpenFiles;
        public ReusableTask CloseAsync(ITorrentManagerFile file) => disk.CloseAsync(file);
        public ReusableTask<bool> ExistsAsync(ITorrentManagerFile file) => disk.ExistsAsync(file);
        public ReusableTask FlushAsync(ITorrentManagerFile file) => disk.FlushAsync(file);
        public ReusableTask MoveAsync(ITorrentManagerFile file, string path, bool overwrite) => disk.MoveAsync(file, path, overwrite);
        public ReusableTask<int> ReadAsync(ITorrentManagerFile file, long offset, Memory<byte> buffer) => disk.ReadAsync(file, offset, buffer);
        public ReusableTask SetMaximumOpenFilesAsync(int count) => disk.SetMaximumOpenFilesAsync(count);
        public void Dispose() => disk.Dispose();
        public async ReusableTask WriteAsync(ITorrentManagerFile file, long offset, ReadOnlyMemory<byte> buffer)
        {
            Interlocked.Increment(ref Started);
            await Task.Delay(1200);
            await disk.WriteAsync(file, offset, buffer);
        }
    }

    private static async Task SwarmAsync(string root)
    {
        // Rastreador mínimo: anota quem se anuncia e devolve os outros.
        var swarm = new ConcurrentDictionary<string, ConcurrentDictionary<int, byte>>();
        var keys = new ConcurrentBag<string>();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var tracker = builder.Build();
        tracker.Run(async context =>
        {
            if (context.Request.Path.Value!.EndsWith(".torrent"))
            {
                context.Response.ContentType = "application/octet-stream";
                await context.Response.SendFileAsync(Path.Combine(root, "pacote.torrent"));
                return;
            }
            var query = context.Request.QueryString.Value!;
            keys.Add(context.Request.Path.Value!);
            var id = query.Split("info_hash=")[1].Split('&')[0];
            var port = int.Parse(context.Request.Query["port"]!);
            var peers = swarm.GetOrAdd(id, _ => new());
            if (context.Request.Query["event"] == "stopped") peers.TryRemove(port, out _);
            else peers[port] = 0;
            var others = peers.Keys.Where(other => other != port).SelectMany(other => new byte[] { 127, 0, 0, 1, (byte)(other >> 8), (byte)other }).ToArray();
            await context.Response.Body.WriteAsync(new BEncodedDictionary { ["interval"] = (BEncodedNumber)60, ["min interval"] = (BEncodedNumber)1,
                ["peers"] = new BEncodedString(others) }.Encode());
        });
        await tracker.StartAsync();
        var announce = tracker.Urls.Single() + "/announce";
        await SlowDiskAsync(Path.Combine(root, "lento"), announce);
        swarm.Clear();
        await HybridAsync(Path.Combine(root, "hibrido"), announce);
        swarm.Clear();
        await UtpLinkAsync();
        await UtpSwarmAsync(Path.Combine(root, "utp"), announce);
        swarm.Clear();

        // Pacote com subpasta, arquivo vazio e um "vídeo" grande o bastante para pausar e assistir no meio.
        var content = Path.Combine(root, "Pacote de teste");
        Directory.CreateDirectory(Path.Combine(content, "extras"));
        var random = new Random(7);
        var video = new byte[24 * 1024 * 1024];
        random.NextBytes(video);
        var notes = new byte[70_000];
        random.NextBytes(notes);
        File.WriteAllBytes(Path.Combine(content, "filme.mp4"), video);
        File.WriteAllBytes(Path.Combine(content, "extras", "notas ção.txt"), notes);
        File.WriteAllBytes(Path.Combine(content, "vazio.txt"), []);
        var creator = new TorrentCreator(TorrentType.V1Only) { PieceLength = 256 * 1024 };
        creator.Announces.Add([announce]);
        await creator.CreateAsync(new TorrentFileSource(content), Path.Combine(root, "pacote.torrent"));
        var data = File.ReadAllBytes(Path.Combine(root, "pacote.torrent"));
        var torrent = Torrent.Load(data);
        var magnet = TorrentLinks.Build(torrent.InfoHashes, torrent.Name, [announce]);

        using var seeder = new ClientEngine(Local(root, "semeador", 6 * 1024 * 1024));
        var seed = await seeder.AddAsync(torrent, root);
        await seed.HashCheckAsync(true);
        await UntilAsync(() => seed.State == MonoTorrent.Client.TorrentState.Seeding, "semeador pronto");
        // O motor só passa a aplicar o limite de velocidade um segundo depois de ligar.
        await Task.Delay(1500);

        var state = Path.Combine(root, "estado");
        var downloads = Path.Combine(root, "Torrents");
        await using (var queue = new DownloadQueue(state))
        {
            queue.ConfigureTorrents(0, 0);
            queue.SetLimit(3 * 1024 * 1024);
            // 1. Só o link magnet: descobre os arquivos, pausa, retoma, assiste no meio e conclui.
            var id = queue.AddTorrent(magnet, downloads);
            var repeated = false;
            try { queue.AddTorrent(magnet, downloads); } catch (ArgumentException) { repeated = true; }
            Check(repeated, "mesmo torrent recusado duas vezes");
            await UntilAsync(() => Item(queue, id) is { Received: > 3_000_000 }, "torrent baixando");
            Check(Item(queue, id) is { Swarm.Peers: > 0, FileName: "Pacote de teste", Total: var total } && total == video.Length + notes.Length, "tamanho, nome e pares: " + Item(queue, id));
            Check(!Directory.Exists(Path.Combine(downloads, "Pacote de teste")), "destino vazio até concluir");
            // Cada computador conectado aparece como uma conexão, com nome, papel e tráfego próprios.
            var stats = Item(queue, id).Swarm!;
            Check(stats is { Peers: 1, Seeds: 1, Connected: [{ Seed: true, Percent: 100, Incoming: false, Client: "MonoTorrent" } link] } &&
                link.Address.StartsWith("127.0.0.1:") && link.Received > 0, "conexão com o seed: " + string.Join(", ", stats.Connected.AsEnumerable()));
            queue.Pause(id);
            await UntilAsync(() => Item(queue, id).State == Rbdm.Core.TransferState.Paused, "torrent pausado");
            var kept = Item(queue, id).Received;
            queue.Resume(id);
            await UntilAsync(() => Item(queue, id) is { State: Rbdm.Core.TransferState.Running, Swarm: { Phase: "", Peers: > 0 }, Received: > 0 }, "torrent retomado");
            Check(Item(queue, id).Received >= kept, "partes prontas aproveitadas ao retomar");

            var url = await queue.WatchAsync(id, CancellationToken.None);
            using var player = new HttpClient();
            var before = Item(queue, id).State;
            using (var far = new HttpRequestMessage(HttpMethod.Get, url))
            {
                far.Headers.Range = new RangeHeaderValue(video.Length - 100_000, null);
                using var part = await player.SendAsync(far);
                Check(part.StatusCode == HttpStatusCode.PartialContent && (await part.Content.ReadAsByteArrayAsync()).SequenceEqual(video[^100_000..]), "salto para o fim ao assistir");
            }
            Check(before == Rbdm.Core.TransferState.Running && url.StartsWith("http://127.0.0.1:"), "reprodução durante o download");
            Check((await player.GetAsync(new Uri(new Uri(url), "/outro"))).StatusCode == HttpStatusCode.NotFound, "endereço do player é secreto");
            // Lê o vídeo inteiro enquanto o download termina e o arquivo muda de lugar.
            byte[] watched;
            try { watched = await player.GetByteArrayAsync(url); }
            catch (HttpRequestException)
            {
                await Task.Delay(300);
                throw new InvalidOperationException("Vídeo cortado: " + Item(queue, id));
            }
            Check(watched.SequenceEqual(video), "vídeo inteiro pelo player");
            var done = await FinishedAsync(queue, id);
            Check(done.Output == Path.Combine(downloads, "Pacote de teste"), "entrega na pasta Torrents");
            Check(File.ReadAllBytes(Path.Combine(done.Output!, "filme.mp4")).SequenceEqual(video) &&
                File.ReadAllBytes(Path.Combine(done.Output!, "extras", "notas ção.txt")).SequenceEqual(notes) &&
                new FileInfo(Path.Combine(done.Output!, "vazio.txt")).Length == 0, "arquivos idênticos");
            Check((await player.GetByteArrayAsync(url)).SequenceEqual(video), "player continua depois de concluir");
            Check(!Directory.EnumerateDirectories(downloads, ".rbdm-*").Any() && !done.Seeding, "temporários apagados, sem compartilhar");
            if (OperatingSystem.IsWindows())
                Check(File.ReadAllText(Path.Combine(done.Output!, "filme.mp4") + ":Zone.Identifier").Contains("ZoneId=3"), "marca de internet");
            var share = queue.ShareLink(id);
            Check(TorrentLinks.HashOf(share) == TorrentLinks.HashOf(magnet) && share.Contains(Uri.EscapeDataString(announce)), "link magnet para compartilhar");
            Console.WriteLine("Torrents: magnet, pausa, retomada, assistir e entrega idêntica: OK.");

            queue.SetLimit(0);
            // 2. Só um arquivo escolhido, com o mesmo nome já no destino.
            var info = queue.Torrents.Known(TorrentLinks.HashOf(magnet))!;
            var notesIndex = info.Files.Single(file => file.Path.EndsWith("ção.txt")).Index;
            var one = await FinishedAsync(queue, queue.AddTorrent(magnet, downloads, [notesIndex]));
            Check(one.Output == Path.Combine(downloads, "Pacote de teste (1)") && one.Total == notes.Length &&
                Directory.EnumerateFiles(one.Output!, "*", SearchOption.AllDirectories).Single().EndsWith("notas ção.txt"), "só o arquivo escolhido");
            var recycled = "";
            queue.Remove(one.Id, path => { recycled = path; Directory.Delete(path, true); });
            Check(recycled == one.Output && queue.Torrents.Known(info.Hash) is not null, "remoção com a pasta");

            // 3. Cancelar no meio não deixa nada para trás.
            queue.SetLimit(3 * 1024 * 1024);
            var canceled = queue.AddTorrent(magnet, downloads);
            await UntilAsync(() => Item(queue, canceled) is { Received: > 1_000_000 }, "torrent a cancelar");
            Check(await queue.CancelAsync(canceled) && !Directory.EnumerateDirectories(downloads, ".rbdm-*").Any(), "cancelado sem sobras");
            queue.Remove(id);
            Check(queue.Torrents.Known(info.Hash) is null, "dados do torrent apagados com o item");
            Console.WriteLine("Torrents: escolha de arquivos, colisão de nome, remoção e cancelamento: OK.");

            queue.SetLimit(0);
            // 4. Compartilha depois de concluir e para na meta.
            queue.ConfigureTorrents(1, 0);
            var shared = await FinishedAsync(queue, queue.AddTorrent(magnet, downloads));
            Check(shared is { Seeding: true, KeepSeeding: false, CanSeed: true } && shared.Output!.EndsWith("(1)"), "compartilhando ao concluir");
            Check(!File.ReadAllText(Path.Combine(state, "queue.json")).Contains("CanSeed"), "estado sem campos calculados");

            // A chave Compartilhando: desliga, continua desligada, liga de novo e recusa quando falta o arquivo.
            await queue.SetSeedingAsync(shared.Id, false);
            Check(Item(queue, shared.Id) is { Seeding: false, KeepSeeding: false, CanSeed: true } && queue.Torrents.Stats(shared.Id) is null, "chave desligada");
            queue.ConfigureTorrents(1, 0);
            Check(!Item(queue, shared.Id).Seeding, "ajustes não religam a chave");
            var parked = shared.Output + "-fora";
            Directory.Move(shared.Output!, parked);
            Check(await FailsAsync(() => queue.SetSeedingAsync(shared.Id, true)) && !Item(queue, shared.Id).Seeding, "sem os arquivos não há o que compartilhar");
            Directory.Move(parked, shared.Output!);
            await queue.SetSeedingAsync(shared.Id, true);
            Check(Item(queue, shared.Id) is { Seeding: true, KeepSeeding: true }, "chave ligada de novo");
            // Ligada à mão, vale mesmo com o compartilhamento automático desativado.
            queue.ConfigureTorrents(0, 0);
            await Task.Delay(300);
            Check(Item(queue, shared.Id).Seeding, "chave manual vale mais que a meta");
        }
        await using (var queue = new DownloadQueue(state))
        {
            queue.ConfigureTorrents(0, 0);
            Check(Item(queue, queue.Snapshot().Single().Id) is { Seeding: true, KeepSeeding: true }, "chave ligada volta na próxima execução");
            var id = queue.Snapshot().Single().Id;
            await queue.SetSeedingAsync(id, false);
            Check(!Item(queue, id).Seeding, "desligada na nova execução");
            // Volta ao modo automático, com meta, para a próxima parte.
            queue.ConfigureTorrents(1, 0);
        }
        var saved = Path.Combine(state, "queue.json");
        File.WriteAllText(saved, File.ReadAllText(saved).Replace("\"Seeding\":false", "\"Seeding\":true"));
        // O semeador original sai: tudo o que o segundo RBDM receber vem do primeiro, já numa nova execução.
        await seed.StopAsync();
        swarm.Clear();
        await using (var first = new DownloadQueue(state))
        await using (var second = new DownloadQueue(Path.Combine(root, "estado2")))
        {
            first.ConfigureTorrents(1, 0);
            second.ConfigureTorrents(0, 0);
            var owner = first.Snapshot().Single();
            Check(owner.Seeding, "compartilhamento retomado na nova execução");
            await UntilAsync(() => swarm.Values.Any(peers => !peers.IsEmpty), "semeador anunciado");
            // O limite de velocidade só passa a valer um segundo depois de o motor ligar.
            await Task.Delay(1500);
            first.ConfigureTorrents(-1, 6 * 1024 * 1024);
            // Quem chega antes do semeador não acha ninguém; "procurar mais fontes" pergunta de novo sem esperar o intervalo.
            var ring = swarm.Values.Single(peers => !peers.IsEmpty);
            var port = ring.Keys.Single();
            ring.Clear();
            var late = second.AddTorrent(first.ShareLink(owner.Id), Path.Combine(root, "outro PC"));
            await UntilAsync(() => Item(second, late).Swarm is { Phase: "Buscando informações" } && !ring.IsEmpty, "link magnet sem fontes no começo");
            ring[port] = 0;
            var early = await second.FindPeersAsync(late, CancellationToken.None);
            Check(early.Connected == 1, "busca durante a etapa do link magnet: " + early);
            await second.CancelAsync(late);
            // O mesmo com a lista de arquivos já conhecida.
            second.Torrents.Import(data);
            ring.Clear();
            late = second.AddTorrent(first.ShareLink(owner.Id), Path.Combine(root, "outro PC"));
            await UntilAsync(() => Item(second, late).Swarm is { Phase: "Procurando pares" } && !ring.IsEmpty, "torrent sem fontes no começo");
            ring[port] = 0;
            var search = await second.FindPeersAsync(late, CancellationToken.None);
            Check(search is { Found: 1, Connected: 1 }, "busca manual achou a fonte: " + search);
            Check(await FailsAsync(() => second.FindPeersAsync(late, CancellationToken.None)), "buscas seguidas respeitam os rastreadores");
            await UntilAsync(() => Item(first, owner.Id).Swarm is { Peers: 1, Seeds: 0, Connected: [{ Seed: false, Incoming: true, Sent: > 0 }] }, "quem baixa aparece para quem compartilha");
            var copy = await FinishedAsync(second, late);
            Check(File.ReadAllBytes(Path.Combine(copy.Output!, "filme.mp4")).SequenceEqual(video), "baixado a partir de outro RBDM pelo link compartilhado");
            Check(Item(first, owner.Id).Seeding, "sem meta, continua compartilhando");
            first.ConfigureTorrents(1, 0);
            await UntilAsync(() => !Item(first, owner.Id).Seeding, "parada ao atingir a meta");
            Check(Item(first, owner.Id).Uploaded >= video.Length, "total enviado registrado");
        }
        Console.WriteLine("Torrents: compartilhamento, nova execução, meta e link entre dois RBDM: OK.");

        // 5. Torrent privado: a chave pessoal do rastreador nunca aparece no link nem na fila.
        var secret = tracker.Urls.Single() + "/CHAVEPESSOAL/announce";
        var hidden = new TorrentCreator(TorrentType.V1Only) { PieceLength = 256 * 1024, Private = true };
        hidden.Announces.Add([secret]);
        var one2 = Path.Combine(content, "filme.mp4");
        using var stream = new MemoryStream();
        await hidden.CreateAsync(new TorrentFileSource(one2), stream);
        var closed = await seeder.AddAsync(Torrent.Load(stream.ToArray()), content);
        await closed.HashCheckAsync(true);
        var privateState = Path.Combine(root, "privado");
        await using (var queue = new DownloadQueue(privateState))
        {
            queue.ConfigureTorrents(0, 0);
            var info = queue.Torrents.Import(stream.ToArray());
            var done = await FinishedAsync(queue, queue.AddTorrent(info.Magnet, downloads));
            var refused = false;
            try { queue.ShareLink(done.Id); } catch (InvalidOperationException) { refused = true; }
            Check(info.Private && refused && !File.ReadAllText(Path.Combine(privateState, "queue.json")).Contains("CHAVEPESSOAL"), "chave pessoal protegida");
            Check(File.ReadAllBytes(done.Output!).SequenceEqual(video) && Path.GetFileName(done.Output) == "filme.mp4", "torrent de um arquivo só");
            Check(keys.Any(path => path.Contains("CHAVEPESSOAL")), "rastreador privado consultado");
        }
        await closed.StopAsync();
        Console.WriteLine("Torrents: privado sem vazar a chave e arquivo único: OK.");
    }

    /// <summary>Uso manual: baixa um torrent público e legal para conferir DHT e rastreadores reais.</summary>
    public static async Task PublicAsync(string link, bool utpOnly = false)
    {
        PeerTransport.UtpOnly = utpOnly;
        var searched = false;
        var root = Path.Combine(Path.GetTempPath(), "rbdm-torrent-real-" + Guid.NewGuid().ToString("N"));
        await using (var queue = new DownloadQueue(Path.Combine(root, "estado")))
        {
            queue.ConfigureTorrents(0, 1024 * 1024);
            var clock = Stopwatch.StartNew();
            if (TorrentLinks.IsTorrentUrl(link))
            {
                using var engine = new TransferEngine();
                link = queue.Torrents.Import(await engine.ReadTorrentAsync(link, CancellationToken.None)).Magnet;
            }
            var id = queue.AddTorrent(link, Path.Combine(root, "Torrents"));
            while (clock.Elapsed < TimeSpan.FromSeconds(55))
            {
                await Task.Delay(5000);
                var item = Item(queue, id);
                Console.WriteLine($"{clock.Elapsed.TotalSeconds,4:0}s {item.State} {item.FileName} {item.Received / 1e6:0.0}/{item.Total / 1e6:0.0} MB conexões={item.Swarm?.Peers} seeds={item.Swarm?.Seeds} em espera={item.Swarm?.Waiting} uTP={PeerTransport.Opened} {item.Swarm?.Phase} {item.Error}");
                if (item.State is Rbdm.Core.TransferState.Completed or Rbdm.Core.TransferState.Failed) break;
                if (searched || clock.Elapsed < TimeSpan.FromSeconds(15) || item.Swarm is not { Peers: > 0 }) continue;
                searched = true;
                try { Console.WriteLine($"     busca manual: {await queue.FindPeersAsync(id, CancellationToken.None)}"); }
                catch (IOException ex) { Console.WriteLine("     busca manual: " + ex.Message); }
            }
        }
        Directory.Delete(root, true);
    }

    private static EngineSettings Local(string root, string name, int upload) => new EngineSettingsBuilder
    {
        CacheDirectory = Path.Combine(root, name), AllowPortForwarding = false, AllowLocalPeerDiscovery = false, DhtEndPoint = null,
        AutoSaveLoadDhtCache = false, AutoSaveLoadFastResume = false, ListenEndPoints = new() { ["ipv4"] = new(IPAddress.Loopback, 0) },
        MaximumUploadRate = upload
    }.ToSettings();

    private static async Task<bool> FailsAsync(Func<Task> action)
    {
        try { await action(); return false; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { return true; }
    }

    private static Transfer Item(DownloadQueue queue, Guid id) => queue.Snapshot().Single(item => item.Id == id);

    private static async Task<Transfer> FinishedAsync(DownloadQueue queue, Guid id)
    {
        await UntilAsync(() => Item(queue, id).State is Rbdm.Core.TransferState.Completed or Rbdm.Core.TransferState.Failed, "conclusão");
        var item = Item(queue, id);
        Check(item.State == Rbdm.Core.TransferState.Completed, "torrent concluído: " + item.Error);
        return item;
    }

    private static async Task UntilAsync(Func<bool> ready, string what)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(60); await Task.Delay(50))
            if (ready()) return;
        throw new Exception("Tempo esgotado: " + what);
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception("Falhou: " + what);
    }
}
