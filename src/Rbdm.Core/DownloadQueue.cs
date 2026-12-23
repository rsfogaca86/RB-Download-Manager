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

    public DownloadQueue(string dataFolder)
    {
        Directory.CreateDirectory(dataFolder);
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

    public Transfer[] Snapshot()
    {
        lock (gate)
            return transfers.Select(entry => active.TryGetValue(entry.Id, out var run)
                ? entry with { Sources = run.Stats(), Connections = run.ConnectionStats(), Notice = run.Notice } : entry).ToArray();
    }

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
        var requests = urls.Select(url => new DownloadRequest(url, categorize ? DownloadFolders.ForFile(folder, Streams.IsManifest(url) ? "video.mp4" : DownloadRequest.NameFromUrl(url)) : folder, Connections: connections).Validate())
            .DistinctBy(request => request.Url).ToArray();
        if (requests.Length == 0)
            throw new ArgumentException("Informe ao menos um link.");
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

    public void SetLimit(long bytesPerSecond) => engine.SetLimit(bytesPerSecond);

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
            if (deleteOutput is not null)
            {
                if (entry.State != TransferState.Completed || entry.Output is not { } path ||
                    !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(path) ?? ""),
                        Path.TrimEndingDirectorySeparator(entry.Request.Folder), StringComparison.OrdinalIgnoreCase))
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
                TransferEngine.CleanWork(entry);
            transfers.RemoveAt(index);
            try { Save(); }
            catch { transfers.Insert(index, entry); throw; }
        }
    }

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
        await Task.WhenAll(running).ConfigureAwait(false);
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
        while (!stopping && allowed && active.Count < maxConcurrent)
        {
            var index = transfers.FindIndex(entry => entry.State == TransferState.Queued);
            if (index < 0)
                break;
            var entry = transfers[index] with { State = TransferState.Running };
            transfers[index] = entry;
            var run = new Run(entry.Request);
            active.Add(entry.Id, run);
            var approval = decisions.GetValueOrDefault(entry.Id)?.Task;
            run.Task = Task.Run(() => ExecuteAsync(entry, run, approval));
        }
    }

    private async Task ExecuteAsync(Transfer entry, Run run, Task<DownloadRequest>? approval)
    {
        var token = run.Stop.Token;
        string? path = null;
        string? error = null;
        try
        {
            path = await engine.RunAsync(entry, run.Meters, run.Connections, (name, total, received) =>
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

        lock (gate)
        {
            var index = Find(entry.Id);
            var state = path is not null ? TransferState.Completed :
                token.IsCancellationRequested ? TransferState.Paused : TransferState.Failed;
            transfers[index] = transfers[index] with { State = state, Output = path, Error = error, Sources = run.Stats(), Connections = run.ConnectionStats(), Notice = run.Notice,
                Finished = path is not null ? DateTimeOffset.Now : transfers[index].Finished };
            active.Remove(entry.Id);
            run.Stop.Dispose();
            try
            {
                Save();
                if (path is not null)
                    TransferEngine.CleanWork(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { storageError = ex.Message; }
            Pump();
        }
        if (path != null) Completed?.Invoke(Path.GetFileName(path));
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
        }
        await Task.WhenAll(running);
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
            .Select(url => new SourceMeter(new Uri(url).Host)).ToArray();

        public SourceStats[] Stats() => Meters.Select(meter => meter.Read()).ToArray();
        public CancellationTokenSource Stop { get; } = new();
        public Task Task { get; set; } = Task.CompletedTask;
    }
}
