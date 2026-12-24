using System.Text.Json;

namespace Rbdm.Core;

public sealed class DownloadQueue : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly List<Transfer> transfers;
    private readonly Dictionary<Guid, Run> active = [];
    private readonly TransferEngine engine = new();
    private readonly string statePath;
    private readonly Dictionary<Guid, TaskCompletionSource<DownloadRequest>> decisions = [];
    private int maxConcurrent = 3;
    private bool allowed = true;
    public event Action<string>? Completed;

    public static bool InSchedule(int hour, int start, int end) =>
        start < end ? hour >= start && hour < end : hour >= start || hour < end;

    public void Configure(int count, bool allowStart)
    {
        if (count is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(count));
        lock (gate)
        {
            if (maxConcurrent == count && allowed == allowStart) return;
            maxConcurrent = count;
            allowed = allowStart;
            Pump();
        }
    }

    private bool stopping;
    private string? storageError;
    private long limit;
    /// <summary>Motor BitTorrent. Só liga quando há um torrent na fila.</summary>
    public TorrentService Torrents { get; }

    public DownloadQueue(string dataFolder)
    {
        Directory.CreateDirectory(dataFolder);
        Torrents = new TorrentService(Path.Combine(dataFolder, "torrents"));
        Torrents.SeedingStopped += SeedingStopped;
        statePath = Path.Combine(dataFolder, "queue.json");
        transfers = File.Exists(statePath)
            ? JsonSerializer.Deserialize<List<Transfer>>(File.ReadAllText(statePath)) ?? []
            : [];
        var hasPending = transfers.Any(t => t.Pending);
        foreach (var pending in transfers.Where(t => t.Pending).ToArray())
        {
            try { TransferEngine.CleanWork(pending); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { storageError = ex.Message; }
            transfers.Remove(pending);
        }
        if (hasPending) Save();
        for (var i = 0; i < transfers.Count; i++)
        {
            var entry = transfers[i];
            if (entry.State is TransferState.Running or TransferState.Pausing or TransferState.Queued)
                transfers[i] = entry with { State = TransferState.Paused };
        }
    }

    /// <summary>
    /// Ajusta o compartilhamento de torrents concluídos e retoma os que ficaram pela metade na execução anterior.
    /// Ratio: 0 não compartilha, negativo não tem limite.
    /// </summary>
    public void ConfigureTorrents(double ratio, long uploadLimit)
    {
        Torrents.Configure(ratio, uploadLimit);
        lock (gate)
            for (var i = 0; i < transfers.Count; i++)
                if (transfers[i] is { Seeding: true, State: TransferState.Completed } entry && Torrents.Stats(entry.Id) is null &&
                    !Torrents.StartSeeding(entry, entry.KeepSeeding))
                    transfers[i] = entry with { Seeding = false };
    }

    private void SeedingStopped(Guid id, long uploaded)
    {
        lock (gate)
        {
            var index = Find(id);
            if (index < 0) return;
            try { Change(index, transfers[index] with { Seeding = false, Uploaded = uploaded }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { storageError = ex.Message; }
        }
    }

    /// <summary>Torrent que já está na lista e ainda usa o motor: baixando, na fila, pausado ou compartilhando.</summary>
    public Transfer? FindTorrent(string hash)
    {
        lock (gate)
            return transfers.FirstOrDefault(entry => entry.Request.Torrent is { } torrent && torrent.Hash == hash &&
                (entry.State != TransferState.Completed || entry.Seeding));
    }

    /// <summary>Adiciona um torrent. Sem a lista de arquivos ainda conhecida, baixa tudo.</summary>
    public Guid AddTorrent(string magnet, string folder, int[]? files = null, bool sequential = false)
    {
        var request = new DownloadRequest(magnet, folder, Torrent: new("", files, sequential)).Validate();
        if (Torrents.Known(request.Torrent!.Hash) is { } info)
            request = request with { FileName = info.Name, Torrent = request.Torrent with { Private = info.Private },
                ExpectedSize = info.Files.Where(file => files is null || files.Contains(file.Index)).Sum(file => file.Size) };
        if (FindTorrent(request.Torrent!.Hash) is not null) throw new ArgumentException("Este torrent já está na lista.");
        return Enqueue([request], CancellationToken.None)[0];
    }

    /// <summary>Link magnet para compartilhar, com os rastreadores públicos do torrent.</summary>
    public string ShareLink(Guid id)
    {
        Transfer entry;
        lock (gate) entry = transfers[Find(id)];
        if (entry.Request.Torrent is not { } torrent) throw new InvalidOperationException("Este download não é um torrent.");
        if (torrent.Private) throw new InvalidOperationException("Torrent privado: só quem tem conta no site de origem consegue baixá-lo, então não há link para compartilhar.");
        return Torrents.Known(torrent.Hash)?.Magnet ?? entry.Request.Url;
    }

    public Task<string> WatchAsync(Guid id, CancellationToken token)
    {
        lock (gate) return Torrents.WatchAsync(transfers[Find(id)], token);
    }

    /// <summary>
    /// A chave Compartilhando de cada torrent concluído. Ligada à mão, envia até ser desligada, sem parar na meta.
    /// A escolha fica guardada e vale nas próximas execuções.
    /// </summary>
    public async Task SetSeedingAsync(Guid id, bool on)
    {
        if (!on)
        {
            lock (gate)
                if (Find(id) is >= 0 and var index && transfers[index].KeepSeeding) Change(index, transfers[index] with { KeepSeeding = false });
            await Torrents.StopSeedingAsync(id).ConfigureAwait(false);
            return;
        }
        lock (gate)
        {
            var index = Find(id);
            if (index < 0 || transfers[index] is { Seeding: true }) return;
            var entry = transfers[index];
            if (!entry.CanSeed) throw new InvalidOperationException("Só é possível compartilhar um torrent baixado por inteiro.");
            if (!Path.Exists(entry.Output)) throw new IOException("Os arquivos deste torrent não estão mais na pasta. Baixe de novo para compartilhar.");
            if (Torrents.Known(entry.Request.Torrent!.Hash) is null) throw new IOException("Os dados deste torrent não foram encontrados. Baixe de novo para compartilhar.");
            if (!Torrents.StartSeeding(entry, always: true)) throw new IOException("Este torrent já está em andamento em outro item da lista.");
            Change(index, entry with { Seeding = true, KeepSeeding = true });
        }
    }

    /// <summary>Procura mais fontes para um torrent que está baixando ou compartilhando.</summary>
    public Task<PeerSearch> FindPeersAsync(Guid id, CancellationToken token) => Torrents.FindPeersAsync(id, token);

    public Transfer[] Snapshot()
    {
        lock (gate)
            return transfers.Select(entry => active.TryGetValue(entry.Id, out var run)
                ? entry with { Sources = run.Stats(), Connections = run.ConnectionStats(), Notice = run.Notice, Swarm = SwarmOf(entry) } :
                entry.Seeding ? entry with { Swarm = SwarmOf(entry) } : entry).ToArray();
    }

    private TorrentStats? SwarmOf(Transfer entry) => entry.IsTorrent ? Torrents.Stats(entry.Id) : null;

    public string? StorageError
    {
        get { lock (gate) return storageError; }
    }

    public async Task<Guid> AddAsync(DownloadRequest input, CancellationToken token = default)
    {
        var request = input.Validate();
        if (request.ExpectedSize is { } size)
            await engine.ConfirmBrowserDownloadAsync(request.Url, size, token);
        return Enqueue([request], token)[0];
    }

    public async Task<Guid> CaptureAsync(DownloadRequest input, CancellationToken token, bool categorize = true)
    {
        var request = input.Validate();
        if (request.Video == null)
        {
            var preview = await engine.PreviewAsync(request.Url, token);
            if (preview.IsPage || request.ExpectedSize is { } expected && (expected <= 0 || expected != preview.Length))
                throw new IOException("O servidor não confirmou o arquivo. Continue pelo navegador.");
            var name = DownloadRequest.ResolveName(request.FileName, preview.Name, request.Url, request.Url, null);
            request = preview.IsStream ? (request with { Video = VideoSelection.Stream() }).Validate() :
                request with { FileName = name, ExpectedSize = preview.Length is > 0 ? preview.Length : null };
        }
        var target = categorize ? DownloadFolders.ForFile(request.Folder, request.FileName!) : request.Folder;
        return Enqueue([request with { Folder = target, WorkRoot = target }], token, true)[0];
    }

    public void Accept(Guid id, string folder, string name)
    {
        if (!Path.IsPathFullyQualified(folder) || string.IsNullOrWhiteSpace(name) || DownloadRequest.CleanName(name) != name)
            throw new ArgumentException("Confira o nome do arquivo e o caminho completo da pasta.");
        lock (gate)
        {
            if (!decisions.TryGetValue(id, out var decision)) throw new InvalidOperationException("Captura encerrada.");
            var index = Find(id);
            var item = transfers[index];
            var original = item.Request.FileName!;
            var resolved = DownloadRequest.ResolveName(name, original, item.Request.Url, item.Request.Url, null);
            if (!string.Equals(Path.GetExtension(original), Path.GetExtension(resolved), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Mantenha a extensão original do arquivo.");
            var request = (item.Request with { FileName = resolved, Folder = folder }).Validate();
            Directory.CreateDirectory(request.Folder);
            Change(index, item with { Pending = false, Request = request, FileName = resolved });
            decisions.Remove(id);
            decision.SetResult(request);
        }
    }

    public async Task DiscardAsync(Guid id)
    {
        Task? task = null;
        lock (gate)
        {
            if (!decisions.ContainsKey(id)) return;
            Pause(id);
            if (active.TryGetValue(id, out var run)) task = run.Task;
        }
        if (task != null) await task.ConfigureAwait(false);
        lock (gate)
        {
            if (decisions.ContainsKey(id))
            {
                Remove(id);
                decisions.Remove(id);
            }
        }
    }

    /// <summary>Põe vários downloads prontos na fila, na ordem recebida (ex.: os vídeos de uma playlist).</summary>
    public Guid[] AddMany(IEnumerable<DownloadRequest> input)
    {
        var requests = input.Select(request => request.Validate()).ToArray();
        if (requests.Length == 0)
            throw new ArgumentException("Escolha ao menos um vídeo.");
        return Enqueue(requests, CancellationToken.None);
    }

    public Guid[] AddBatch(IEnumerable<string> urls, string folder, int connections, bool categorize = false)
    {
        var requests = urls.Select(url => new DownloadRequest(url, TorrentLinks.IsMagnet(url) ? categorize ? DownloadFolders.ForTorrent(folder) : folder : categorize ? DownloadFolders.ForFile(folder, Streams.IsManifest(url) ? "video.mp4" : DownloadRequest.NameFromUrl(url)) : folder, Connections: connections).Validate())
            .DistinctBy(request => request.Torrent?.Hash ?? request.Url).ToArray();
        if (requests.Length == 0)
            throw new ArgumentException("Informe ao menos um link.");
        if (requests.FirstOrDefault(request => request.Torrent is { } torrent && FindTorrent(torrent.Hash) is not null) is { } repeated)
            throw new ArgumentException("Já está na lista: " + repeated.FileName);
        return Enqueue(requests, CancellationToken.None);
    }

    private Guid[] Enqueue(DownloadRequest[] requests, CancellationToken token, bool pending = false)
    {
        foreach (var folder in requests.Select(r => r.Folder).Distinct()) Directory.CreateDirectory(folder);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(stopping, this);
            var added = DateTimeOffset.Now;
            var entries = requests.Select(request => new Transfer(Guid.NewGuid(), request, Total: request.ExpectedSize, Pending: pending,
                Added: added)).ToArray();
            transfers.AddRange(entries);
            try { Save(); }
            catch { transfers.RemoveRange(transfers.Count - entries.Length, entries.Length); throw; }
            if (pending) decisions[entries[0].Id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Pump();
            return entries.Select(entry => entry.Id).ToArray();
        }
    }

    public void Pause(Guid id)
    {
        lock (gate)
        {
            var index = Find(id);
            if (transfers[index].State == TransferState.Queued)
                Change(index, transfers[index] with { State = TransferState.Paused });
            else if (transfers[index].State == TransferState.Running)
            {
                Change(index, transfers[index] with { State = TransferState.Pausing });
                active[id].Stop.Cancel();
            }
        }
    }

    public void Resume(Guid id)
    {
        lock (gate)
        {
            var index = Find(id);
            if (!stopping && transfers[index].State is TransferState.Paused or TransferState.Failed)
            {
                Change(index, transfers[index] with { State = TransferState.Queued, Error = null });
                Pump();
            }
        }
    }

    public void SetLimit(long bytesPerSecond)
    {
        lock (gate)
        {
            limit = bytesPerSecond;
            ShareLimit();
        }
    }

    /// <summary>O limite é um só: com torrents e downloads comuns ao mesmo tempo, cada grupo fica com metade.</summary>
    private void ShareLimit()
    {
        var torrents = active.Keys.Any(id => transfers[Find(id)].IsTorrent);
        var others = active.Keys.Any(id => !transfers[Find(id)].IsTorrent);
        var share = limit > 0 && torrents && others ? Math.Max(1, limit / 2) : limit;
        engine.SetLimit(share);
        Torrents.SetLimit(share);
    }

    /// <summary>Muda o item de lugar, para logo antes ou logo depois de outro. A ordem da lista é a ordem em que a fila começa.</summary>
    public void Move(Guid id, Guid neighbor, bool after)
    {
        lock (gate)
        {
            var from = Find(id);
            if (from < 0 || id == neighbor || Find(neighbor) < 0) return;
            var previous = transfers.ToArray();
            var entry = transfers[from];
            transfers.RemoveAt(from);
            transfers.Insert(Find(neighbor) + (after ? 1 : 0), entry);
            try { Save(); }
            catch { transfers.Clear(); transfers.AddRange(previous); throw; }
        }
    }

    /// <summary>
    /// Oculta (borra na lista) um item, ou todos sem id, sem parar o download nem mexer no arquivo. Fica guardado: ao reabrir o RBDM, continua oculto.
    /// "Todos" não inclui a captura que ainda espera confirmação.
    /// </summary>
    public void SetHidden(bool hidden, Guid? id = null)
    {
        lock (gate)
        {
            var previous = transfers.ToArray();
            for (var i = 0; i < transfers.Count; i++)
                if (!transfers[i].Pending && (id is null || transfers[i].Id == id)) transfers[i] = transfers[i] with { Hidden = hidden };
            try { Save(); }
            catch { transfers.Clear(); transfers.AddRange(previous); throw; }
        }
    }

    public void PauseAll()
    {
        lock (gate)
        {
            foreach (var entry in transfers.Where(t => !t.Pending && t.State == TransferState.Queued).ToArray())
                Pause(entry.Id);
            foreach (var id in active.Keys.Where(id => !decisions.ContainsKey(id)).ToArray())
                Pause(id);
        }
    }

    public void ResumeAll()
    {
        lock (gate)
        {
            foreach (var entry in transfers.Where(t => !t.Pending && t.State == TransferState.Paused).ToArray())
                Resume(entry.Id);
        }
    }

    public void Remove(Guid id, Action<string>? deleteOutput = null)
    {
        lock (gate)
        {
            var index = Find(id);
            if (active.ContainsKey(id))
                throw new InvalidOperationException("Pause a transferência e aguarde antes de remover.");
            var entry = transfers[index];
            if (entry.IsTorrent && Torrents.Stats(id) is not null)
                throw new InvalidOperationException("Aguarde o compartilhamento parar antes de remover.");
            Torrents.StopWatching(id);
            if (deleteOutput is not null && entry.IsTorrent && Directory.Exists(entry.Output) && IsInside(entry, entry.Output))
            {
                if (File.GetAttributes(entry.Output).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("O destino do arquivo mudou. Confira a pasta antes de excluir.");
                deleteOutput(entry.Output);
            }
            else if (deleteOutput is not null)
            {
                if (entry.State != TransferState.Completed || entry.Output is not { } path || !IsInside(entry, path))
                    throw new IOException("O destino do arquivo mudou. Confira a pasta antes de excluir.");
                var file = new FileInfo(path);
                if (file.Exists)
                {
                    if (file.Length != entry.Received || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("O arquivo foi alterado. Confira o destino antes de excluir.");
                    deleteOutput(path);
                }
            }
            if (entry.State != TransferState.Completed)
            {
                TransferEngine.CleanWork(entry);
                if (entry.Request.Video?.Capture is { } capture) PlayerCapture.Stop(capture, "Download cancelado no RBDM.");
            }
            transfers.RemoveAt(index);
            try { Save(); }
            catch { transfers.Insert(index, entry); throw; }
            if (entry.Request.Torrent is { } torrent && transfers.All(other => other.Request.Torrent?.Hash != torrent.Hash))
                Torrents.Forget(torrent.Hash);
        }
    }

    private static bool IsInside(Transfer entry, string path) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(path) ?? ""),
            Path.TrimEndingDirectorySeparator(entry.Request.Folder), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Cancela um download que não terminou: para, espera soltar os arquivos, descarta as partes e tira da lista.
    /// Se ele concluir nesse meio-tempo, o arquivo fica e a resposta é false.
    /// </summary>
    public async Task<bool> CancelAsync(Guid id)
    {
        Task? running = null;
        lock (gate)
        {
            if (Find(id) < 0) return false;
            Pause(id);
            if (active.TryGetValue(id, out var run)) running = run.Task;
        }
        if (running != null) await running.ConfigureAwait(false);
        lock (gate)
        {
            var index = Find(id);
            if (index < 0 || transfers[index].State == TransferState.Completed) return false;
            Remove(id);
            return true;
        }
    }

    /// <summary>
    /// Tira todos os downloads da lista, menos as capturas que aguardam confirmação. Os que estão baixando param
    /// e têm os temporários descartados; os arquivos já concluídos continuam na pasta. Devolve quantos saíram.
    /// </summary>
    public async Task<int> ClearAsync()
    {
        Guid[] ids;
        Task[] running;
        lock (gate)
        {
            ids = transfers.Where(t => !t.Pending && !decisions.ContainsKey(t.Id)).Select(t => t.Id).ToArray();
            foreach (var id in ids) Pause(id);
            running = ids.Where(active.ContainsKey).Select(id => active[id].Task).ToArray();
        }
        await Task.WhenAll(running.Concat(ids.Select(Torrents.StopSeedingAsync))).ConfigureAwait(false);
        var removed = 0;
        foreach (var id in ids)
        {
            lock (gate)
                if (Find(id) < 0 || active.ContainsKey(id)) continue;
            try
            {
                Remove(id);
                removed++;
            }
            catch (InvalidOperationException) { }
        }
        return removed;
    }

    private int Find(Guid id) => transfers.FindIndex(entry => entry.Id == id);

    private void Pump()
    {
        // Torrents e downloads comuns têm vagas separadas: um torrent sem pares não prende a fila dos demais.
        while (!stopping && allowed)
        {
            var torrents = active.Keys.Count(id => transfers[Find(id)].IsTorrent);
            var index = transfers.FindIndex(entry => entry.State == TransferState.Queued &&
                (entry.IsTorrent ? torrents : active.Count - torrents) < maxConcurrent);
            if (index < 0)
                break;
            var entry = transfers[index] with { State = TransferState.Running };
            transfers[index] = entry;
            var run = new Run(entry.Request);
            active.Add(entry.Id, run);
            var approval = decisions.GetValueOrDefault(entry.Id)?.Task;
            run.Task = Task.Run(() => ExecuteAsync(entry, run, approval));
        }
        ShareLimit();
    }

    private async Task ExecuteAsync(Transfer entry, Run run, Task<DownloadRequest>? approval)
    {
        var token = run.Stop.Token;
        string? path = null;
        string? error = null;
        long uploaded = 0;
        try
        {
            path = entry.IsTorrent ? await Torrents.DownloadAsync(entry, run.Meters[0], sent => uploaded = sent, info =>
            {
                lock (gate)
                {
                    var index = Find(entry.Id);
                    var request = transfers[index].Request;
                    // O link passa a levar o nome e os rastreadores reais. Em torrent privado, fica sem a chave pessoal.
                    Change(index, transfers[index] with { Request = request with { FileName = info.Name, Url = info.Magnet,
                        Torrent = request.Torrent! with { Private = info.Private } } });
                }
            }, (name, total, received) =>
            {
                lock (gate)
                {
                    var index = Find(entry.Id);
                    transfers[index] = transfers[index] with { FileName = name, Total = total, Received = received };
                }
            }, token) : await engine.RunAsync(entry, run.Meters, run.Connections, (name, total, received) =>
            {
                lock (gate)
                {
                    var index = Find(entry.Id);
                    // Itens de playlist só sabem a resolução e a extensão na hora de baixar: vale o nome informado pelo download.
                    transfers[index] = transfers[index] with { FileName = transfers[index].Request.Video?.IsAuto == true ? name :
                        transfers[index].Request.FileName ?? name, Total = total, Received = received };
                }
            }, token, approval, notice => run.Notice = notice);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { error = ex.Message; }

        bool hidden;
        lock (gate)
        {
            var index = Find(entry.Id);
            hidden = transfers[index].Hidden;
            var state = path is not null ? TransferState.Completed :
                token.IsCancellationRequested ? TransferState.Paused : TransferState.Failed;
            transfers[index] = transfers[index] with { State = state, Output = path, Error = error, Sources = run.Stats(), Connections = run.ConnectionStats(), Notice = run.Notice,
                Finished = path is not null ? DateTimeOffset.Now : transfers[index].Finished, Uploaded = Math.Max(transfers[index].Uploaded, uploaded) };
            active.Remove(entry.Id);
            run.Stop.Dispose();
            try
            {
                Save();
                if (path is not null)
                    TransferEngine.CleanWork(entry);
                // Só compartilha o torrent inteiro: com arquivos desmarcados faltariam partes.
                if (path is not null && entry.Request.Torrent is { Files: null } && Torrents.StartSeeding(transfers[index]))
                    Change(index, transfers[index] with { Seeding = true });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { storageError = ex.Message; }
            Pump();
        }
        // O aviso do Windows mostra o nome do arquivo: um item oculto termina em silêncio.
        if (path != null && !hidden) Completed?.Invoke(Path.GetFileName(path));
    }

    private void Change(int index, Transfer value)
    {
        var previous = transfers[index];
        transfers[index] = value;
        try { Save(); }
        catch { transfers[index] = previous; throw; }
    }

    private void Save()
    {
        TransferEngine.WriteAtomic(statePath, JsonSerializer.Serialize(transfers));
        storageError = null;
    }

    public async ValueTask DisposeAsync()
    {
        Task[] running;
        lock (gate)
        {
            stopping = true;
            running = active.Values.Select(run => run.Task).ToArray();
            foreach (var run in active.Values)
                run.Stop.Cancel();
            // Guarda o total enviado para o compartilhamento continuar de onde parou.
            for (var i = 0; i < transfers.Count; i++)
                if (transfers[i].Seeding && Torrents.Stats(transfers[i].Id) is { } stats)
                    transfers[i] = transfers[i] with { Uploaded = stats.Uploaded };
        }
        await Task.WhenAll(running);
        await Torrents.DisposeAsync();
        lock (gate)
        {
            try { Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { storageError = ex.Message; }
        }
        Guid[] pending;
        lock (gate) pending = decisions.Keys.ToArray();
        foreach (var id in pending)
        {
            try { await DiscardAsync(id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { storageError = ex.Message; }
        }
        engine.Dispose();
    }

    private sealed class Run(DownloadRequest request)
    {
        /// <summary>Preenchido quando o download usa menos conexões do que o pedido.</summary>
        public volatile ConnectionNotice? Notice;

        public ConnectionMeter[] Connections { get; } = Enumerable.Range(1, request.Connections)
            .Select(number => new ConnectionMeter(number)).ToArray();

        public ConnectionStats[] ConnectionStats() => Connections.Select(connection => connection.Read())
            .OfType<ConnectionStats>().ToArray();

        public SourceMeter[] Meters { get; } = new[] { request.Url }.Concat(request.Mirrors ?? [])
            .Select(url => new SourceMeter(request.Torrent is null ? new Uri(url).Host : "BitTorrent")).ToArray();

        public SourceStats[] Stats() => Meters.Select(meter => meter.Read()).ToArray();
        public CancellationTokenSource Stop { get; } = new();
        public Task Task { get; set; } = Task.CompletedTask;
    }
}
