using System.Security.Cryptography;
using System.Text.Json;

namespace Rbdm.Core;

public sealed record DownloadPreview(string Name, string Host, long? Length, bool Ranges, bool StrongTag, bool IsPage = false, bool IsStream = false, bool IsTorrent = false)
{
    /// <summary>O servidor permite dividir o arquivo entre as conexões configuradas.</summary>
    public bool CanSplit => Ranges && Length is > 0;
}

public sealed class TransferEngine : IDisposable
{
    private const long SmallestPart = 256 * 1024;
    private const long LargestPart = 16 * 1024 * 1024;
    private const string Assembled = "assembled.part";
    private const string Receipt = "destination.json";
    private readonly HttpSources http = new();

    internal void SetLimit(long bytesPerSecond) => http.SetLimit(bytesPerSecond);

    public async Task<DownloadPreview> PreviewAsync(string url, CancellationToken token)
    {
        var original = DownloadRequest.ValidateUrl(url);
        var source = await http.ProbeAsync(original, token);
        var name = DownloadRequest.ResolveName(null, source.Name, source.Endpoint, original, source.MediaType);
        return new(name, new Uri(source.Endpoint).Host, source.Length, source.Ranges, source.Verifiable,
            source.MediaType is "text/html" or "application/xhtml+xml", Streams.IsManifestType(source.MediaType),
            source.MediaType == TorrentLinks.FileType || TorrentLinks.IsTorrentName(name));
    }

    /// <summary>Lê um arquivo .torrent publicado num site.</summary>
    public Task<byte[]> ReadTorrentAsync(string url, CancellationToken token) =>
        http.ReadSmallAsync(DownloadRequest.ValidateUrl(url), 16 * 1024 * 1024, token);

    public async Task ConfirmBrowserDownloadAsync(string url, long size, CancellationToken token)
    {
        var source = await http.ProbeAsync(DownloadRequest.ValidateUrl(url), token);
        if (size <= 0 || size != source.Length || source.MediaType is "text/html" or "application/xhtml+xml")
            throw new IOException("O servidor não confirmou o arquivo original. Continue pelo navegador.");
    }

    internal async Task<string> RunAsync(Transfer transfer, SourceMeter[] meters, ConnectionMeter[] connections,
        Action<string, long?, long> report, CancellationToken token, Task<DownloadRequest>? approval = null,
        Action<ConnectionNotice?>? notify = null)
    {
        var request = transfer.Request;
        var work = transfer.WorkDirectory;
        Directory.CreateDirectory(work);
        if (File.GetAttributes(work).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("A pasta temporária é um redirecionamento. Escolha outro destino.");
        if (transfer.Pending && OperatingSystem.IsWindows())
            File.SetAttributes(work, File.GetAttributes(work) | FileAttributes.Hidden);
        if (RecoverPublishedFile(transfer) is { } recovered)
        {
            var length = new FileInfo(recovered).Length;
            report(Path.GetFileName(recovered), length, length);
            return recovered;
        }

        var assembled = Path.Combine(work, Assembled);
        if (request.Video?.IsStream == true)
            return await StreamAsync();
        if (request.Video?.IsCaptured == true)
        {
            var delivered = await FinishAsync(await PlayerCapture.AssembleAsync(request, assembled, meters[0], connections[0], report, token));
            try { PlayerCapture.Discard(request.Video.Capture!); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // CleanLeftovers apaga depois.
            return delivered;
        }
        if (request.Video is not null)
        {
            var video = await YouTube.DownloadAsync(request, assembled, meters[0], connections, report, token, notify);
            return await FinishAsync(video);
        }

        var urls = new[] { request.Url }.Concat(request.Mirrors ?? []).ToArray();
        var probed = await Task.WhenAll(urls.Select((url, index) => TryProbeAsync(url, meters[index], token)));
        var primary = probed.FirstOrDefault(source => source is not null) ??
            throw new IOException("Nenhuma fonte respondeu com um arquivo válido.");
        // Manifesto sem extensão no link (ex.: vários links colados): só o tipo informado pelo servidor revela.
        if (Streams.IsManifestType(primary.MediaType) && urls.Length == 1 && request.Sha256 is null && request.ExpectedSize is null)
            return await StreamAsync();
        var lengthExpected = primary.Length;
        if (request.ExpectedSize is { } expected && lengthExpected != expected)
            throw new IOException("O tamanho atual difere do arquivo encontrado pelo navegador.");
        var name = DownloadRequest.ResolveName(request.FileName, primary.Name, primary.Endpoint, request.Url, primary.MediaType);
        var available = probed.OfType<Source>().Where(source => source.Length == lengthExpected).ToArray();
        foreach (var source in probed.OfType<Source>())
            source.Meter.State = source.Length == lengthExpected ? "Disponível" : "Tamanho divergente";
        // Sem ETag nem data, cada parte ainda é conferida pelo intervalo e pelo tamanho total. Exigir mais que isso
        // deixava servidores que aceitam partes em uma conexão só.
        var ranges = available.Where(source => source.Ranges).ToArray();
        void Notice(ConnectionLimit reason, int used = 1, int? status = null)
        {
            if (request.Connections > used) notify?.Invoke(new(reason, used, request.Connections, status));
        }
        long received = 0;
        var progressGate = new object();
        void Advance(long count)
        {
            lock (progressGate)
            {
                received += count;
                report(name, lengthExpected, received);
            }
        }
        report(name, lengthExpected, 0);


        if (lengthExpected is > 0 && ranges.Length > 0)
        {
            var useWhole = false;
            try { await CopyPartsAsync(transfer, lengthExpected.Value, ranges, connections, assembled, Advance, notify, token); }
            catch (RangeRejected) when (!token.IsCancellationRequested) { useWhole = true; }
            if (useWhole || (request.Sha256 is not null && !await MatchesAsync(assembled, request.Sha256, token)))
            {
                ClearParts(work);
                Advance(-received);
                Notice(ConnectionLimit.WrongParts);
                await CopyWholeAsync(available, connections[0], assembled, lengthExpected, request.Sha256, Advance, token);
            }
        }
        else
        {
            ClearParts(work);
            if (lengthExpected != 0) Notice(lengthExpected is null ? ConnectionLimit.UnknownSize : ConnectionLimit.NoRanges);
            await CopyWholeAsync(available, connections[0], assembled, lengthExpected, request.Sha256, Advance, token);
        }
        return await FinishAsync(name);

        async Task<string> StreamAsync() => await FinishAsync(await Streams.DownloadAsync(request, assembled, meters[0],
            connections[0], connections.Length, report, token));

        async Task<string> FinishAsync(string original)
        {
            token.ThrowIfCancellationRequested();
            var size = new FileInfo(assembled).Length;
            report(original, size, size);
            var target = approval == null ? request : await approval.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            MarkInternetFile(assembled);
            return Publish(work, assembled, target.Folder, approval == null ? original : target.FileName!, size);
        }
    }

    private async Task<Source?> TryProbeAsync(string url, SourceMeter meter, CancellationToken token)
    {
        try
        {
            var source = await http.ProbeAsync(url, token);
            meter.Host = new Uri(source.Endpoint).Host;
            return source with { Meter = meter };
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException) { meter.State = "Indisponível"; return null; }
    }

    /// <summary>
    /// Divide o arquivo em partes e mantém todas as conexões ocupadas até o fim. Quando o servidor recusa conexões
    /// extras, as que funcionam continuam, as recusadas descansam e tentam de novo, e o motivo vai para o aviso.
    /// </summary>
    private async Task CopyPartsAsync(Transfer transfer, long length, Source[] sources, ConnectionMeter[] connections, string assembled,
        Action<long> progress, Action<ConnectionNotice?>? notify, CancellationToken token)
    {
        var work = transfer.WorkDirectory;
        var request = transfer.Request;
        var wanted = request.Connections;
        var identity = request.Sha256 ?? sources[0].Endpoint + "\n" + (sources[0].Verifiable ? sources[0].Identity :
            sources[0].Hint + "\n" + (await http.SampleAsync(sources[0], token) ?? Guid.NewGuid().ToString()));
        // Partes pequenas o bastante para sobrar trabalho a todas as conexões até o fim, sem pedidos demais.
        var chunkSize = Math.Max(1 + (length - 1) / 4096, Math.Clamp(1 + (length - 1) / (wanted * 8), SmallestPart, LargestPart));
        var layout = Path.Combine(work, "layout.json");
        // Partes já baixadas valem mesmo se a quantidade de conexões ou a versão do RBDM mudou.
        if (ReadLayout(layout) is { } saved && saved.length == length && saved.identity == identity && saved.chunkSize > 0)
            chunkSize = saved.chunkSize;
        else
        {
            ClearParts(work);
            WriteAtomic(layout, JsonSerializer.Serialize(new Layout(length, chunkSize, identity)));
        }

        var count = (int)(1 + (length - 1) / chunkSize);
        var waiting = new System.Collections.Concurrent.ConcurrentQueue<int>();
        for (var index = 0; index < count; index++)
        {
            var file = new FileInfo(PartPath(index));
            if (file.Exists && file.Length == SizeOf(index)) progress(file.Length);
            else waiting.Enqueue(index);
        }
        var left = waiting.Count;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new Lock();
        var working = Enumerable.Repeat(true, Math.Min(wanted, left)).ToArray();
        var small = count < wanted ? new ConnectionNotice(ConnectionLimit.SmallFile, count, wanted) : null;
        notify?.Invoke(small);
        ConnectionNotice? limit = null;
        using var workers = CancellationTokenSource.CreateLinkedTokenSource(token);
        await Task.WhenAll(working.Select((_, worker) => WorkerAsync(worker)));

        await using var output = new FileStream(assembled, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
        for (var index = 0; index < count; index++)
        {
            await using var input = File.OpenRead(PartPath(index));
            await input.CopyToAsync(output, 1024 * 1024, token);
        }
        await output.FlushAsync(token);
        output.Flush(flushToDisk: true);

        string PartPath(int index) => Path.Combine(work, $"{index:D4}.chunk");
        long SizeOf(int index) => Math.Min(chunkSize, length - index * chunkSize);

        // Só recua se outra conexão continua funcionando: a última insiste até dar certo ou falhar de vez.
        bool StepBack(int worker, SourceRefused? refusal)
        {
            lock (gate)
            {
                if (!working.Where((active, index) => active && index != worker).Any()) return false;
                working[worker] = false;
                limit = new(refusal?.Status is null ? ConnectionLimit.Dropped : ConnectionLimit.Refused, 0, wanted, refusal?.Status);
                Announce();
                return true;
            }
        }
        void Recover(int worker)
        {
            lock (gate)
            {
                if (working[worker]) return;
                working[worker] = true;
                Announce();
            }
        }
        void Announce() => notify?.Invoke(working.All(active => active) || limit is null ? small :
            limit with { Used = working.Count(active => active) });
        Task RestAsync(TimeSpan time) => Task.WhenAny(finished.Task, Task.Delay(time, workers.Token));

        async Task WorkerAsync(int worker)
        {
            var strikes = 0;
            var retreats = 0;
            var turn = worker;
            try
            {
                while (Volatile.Read(ref left) > 0)
                {
                    workers.Token.ThrowIfCancellationRequested();
                    if (!waiting.TryDequeue(out var part))
                    {
                        // Tudo distribuído: fica à disposição caso outra conexão devolva a parte dela.
                        await RestAsync(TimeSpan.FromMilliseconds(200));
                        continue;
                    }
                    long transferred = 0;
                    try
                    {
                        var path = PartPath(part);
                        var start = part * chunkSize;
                        await http.CopyAsync(sources[turn % sources.Length], connections[worker], path + ".tmp",
                            start, start + SizeOf(part) - 1, SizeOf(part), bytes =>
                            {
                                if (transferred == 0) Recover(worker);
                                transferred += bytes;
                                progress(bytes);
                            }, workers.Token);
                        File.Move(path + ".tmp", path, overwrite: true);
                        strikes = retreats = 0;
                        if (Interlocked.Decrement(ref left) == 0) finished.TrySetResult();
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException)
                    {
                        progress(-transferred);
                        waiting.Enqueue(part);
                        strikes++;
                        turn++;
                        if (ex is RangeRejected && strikes >= Math.Max(2, sources.Length)) throw;
                        var refusal = ex as SourceRefused;
                        // Com espelhos, tenta as outras fontes antes de reduzir as conexões.
                        if (ex is not RangeRejected && strikes >= sources.Length + (refusal is null ? 1 : 0) && StepBack(worker, refusal))
                        {
                            connections[worker].Stop(ConnectionStats.Refused);
                            strikes = 0;
                            if (++retreats > 4) return;
                            var pause = refusal?.RetryAfter ?? TimeSpan.FromSeconds(4 << (retreats - 1));
                            await RestAsync(pause < TimeSpan.FromMinutes(1) ? pause : TimeSpan.FromMinutes(1));
                            continue;
                        }
                        if (strikes >= Math.Max(5, sources.Length * 2))
                            throw new IOException($"Não foi possível concluir um segmento. {ex.Message}");
                        var wait = refusal?.Status is 429 or 503 ? refusal.RetryAfter ?? TimeSpan.FromSeconds(strikes) : TimeSpan.FromMilliseconds(200 * strikes);
                        await Task.Delay(wait < TimeSpan.FromSeconds(30) ? wait : TimeSpan.FromSeconds(30), workers.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        progress(-transferred);
                        throw;
                    }
                }
            }
            catch
            {
                await workers.CancelAsync();
                throw;
            }
        }
    }

    private sealed record Layout(long length, long chunkSize, string identity);

    private static Layout? ReadLayout(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Layout>(File.ReadAllText(path)) : null; }
        catch (JsonException) { return null; }
    }

    private async Task CopyWholeAsync(Source[] sources, ConnectionMeter connection, string path, long? size, string? hash,
        Action<long> progress, CancellationToken token)
    {
        Exception? lastError = null;
        for (var attempt = 0; attempt < Math.Max(3, sources.Length); attempt++)
        {
            long transferred = 0;
            try
            {
                await http.CopyAsync(sources[attempt % sources.Length], connection, path, null, null, size, count =>
                {
                    transferred += count;
                    progress(count);
                }, token);
                if (hash is not null && !await MatchesAsync(path, hash, token))
                    throw new IOException("O SHA-256 recebido difere do valor informado.");
                return;
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                progress(-transferred);
                lastError = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(300 * (attempt + 1)), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                progress(-transferred);
                throw;
            }
        }
        throw new IOException($"Não foi possível concluir a transferência. {lastError?.Message}");
    }

    private static async Task<bool> MatchesAsync(string path, string hash, CancellationToken token)
    {
        await using var input = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token)) == hash;
    }

    private static void ClearParts(string work)
    {
        foreach (var file in Directory.EnumerateFiles(work, "*.chunk*"))
            File.Delete(file);
        File.Delete(Path.Combine(work, "layout.json"));
    }

    internal static void CleanWork(Transfer transfer)
    {
        var work = transfer.WorkDirectory;
        if (!Directory.Exists(work) || File.GetAttributes(work).HasFlag(FileAttributes.ReparsePoint))
            return;
        // Só o torrent tem subpastas aqui; a exclusão não entra em atalhos nem redirecionamentos.
        Directory.Delete(work, recursive: transfer.Request.Torrent is not null || !Directory.EnumerateDirectories(work).Any());
    }

    private static string Publish(string work, string assembled, string folder, string name, long size)
    {
        Directory.CreateDirectory(folder);
        var extension = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        for (var suffix = 0; suffix < 10_000; suffix++)
        {
            var leaf = suffix == 0 ? name : $"{stem} ({suffix}){extension}";
            var path = Path.Combine(folder, leaf);
            if (File.Exists(path) || Directory.Exists(path))
                continue;
            WriteAtomic(Path.Combine(work, Receipt), JsonSerializer.Serialize(new Publication(leaf, size)));
            try
            {
                File.Move(assembled, path);
                return path;
            }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }
        }
        throw new IOException("Não foi possível reservar um nome livre no destino.");
    }

    private static string? RecoverPublishedFile(Transfer transfer)
    {
        var receipt = Path.Combine(transfer.WorkDirectory, Receipt);
        if (!File.Exists(receipt) || File.Exists(Path.Combine(transfer.WorkDirectory, Assembled)))
            return null;
        var previous = JsonSerializer.Deserialize<Publication>(File.ReadAllText(receipt));
        if (previous is null || Path.GetFileName(previous.Name) != previous.Name)
            return null;
        var file = new FileInfo(Path.Combine(transfer.Request.Folder, previous.Name));
        return file.Exists && file.Length == previous.Size ? file.FullName : null;
    }

    internal static void MarkInternetFile(string path)
    {
        if (!OperatingSystem.IsWindows())
            return;
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 1 or 50 or 123) { }
    }

    internal static void WriteAtomic(string path, string value) => WriteAtomic(path, System.Text.Encoding.UTF8.GetBytes(value));

    internal static void WriteAtomic(string path, byte[] value)
    {
        var temporary = path + ".tmp";
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            output.Write(value);
            output.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    public void Dispose() => http.Dispose();

    private sealed record Publication(string Name, long Size);
}
