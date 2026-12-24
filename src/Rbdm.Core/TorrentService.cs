using System.Collections;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MonoTorrent;
using MonoTorrent.Client;

namespace Rbdm.Core;

/// <summary>O que o torrent está fazendo agora. Phase é um texto traduzível, vazio quando só baixa.</summary>
public sealed record TorrentStats(string Phase, int Peers, int Seeds, long Uploaded, long UploadRate, bool Seeding = false)
{
    /// <summary>Uma linha por computador conectado, os mais rápidos primeiro.</summary>
    public PeerStats[] Connected { get; init; } = [];
    /// <summary>Computadores já encontrados que ainda não foram conectados.</summary>
    public int Waiting { get; init; }
    /// <summary>Uma busca por mais fontes está em andamento.</summary>
    public bool Searching { get; init; }
}

/// <summary>Um computador conectado. Seed tem o torrent inteiro; os demais (leechers) ainda estão baixando.</summary>
public sealed record PeerStats(string Address, string Client, bool Seed, bool Incoming, double Percent,
    long Received, long Sent, long DownloadRate, long UploadRate);

/// <summary>Resultado de uma busca: quantas fontes novas apareceram e quantas estão conectadas agora.</summary>
public sealed record PeerSearch(int Found, int Connected);

/// <summary>
/// Baixa e compartilha torrents. Os dados ficam na pasta temporária do download e só vão para o destino depois de
/// completos e conferidos pelo hash de cada parte, como nos demais downloads. O motor só liga quando há torrent.
/// </summary>
public sealed class TorrentService : IAsyncDisposable
{
    private const string Receipt = "destination.json";
    private const string ResumeFile = "resume.dat";
    private const int MaxTorrentFile = 16 * 1024 * 1024;
    private static readonly TimeSpan StopTime = TimeSpan.FromSeconds(4);
    /// <summary>
    /// Limites altos de propósito: cada fonte encontrada vira uma conexão. O motor guarda até 50 fontes além do limite
    /// do torrent, então um limite baixo também jogaria fora parte do que os rastreadores informam.
    /// </summary>
    private const int EngineConnections = 1000, TorrentConnections = 500, ConnectionAttempts = 200;
    /// <summary>Abaixo disto, a busca é repetida sozinha.</summary>
    private const int FewPeers = 30;
    /// <summary>Intervalo mínimo entre buscas: os rastreadores bloqueiam quem insiste.</summary>
    internal static TimeSpan SearchInterval { get; set; } = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan AutomaticSearch = TimeSpan.FromMinutes(5), MetadataRound = TimeSpan.FromSeconds(90);

    /// <summary>Rastreadores públicos: só entram em torrents públicos, para achar pares mais rápido.</summary>
    internal static string[] PublicTrackers { get; set; } =
    [
        "udp://tracker.opentrackr.org:1337/announce", "udp://open.demonii.com:1337/announce",
        "udp://open.stealth.si:80/announce", "udp://tracker.torrent.eu.org:451/announce",
        "udp://exodus.desync.com:6969/announce", "udp://explodie.org:6969/announce",
        "udp://tracker.dler.org:6969/announce", "udp://tracker.qu.ax:6969/announce",
        "udp://tracker.theoks.net:6969/announce", "udp://tracker.bittor.pw:1337/announce",
        "udp://tracker.tryhackx.org:6969/announce", "udp://tracker-udp.gbitt.info:80/announce",
        "udp://tracker.gmi.gd:6969/announce", "udp://tracker.filemail.com:6969/announce",
        "udp://leet-tracker.moe:1337/announce"
    ];
    /// <summary>Os testes usam só este computador: sem DHT, sem portas no roteador e sem rastreadores públicos.</summary>
    internal static bool LocalOnly { get; set; }
    /// <summary>Os testes trocam a gravação em disco por uma lenta.</summary>
    internal static Factories? Parts { get; set; }

    private readonly string folder;
    private readonly SemaphoreSlim starting = new(1, 1);
    private readonly Dictionary<string, SemaphoreSlim> locks = [];
    private readonly Dictionary<Guid, Session> sessions = [];
    private readonly Lock gate = new();
    private ClientEngine? engine;
    private long downloadLimit, uploadLimit = 2 * 1024 * 1024;
    private double ratio = 1;
    private bool closing;

    /// <summary>O compartilhamento terminou, com o total enviado.</summary>
    public event Action<Guid, long>? SeedingStopped;

    public TorrentService(string folder) => this.folder = folder;

    private sealed class Session(string hash, CancellationTokenSource stop)
    {
        public string Hash => hash;
        public CancellationTokenSource Stop => stop;
        public Task Task { get; set; } = Task.CompletedTask;
        public TorrentManager? Manager;
        /// <summary>Trocar a ordem das partes exige parar e ligar o torrent; o encerramento espera essa troca.</summary>
        public SemaphoreSlim Switching { get; } = new(1, 1);
        public TorrentStats Stats = new("", 0, 0, 0, 0);
        /// <summary>Ligado à mão pelo usuário: compartilha mesmo depois da meta.</summary>
        public volatile bool Always;
        public volatile bool Searching;
        public long LastSearch = Environment.TickCount64;
        public bool Searched;
        /// <summary>Recomeça a busca da lista de arquivos de um link magnet, enquanto ela não chega.</summary>
        public Action? Restart;
        public MediaServer? Media;
        public Func<long, Memory<byte>, CancellationToken, Task<int>>? Read;
    }

    /// <summary>Ratio: 0 não compartilha depois de concluir, negativo não tem limite.</summary>
    public void Configure(double seedRatio, long maxUpload)
    {
        Guid[] ended = [];
        lock (gate)
        {
            ratio = seedRatio;
            uploadLimit = maxUpload;
            if (seedRatio == 0) ended = sessions.Where(s => s.Value.Stats.Seeding && !s.Value.Always).Select(s => s.Key).ToArray();
        }
        foreach (var id in ended) _ = StopSeedingAsync(id);
        _ = ApplyLimitsAsync();
    }

    internal void SetLimit(long bytesPerSecond)
    {
        lock (gate)
        {
            if (downloadLimit == bytesPerSecond) return;
            downloadLimit = bytesPerSecond;
        }
        _ = ApplyLimitsAsync();
    }

    private async Task ApplyLimitsAsync()
    {
        await starting.WaitAsync();
        try
        {
            if (engine is null || closing) return;
            var settings = new EngineSettingsBuilder(engine.Settings);
            lock (gate) (settings.MaximumDownloadRate, settings.MaximumUploadRate) = (Rate(downloadLimit), Rate(uploadLimit));
            await engine.UpdateSettingsAsync(settings.ToSettings());
        }
        catch (Exception ex) when (ex is ObjectDisposedException or TorrentException) { }
        finally { starting.Release(); }
    }

    private static int Rate(long limit) => (int)Math.Clamp(limit, 0, int.MaxValue);

    private async Task<ClientEngine> EngineAsync()
    {
        await starting.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(closing, this);
            if (engine is not null) return engine;
            Directory.CreateDirectory(folder);
            var port = FreePort();
            var settings = new EngineSettingsBuilder
            {
                CacheDirectory = Path.Combine(folder, "cache"),
                AutoSaveLoadFastResume = false, AutoSaveLoadMagnetLinkMetadata = false, AutoSaveLoadDhtCache = !LocalOnly,
                AllowPortForwarding = !LocalOnly, AllowLocalPeerDiscovery = !LocalOnly,
                DhtEndPoint = LocalOnly ? null : new IPEndPoint(IPAddress.Any, port),
                ListenEndPoints = LocalOnly ? new() { ["ipv4"] = new(IPAddress.Loopback, 0) } :
                    new() { ["ipv4"] = new(IPAddress.Any, port), ["ipv6"] = new(IPAddress.IPv6Any, port) },
                MaximumConnections = EngineConnections, MaximumHalfOpenConnections = ConnectionAttempts, ConnectionTimeout = TimeSpan.FromSeconds(5),
                // Sem cache: o motor grava os pedaços dele sem esperar nem avisar, e um arquivo podia ser entregue antes do fim da
                // gravação. Assim, uma parte só conta como pronta depois de estar no disco. O Windows já faz o cache necessário.
                DiskCacheBytes = 0,
                WebSeedDelay = TimeSpan.FromSeconds(10)
            };
            lock (gate) (settings.MaximumDownloadRate, settings.MaximumUploadRate) = (Rate(downloadLimit), Rate(uploadLimit));
            return engine = new ClientEngine(settings.ToSettings(), new PeerTransport().Apply(Parts ?? new Factories()));
        }
        finally { starting.Release(); }
    }

    /// <summary>Mesma porta a cada execução, para os pares conhecidos reencontrarem este computador.</summary>
    private static int FreePort()
    {
        if (LocalOnly) return 0;
        var seed = SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName + "\\" + Environment.UserName));
        var port = 50000 + BitConverter.ToUInt16(seed) % 10000;
        var used = IPGlobalProperties.GetIPGlobalProperties();
        var busy = used.GetActiveTcpListeners().Concat(used.GetActiveUdpListeners()).Select(point => point.Port).ToHashSet();
        while (busy.Contains(port)) port++;
        return port;
    }

    // ---- Metadados -------------------------------------------------------------------------------------------

    private string FileOf(string hash) => hash.Length is 40 or 64 && hash.All(Uri.IsHexDigit)
        ? Path.Combine(folder, hash.ToUpperInvariant() + ".torrent") : throw new ArgumentException("Torrent inválido.");

    /// <summary>Lê e guarda um arquivo .torrent.</summary>
    public TorrentInfo Import(byte[] data)
    {
        if (data.Length is 0 or > MaxTorrentFile) throw new IOException("O arquivo .torrent está vazio ou é grande demais.");
        var torrent = Load(data);
        var info = Describe(torrent);
        Directory.CreateDirectory(folder);
        TransferEngine.WriteAtomic(FileOf(info.Hash), data);
        return info;
    }

    /// <summary>Conteúdo já conhecido deste torrent, sem usar a rede.</summary>
    public TorrentInfo? Known(string hash)
    {
        try { return Stored(hash) is { } torrent ? Describe(torrent) : null; }
        catch (IOException) { return null; }
    }

    private Torrent? Stored(string hash)
    {
        var path = FileOf(hash);
        if (!File.Exists(path)) return null;
        try
        {
            var torrent = Load(File.ReadAllBytes(path));
            return TorrentLinks.Key(torrent.InfoHashes).Equals(hash, StringComparison.OrdinalIgnoreCase) ? torrent : null;
        }
        catch (InvalidDataException) { return null; }
    }

    private static Torrent Load(byte[] data)
    {
        try
        {
            var torrent = HybridTorrents.Open(data);
            return torrent.Files.Count > 0 ? torrent : throw new InvalidDataException("O torrent não tem arquivos.");
        }
        catch (Exception ex) when (ex is not (IOException or OutOfMemoryException))
        { throw new InvalidDataException("O arquivo .torrent não é válido."); }
    }

    private static TorrentInfo Describe(Torrent torrent) => new(TorrentLinks.Key(torrent.InfoHashes), DownloadRequest.CleanName(torrent.Name),
        torrent.Size, torrent.Files.Select((file, index) => new TorrentFile(index, file.Path.Replace('\\', '/'), file.Length)).ToArray(),
        // Em torrent privado, o endereço do rastreador carrega a chave pessoal da conta: não entra no link.
        torrent.IsPrivate, TorrentLinks.Build(torrent.InfoHashes, torrent.Name,
            torrent.IsPrivate ? null : torrent.AnnounceUrls.SelectMany(tier => tier), torrent.IsPrivate ? null : torrent.HttpSeeds.Select(uri => uri.OriginalString)));

    /// <summary>Busca nos outros computadores a lista de arquivos de um link magnet.</summary>
    public Task<TorrentInfo> FetchAsync(string magnet, CancellationToken token) => FetchAsync(magnet, null, token);

    private async Task<TorrentInfo> FetchAsync(string magnet, Session? session, CancellationToken token)
    {
        var hash = TorrentLinks.HashOf(magnet);
        if (Known(hash) is { } known) return known;
        var single = LockFor(hash);
        await single.WaitAsync(token);
        try
        {
            if (Known(hash) is { } found) return found;
            var link = HybridTorrents.Simplify(TorrentLinks.Parse(magnet)!);
            // Um link com rastreador próprio pode ser de torrent privado: não é anunciado em rastreadores públicos.
            if (link.AnnounceUrls.Count == 0 && !LocalOnly)
                link = new MagnetLink(link.InfoHashes, link.Name, PublicTrackers, link.Webseeds, link.Size);
            var current = await EngineAsync();
            while (true)
            {
                // O motor recusa o mesmo torrent duas vezes; a etapa anterior pode ainda estar saindo.
                for (var attempt = 0; current.Contains(link.InfoHashes) && attempt < 50; attempt++) await Task.Delay(100, token);
                // Sem resposta, recomeça: cada tentativa pergunta de novo aos rastreadores e à DHT, que mudam a todo instante.
                using var round = CancellationTokenSource.CreateLinkedTokenSource(token);
                round.CancelAfter(MetadataRound);
                if (session is not null) lock (session) session.Restart = round.Cancel;
                try { return Import(await HybridTorrents.FetchAsync(current, link, round.Token)); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                finally { if (session is not null) lock (session) session.Restart = null; }
            }
        }
        catch (TorrentException ex) { throw new IOException("Não foi possível abrir o torrent. " + ex.Message); }
        finally { single.Release(); }
    }

    private SemaphoreSlim LockFor(string hash)
    {
        lock (gate) return locks.TryGetValue(hash, out var single) ? single : locks[hash] = new(1, 1);
    }

    internal void Forget(string hash)
    {
        try { File.Delete(FileOf(hash)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---- Download --------------------------------------------------------------------------------------------

    public TorrentStats? Stats(Guid id)
    {
        lock (gate) return sessions.TryGetValue(id, out var session) ? session.Stats : null;
    }

    private Session Open(Guid id, string hash, CancellationToken token)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            if (sessions.Values.Any(other => other.Hash == hash)) throw new IOException("Este torrent já está em andamento.");
            return sessions[id] = new Session(hash, CancellationTokenSource.CreateLinkedTokenSource(token));
        }
    }

    private void Close(Guid id, Session session)
    {
        lock (gate)
            if (sessions.GetValueOrDefault(id) == session) sessions.Remove(id);
    }

    internal async Task<string> DownloadAsync(Transfer transfer, SourceMeter meter, Action<long> sent, Action<TorrentInfo> known,
        Action<string, long?, long> report, CancellationToken token)
    {
        var request = transfer.Request;
        var choice = request.Torrent!;
        var work = transfer.WorkDirectory;
        var data = Path.Combine(work, "data");
        if (Recover(transfer, data) is { } recovered)
        {
            report(Path.GetFileName(recovered), transfer.Total, transfer.Total ?? 0);
            return recovered;
        }
        var session = Open(transfer.Id, choice.Hash, token);
        try
        {
            session.Stats = new("Buscando informações", 0, 0, transfer.Uploaded, 0);
            var info = await FetchAsync(request.Url, session, token);
            known(info);
            var wanted = info.Files.Where(file => choice.Files is null || choice.Files.Contains(file.Index)).ToArray();
            if (wanted.Length == 0) throw new IOException("Escolha ao menos um arquivo do torrent.");
            var total = wanted.Sum(file => file.Size);
            report(info.Name, total, 0);

            Directory.CreateDirectory(data);
            if (File.GetAttributes(work).HasFlag(FileAttributes.ReparsePoint) || File.GetAttributes(data).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("A pasta temporária é um redirecionamento. Escolha outro destino.");
            EnsureSpace(data, total);

            var torrent = Stored(choice.Hash) ?? throw new IOException("Os dados do torrent não foram encontrados. Tente de novo.");
            var current = await EngineAsync();
            var settings = new TorrentSettingsBuilder { CreateContainingDirectory = false, MaximumConnections = TorrentConnections, UploadSlots = 16 }.ToSettings();
            var manager = choice.Sequential ? await current.AddStreamingAsync(torrent, data, settings) : await current.AddAsync(torrent, data, settings);
            var paths = manager.Files.Select(file => RelativeTo(data, file.FullPath)).ToArray();
            try
            {
                var selected = wanted.Select(file => file.Index).ToHashSet();
                for (var index = 0; index < manager.Files.Count; index++)
                    if (!selected.Contains(index)) await manager.SetFilePriorityAsync(manager.Files[index], Priority.DoNotDownload);
                await LoadResumeAsync(manager, work);
                if (!torrent.IsPrivate && !LocalOnly) await AddTrackersAsync(manager, torrent);
                // Uma gravação atrasada da vez anterior ainda pode ter deixado conta depois da parada.
                ForgetChecks(current, manager);
                await manager.StartAsync();
                session.Manager = manager;
                await FollowAsync(session, transfer, manager, wanted, total, meter, (done) => report(info.Name, total, done), token);
            }
            finally
            {
                await session.Switching.WaitAsync(CancellationToken.None);
                session.Read = null;
                var started = session.Manager is not null;
                session.Manager = null;
                await ReleaseAsync(current, manager, started ? work : null);
                session.Switching.Release();
            }
            token.ThrowIfCancellationRequested();
            session.Stats = session.Stats with { Phase = "Finalizando", Peers = 0, Seeds = 0, UploadRate = 0, Connected = [], Waiting = 0, Searching = false };
            var output = await PublishAsync(transfer, data, info, paths, wanted, token);
            // Quem está assistindo continua do mesmo ponto, agora no arquivo final.
            if (session.Media is not null && Largest(wanted) is { } media)
                ServeFinal(session, info.Files.Length == 1 ? output : Path.Combine(output, paths[media.Index]));
            return output;
        }
        catch (TorrentException ex) { throw new IOException("O torrent parou. " + ex.Message); }
        finally
        {
            Close(transfer.Id, session);
            sent(session.Stats.Uploaded);
            // Concluído, o player continua no arquivo final até o item sair da lista ou o aplicativo fechar.
            if (session.Media is { } player)
                lock (gate)
                    if (session.Read is null || closing) player.Dispose();
                    else players[transfer.Id] = player;
        }
    }

    private static string RelativeTo(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar)[0] is ".." or "."
            ? throw new IOException("O torrent tenta gravar fora da pasta de destino e foi recusado.") : relative;
    }

    private static void EnsureSpace(string data, long total)
    {
        try
        {
            var present = Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length);
            var free = new DriveInfo(Path.GetPathRoot(data)!).AvailableFreeSpace;
            if (total - present > free)
                throw new IOException($"Faltam {Math.Ceiling((total - present - free) / 1048576d):N0} MB livres no disco para este torrent.");
        }
        catch (ArgumentException) { /* Pasta de rede: o Windows avisa se faltar espaço. */ }
    }

    private static async Task AddTrackersAsync(TorrentManager manager, Torrent torrent)
    {
        var present = torrent.AnnounceUrls.SelectMany(tier => tier).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var tracker in PublicTrackers.Where(url => !present.Contains(url)))
            await manager.TrackerManager.AddTrackerAsync(new Uri(tracker));
    }

    /// <summary>
    /// O registro das partes prontas só vale depois de uma pausa normal, quando tudo já foi gravado. Ele é apagado ao
    /// iniciar: depois de uma queda de energia, as partes são conferidas de novo em vez de presumidas.
    /// </summary>
    private static async Task LoadResumeAsync(TorrentManager manager, string work)
    {
        var path = Path.Combine(work, ResumeFile);
        if (!File.Exists(path)) return;
        var valid = FastResume.TryLoad(path, out var resume);
        File.Delete(path);
        if (!valid || resume is null || resume.InfoHashes != manager.InfoHashes || resume.Bitfield.Length != manager.Bitfield.Length) return;
        if (manager.Files.Where(file => file.Length > 0 && Enumerable.Range(file.StartPieceIndex, file.PieceCount).Any(piece => resume.Bitfield[piece]))
            .All(file => File.Exists(file.FullPath) || file.Priority == Priority.DoNotDownload))
            await manager.LoadFastResumeAsync(resume);
    }

    private static async Task ReleaseAsync(ClientEngine engine, TorrentManager manager, string? work)
    {
        var failed = manager.State == MonoTorrent.Client.TorrentState.Error;
        try
        {
            if (manager.State != MonoTorrent.Client.TorrentState.Stopped) await manager.StopAsync(StopTime);
            if (work is not null && !failed && manager.HashChecked && Directory.Exists(work))
                await File.WriteAllBytesAsync(Path.Combine(work, ResumeFile), (await manager.SaveFastResumeAsync()).Encode());
        }
        catch (Exception ex) when (ex is TorrentException or OperationCanceledException or IOException or UnauthorizedAccessException) { }
        ForgetChecks(engine, manager);
        try { await engine.RemoveAsync(manager, RemoveMode.KeepAllData); }
        catch (Exception ex) when (ex is TorrentException or ObjectDisposedException) { }
    }

    /// <summary>
    /// O motor confere cada pedaço enquanto ele chega e guarda essa conta pelo código do torrent, sem apagá-la ao parar.
    /// Cancelado no meio e baixado de novo, um pedaço saía como conferido sem estar no disco: arquivo faltando, ou
    /// completo só no nome. O MonoTorrent não oferece como apagar (3.0.2 e as versões de teste), então é feito por dentro.
    /// Devolve falso se a biblioteca mudar por dentro; os testes conferem.
    /// </summary>
    internal static bool ForgetChecks(ClientEngine engine, TorrentManager manager)
    {
        if (manager.Torrent is not { } torrent) return true;
        const BindingFlags inside = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var box = typeof(DiskManager).GetField("IncrementalHashes", inside)?.GetValue(engine.DiskManager);
        object?[] value = [null];
        if (box?.GetType().GetMethod("Enter", inside)?.Invoke(box, value) is not IDisposable entered) return false;
        using (entered)
        {
            if (value[0] is not IDictionary checks) return false;
            for (var piece = 0; piece < torrent.PieceCount && checks.Count > 0; piece++) checks.Remove(((ITorrentManagerInfo)manager, piece));
            return true;
        }
    }

    // ---- Fontes ----------------------------------------------------------------------------------------------

    private static async Task<PeerStats[]> ConnectedAsync(TorrentManager manager) => (await manager.GetPeersAsync())
        // Quem ainda não respondeu ao cumprimento não tem nome nem partes: não conta como conexão pronta.
        .Where(peer => peer.IsConnected && peer.PeerID is { } id && id.Span.Length > 0)
        .Select(peer => new PeerStats(peer.Uri.Host.Trim('[', ']') + ":" + peer.Uri.Port, ClientName(peer.ClientApp),
            peer.IsSeeder, peer.ConnectionDirection == Direction.Incoming, peer.IsSeeder ? 100 : peer.BitField.PercentComplete,
            peer.Monitor.DataBytesReceived, peer.Monitor.DataBytesSent, peer.Monitor.DownloadRate, peer.Monitor.UploadRate))
        .OrderByDescending(peer => peer.DownloadRate + peer.UploadRate).ThenByDescending(peer => peer.Received + peer.Sent)
        .ThenByDescending(peer => peer.Seed).ThenBy(peer => peer.Address, StringComparer.Ordinal).ToArray();

    private static string ClientName(Software software) =>
        software.Client == ClientApp.Unknown ? "" : software.Client.ToString();

    /// <summary>
    /// Procura mais fontes agora: pergunta de novo a todos os rastreadores, à rede DHT e à rede local. Em torrent
    /// privado, só aos rastreadores dele. As fontes novas são conectadas pelo motor assim que chegam.
    /// </summary>
    public async Task<PeerSearch> FindPeersAsync(Guid id, CancellationToken token)
    {
        Session? session;
        lock (gate) sessions.TryGetValue(id, out session);
        if (session is null) throw new IOException("Aguarde o torrent se conectar para procurar mais fontes.");
        var manager = session.Manager;
        lock (session)
        {
            if (manager is null && session.Restart is null) throw new IOException("Aguarde o torrent se conectar para procurar mais fontes.");
            if (session.Searching) throw new IOException("Já existe uma busca por fontes em andamento.");
            if (session.Searched && Environment.TickCount64 - session.LastSearch < SearchInterval.TotalMilliseconds)
                throw new IOException("A última busca acabou de terminar. Aguarde um minuto para os rastreadores aceitarem outra.");
            session.Searching = session.Searched = true;
            if (manager is null) session.Restart!();
        }
        if (manager is null)
            try
            {
                var arrived = 0;
                for (var clock = Environment.TickCount64; arrived == 0 && Environment.TickCount64 - clock < 20_000 && Stats(id) is not null;)
                {
                    await Task.Delay(200, token);
                    arrived = Math.Max(session.Stats.Peers, session.Manager?.OpenConnections ?? 0);
                }
                return new(arrived, arrived);
            }
            finally { (session.LastSearch, session.Searching) = (Environment.TickCount64, false); }
        var found = 0;
        void Count(object? sender, PeersAddedEventArgs args) => Interlocked.Add(ref found, args.NewPeers);
        manager.PeersFound += Count;
        try
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(token, session.Stop.Token);
            patience.CancelAfter(TimeSpan.FromSeconds(20));
            // "Started" faz o rastreador responder mesmo antes do intervalo normal, que costuma passar de meia hora.
            var trackers = manager.TrackerManager.AnnounceAsync(TorrentEvent.Started, patience.Token).AsTask();
            var others = Task.CompletedTask;
            if (manager.Torrent?.IsPrivate != true && !LocalOnly)
                others = Task.WhenAll(manager.DhtAnnounceAsync().AsTask(), manager.LocalPeerAnnounceAsync().AsTask(),
                    // A DHT responde aos poucos, sem avisar quando termina.
                    Task.Delay(TimeSpan.FromSeconds(10), patience.Token));
            try { await Task.WhenAll(trackers, others); }
            catch (Exception ex) when (ex is OperationCanceledException or TorrentException) { }
            token.ThrowIfCancellationRequested();
            // O motor avisa das fontes logo depois da resposta, e elas ainda precisam aceitar a conexão.
            await Task.Delay(1500, token);
            return new(found, manager.OpenConnections);
        }
        finally
        {
            manager.PeersFound -= Count;
            (session.LastSearch, session.Searching) = (Environment.TickCount64, false);
        }
    }

    /// <summary>Com poucas conexões, repete a busca sozinho: primeiro após um minuto, depois a cada cinco.</summary>
    private void SearchIfAlone(Guid id, Session session, int peers)
    {
        if (peers >= FewPeers || session.Searching || LocalOnly ||
            Environment.TickCount64 - session.LastSearch < (session.Searched ? AutomaticSearch : SearchInterval).TotalMilliseconds) return;
        _ = SearchAsync();
        async Task SearchAsync()
        {
            try { await FindPeersAsync(id, CancellationToken.None); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or TorrentException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    private async Task FollowAsync(Session session, Transfer transfer, TorrentManager manager, TorrentFile[] wanted, long total,
        SourceMeter meter, Action<long> progress, CancellationToken token)
    {
        long counted = 0;
        meter.Start();
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (manager.State == MonoTorrent.Client.TorrentState.Error)
                    throw new IOException("O torrent parou. " + (manager.Error?.Exception?.Message ?? "Tente de novo."));
                var arrived = manager.Monitor.DataBytesReceived;
                // A contagem do motor recomeça quando o torrent para e volta.
                if (arrived < counted) counted = 0;
                meter.Add(arrived - counted);
                counted = arrived;
                long done = 0;
                var complete = true;
                foreach (var file in wanted)
                {
                    var item = manager.Files[file.Index];
                    if (item.BitField.AllTrue) { done += file.Size; continue; }
                    complete = false;
                    done += Math.Min(file.Size, item.BytesDownloaded());
                }
                var connected = await ConnectedAsync(manager);
                var peers = connected.Length;
                SearchIfAlone(transfer.Id, session, peers);
                session.Stats = new(manager.State switch
                {
                    MonoTorrent.Client.TorrentState.Hashing or MonoTorrent.Client.TorrentState.Starting or
                        MonoTorrent.Client.TorrentState.FetchingHashes => "Verificando",
                    _ when !complete && peers == 0 => "Procurando pares",
                    _ => ""
                }, peers, connected.Count(peer => peer.Seed), transfer.Uploaded + manager.Monitor.DataBytesSent, manager.Monitor.UploadRate)
                { Connected = connected, Waiting = manager.Peers.Available, Searching = session.Searching };
                // 100% só aparece quando todas as partes foram conferidas.
                progress(complete ? total : Math.Min(done, total - 1));
                if (complete && manager.HashChecked) return;
                await Task.Delay(500, token);
            }
        }
        finally { meter.Stop(); }
    }

    // ---- Entrega no destino ----------------------------------------------------------------------------------

    private sealed record Delivered(string Name);

    private static string? Recover(Transfer transfer, string data)
    {
        var receipt = Path.Combine(transfer.WorkDirectory, Receipt);
        if (!File.Exists(receipt)) return null;
        var name = JsonSerializer.Deserialize<Delivered>(File.ReadAllText(receipt))?.Name;
        if (name is null || Path.GetFileName(name) != name) return null;
        var target = Path.Combine(transfer.Request.Folder, name);
        // A entrega é uma única troca de nome: se os dados saíram da pasta temporária, chegaram inteiros ao destino.
        return Path.Exists(target) && (!Directory.Exists(data) || !Directory.EnumerateFileSystemEntries(data).Any()) ? target : null;
    }

    private static async Task<string> PublishAsync(Transfer transfer, string data, TorrentInfo info, string[] paths, TorrentFile[] wanted, CancellationToken token)
    {
        var selected = wanted.Select(file => file.Index).ToHashSet();
        foreach (var file in info.Files)
        {
            var path = Path.Combine(data, paths[file.Index]);
            if (!selected.Contains(file.Index)) { File.Delete(path); continue; }
            if (file.Size == 0 && !File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, [], token);
            }
            if (!File.Exists(path) || new FileInfo(path).Length != file.Size)
                throw new IOException("Um arquivo do torrent sumiu da pasta temporária. Tente de novo para conferir as partes.");
            // O Windows passa a tratar programas e documentos do torrent como vindos da internet.
            TransferEngine.MarkInternetFile(path);
        }
        foreach (var empty in Directory.EnumerateDirectories(data, "*", SearchOption.AllDirectories).OrderByDescending(path => path.Length))
            if (!Directory.EnumerateFileSystemEntries(empty).Any()) Directory.Delete(empty);

        var single = info.Files.Length == 1;
        var source = single ? Path.Combine(data, paths[0]) : data;
        var name = single ? DownloadRequest.CleanName(Path.GetFileName(paths[0])) : info.Name;
        Directory.CreateDirectory(transfer.Request.Folder);
        for (var (suffix, failures) = (0, 0); suffix < 10_000;)
        {
            var leaf = suffix == 0 ? name : single ? $"{Path.GetFileNameWithoutExtension(name)} ({suffix}){Path.GetExtension(name)}" : $"{name} ({suffix})";
            var target = Path.Combine(transfer.Request.Folder, leaf);
            if (Path.Exists(target)) { suffix++; continue; }
            TransferEngine.WriteAtomic(Path.Combine(transfer.WorkDirectory, Receipt), JsonSerializer.Serialize(new Delivered(leaf)));
            try
            {
                if (single) File.Move(source, target);
                else Directory.Move(source, target);
                return target;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !Path.Exists(target) && failures < 20)
            {
                // Antivírus ou player ainda lendo o arquivo: espera soltar.
                failures++;
                await Task.Delay(500, token);
            }
        }
        throw new IOException("Não foi possível reservar um nome livre no destino.");
    }

    // ---- Compartilhamento ------------------------------------------------------------------------------------

    /// <summary>Há motivo para continuar enviando: a opção está ligada e a meta ainda não foi atingida.</summary>
    internal bool ShouldSeed(long size, long uploaded)
    {
        lock (gate) return !closing && (ratio < 0 || ratio > 0 && uploaded < size * ratio);
    }

    /// <summary>
    /// Continua enviando um torrent concluído por inteiro, a partir dos arquivos já entregues. Always vem da chave
    /// ligada à mão: a meta das configurações deixa de valer para este torrent.
    /// </summary>
    internal bool StartSeeding(Transfer transfer, bool always = false)
    {
        if (transfer.Request.Torrent is not { } choice || transfer.Output is not { } output ||
            !always && !ShouldSeed(transfer.Received, transfer.Uploaded)) return false;
        Session session;
        try { session = Open(transfer.Id, choice.Hash, CancellationToken.None); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { return false; }
        session.Always = always;
        session.Stats = new("", 0, 0, transfer.Uploaded, 0, Seeding: true);
        session.Task = Task.Run(async () =>
        {
            try { await SeedAsync(session, transfer, output); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or TorrentException or UnauthorizedAccessException or
                ArgumentException or InvalidOperationException) { }
            finally
            {
                Close(transfer.Id, session);
                // No encerramento do aplicativo, o compartilhamento volta na próxima execução.
                if (!closing) SeedingStopped?.Invoke(transfer.Id, session.Stats.Uploaded);
            }
        });
        return true;
    }

    private async Task SeedAsync(Session session, Transfer transfer, string output)
    {
        var token = session.Stop.Token;
        var torrent = await Task.Run(() => Stored(session.Hash), token) ?? throw new IOException("Torrent não encontrado.");
        var current = await EngineAsync();
        // Uma pasta que não existe: o motor recebe em seguida o caminho real de cada arquivo e nunca grava aqui.
        var anchor = Path.Combine(folder, "origem-" + transfer.Id.ToString("N"));
        var manager = await current.AddAsync(torrent, anchor, new TorrentSettingsBuilder
            { CreateContainingDirectory = false, MaximumConnections = TorrentConnections, UploadSlots = 24 }.ToSettings());
        try
        {
            foreach (var file in manager.Files)
            {
                var target = torrent.Files.Count == 1 ? output : Path.Combine(output, RelativeTo(anchor, file.FullPath));
                if (!File.Exists(target) || new FileInfo(target).Length != file.Length) throw new IOException("Arquivo alterado.");
                await manager.MoveFileAsync(file, target);
            }
            var count = manager.Bitfield.Length;
            await manager.LoadFastResumeAsync(new FastResume(manager.InfoHashes, new BitField(count).SetAll(true), new BitField(count)));
            if (!torrent.IsPrivate && !LocalOnly) await AddTrackersAsync(manager, torrent);
            await manager.StartAsync();
            session.Manager = manager;
            while (session.Always || ShouldSeed(transfer.Received, session.Stats.Uploaded))
            {
                if (manager.State == MonoTorrent.Client.TorrentState.Error) return;
                await Task.Delay(1000, token);
                var connected = await ConnectedAsync(manager);
                session.Stats = new("", connected.Length, connected.Count(peer => peer.Seed),
                    transfer.Uploaded + manager.Monitor.DataBytesSent, manager.Monitor.UploadRate, Seeding: true)
                    { Connected = connected, Waiting = manager.Peers.Available, Searching = session.Searching };
            }
        }
        finally
        {
            session.Manager = null;
            await ReleaseAsync(current, manager, null);
        }
    }

    /// <summary>Para de enviar e solta os arquivos.</summary>
    public async Task StopSeedingAsync(Guid id)
    {
        Session? session;
        lock (gate)
            if (!sessions.TryGetValue(id, out session) || !session.Stats.Seeding) return;
        await session.Stop.CancelAsync();
        await session.Task;
    }

    // ---- Assistir durante o download -------------------------------------------------------------------------

    private readonly Dictionary<Guid, MediaServer> players = [];

    private static TorrentFile? Largest(IEnumerable<TorrentFile> files) => files.Where(file => file.IsMedia).MaxBy(file => file.Size);

    /// <summary>Endereço local para o player. O motor passa a baixar primeiro o trecho que está sendo assistido.</summary>
    public async Task<string> WatchAsync(Transfer transfer, CancellationToken token)
    {
        Session? session;
        lock (gate) sessions.TryGetValue(transfer.Id, out session);
        if (session?.Manager is not { } manager || Known(session.Hash) is not { } info)
            throw new IOException("Aguarde o torrent começar a baixar para assistir.");
        if (session.Media is { } open) return open.Url;
        var choice = transfer.Request.Torrent!.Files;
        var media = Largest(info.Files.Where(file => choice is null || choice.Contains(file.Index))) ??
            throw new IOException("Este torrent não tem vídeo nem áudio para assistir.");
        await session.Switching.WaitAsync(token);
        try
        {
            if (session.Media is { } ready) return ready.Url;
            if (session.Manager is null) throw new IOException("O download acabou de terminar. Abra o arquivo pela pasta.");
            if (manager.StreamProvider is null)
            {
                await manager.StopAsync(StopTime);
                if (engine is { } current) ForgetChecks(current, manager);
                await manager.ChangePickerAsync(new Factories().CreateStreamingPieceRequester());
                await manager.StartAsync();
            }
            var stream = await manager.StreamProvider!.CreateStreamAsync(manager.Files[media.Index], prebuffer: false, token);
            // Ainda com a troca reservada: se o download terminar agora, a entrega já encontra quem está assistindo.
            var one = new SemaphoreSlim(1, 1);
            session.Read = async (offset, buffer, stop) =>
            {
                // O fluxo do torrent tem uma posição só; o player costuma pedir o começo e o fim ao mesmo tempo.
                await one.WaitAsync(stop);
                try
                {
                    if (stream.Position != offset) stream.Seek(offset, SeekOrigin.Begin);
                    return await stream.ReadAsync(buffer, stop);
                }
                finally { one.Release(); }
            };
            session.Media = new MediaServer(Path.GetFileName(media.Path), media.Size, async (offset, buffer, stop) =>
            {
                while (true)
                {
                    if (session.Read is { } read)
                        try
                        {
                            using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
                            patience.CancelAfter(TimeSpan.FromMinutes(2));
                            if (await read(offset, buffer, patience.Token) is > 0 and var count) return count;
                        }
                        catch (Exception ex) when (!stop.IsCancellationRequested && ex is not OutOfMemoryException) { }
                    // Entre o fim do download e a entrega no destino não há de onde ler: tenta de novo em seguida.
                    await Task.Delay(300, stop);
                }
            });
            return session.Media.Url;
        }
        catch (Exception ex) when (ex is TorrentException or InvalidOperationException) { throw new IOException("Não foi possível abrir o vídeo agora. " + ex.Message); }
        finally { session.Switching.Release(); }
    }

    private static void ServeFinal(Session session, string path) => session.Read = async (offset, buffer, stop) =>
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, true);
        file.Position = offset;
        return await file.ReadAsync(buffer, stop);
    };

    internal void StopWatching(Guid id)
    {
        lock (gate)
            if (players.Remove(id, out var player)) player.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        Session[] open;
        lock (gate)
        {
            if (closing) return;
            closing = true;
            open = sessions.Values.ToArray();
            foreach (var server in players.Values) server.Dispose();
            players.Clear();
        }
        foreach (var session in open) await session.Stop.CancelAsync();
        await Task.WhenAll(open.Select(session => session.Task));
        await starting.WaitAsync();
        try { engine?.Dispose(); }
        finally { starting.Release(); }
    }
}
