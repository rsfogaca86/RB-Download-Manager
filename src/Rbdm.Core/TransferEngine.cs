using System.Security.Cryptography;
using System.Text.Json;

namespace Rbdm.Core;

public sealed record DownloadPreview(string Name, string Host, long? Length, bool Ranges, bool StrongTag, bool IsPage = false, bool IsStream = false)
{
    public int SuggestedConnections => SuggestConnections(8);
    public int SuggestConnections(int limit) => !Ranges || Length is null ? 1 :
        (int)Math.Clamp(1 + (Length.Value - 1) / (1024 * 1024), 1, Math.Clamp(limit, 1, 16));
}

public sealed class TransferEngine : IDisposable
{
    private const long MiB = 1024 * 1024;
    private const string Assembled = "assembled.part";
    private const string Receipt = "destination.json";
    private readonly HttpSources http = new();

    internal void SetLimit(long bytesPerSecond) => http.SetLimit(bytesPerSecond);

    public async Task<DownloadPreview> PreviewAsync(string url, CancellationToken token)
    {
        var original = DownloadRequest.ValidateUrl(url);
        var source = await http.ProbeAsync(original, token);
        var name = DownloadRequest.ResolveName(null, source.Name, source.Endpoint, original, source.MediaType);
        return new(name, new Uri(source.Endpoint).Host, source.Length, source.Ranges, source.Tag is not null,
            source.MediaType is "text/html" or "application/xhtml+xml", Streams.IsManifestType(source.MediaType));
    }

    public async Task ConfirmBrowserDownloadAsync(string url, long size, CancellationToken token)
    {
        var source = await http.ProbeAsync(DownloadRequest.ValidateUrl(url), token);
        if (size <= 0 || size != source.Length || source.MediaType is "text/html" or "application/xhtml+xml")
            throw new IOException("O servidor não confirmou o arquivo original. Continue pelo navegador.");
    }

    internal async Task<string> RunAsync(Transfer transfer, SourceMeter[] meters, ConnectionMeter[] connections,
        Action<string, long?, long> report, CancellationToken token, Task<DownloadRequest>? approval = null)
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
        if (request.Video is not null)
        {
            var video = await YouTube.DownloadAsync(request, assembled, meters[0], connections, report, token);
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
        var ranges = available.Where(source => source.Ranges && (source.Tag is not null || request.Sha256 is not null)).ToArray();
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
            try { await CopyPartsAsync(transfer, lengthExpected.Value, ranges, connections, assembled, Advance, token); }
            catch (RangeRejected) when (!token.IsCancellationRequested) { useWhole = true; }
            if (useWhole || (request.Sha256 is not null && !await MatchesAsync(assembled, request.Sha256, token)))
            {
                ClearParts(work);
                Advance(-received);
                await CopyWholeAsync(available, connections[0], assembled, lengthExpected, request.Sha256, Advance, token);
            }
        }
        else
        {
            ClearParts(work);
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

    private async Task CopyPartsAsync(Transfer transfer, long length, Source[] sources, ConnectionMeter[] connections, string assembled,
        Action<long> progress, CancellationToken token)
    {
        var work = transfer.WorkDirectory;
        var request = transfer.Request;
        var chunkSize = Math.Max(MiB, Math.Max(1 + (length - 1) / 1024, 1 + (length - 1) / (request.Connections * 4)));
        var layout = Path.Combine(work, "layout.json");
        var signature = JsonSerializer.Serialize(new
        {
            length,
            chunkSize,
            identity = request.Sha256 ?? sources[0].Endpoint + "\n" + sources[0].Tag
        });
        if (!File.Exists(layout) || File.ReadAllText(layout) != signature)
        {
            ClearParts(work);
            WriteAtomic(layout, signature);
        }

        var count = (int)(1 + (length - 1) / chunkSize);
        var next = -1;
        using var workers = CancellationTokenSource.CreateLinkedTokenSource(token);
        var workerCount = Math.Min(request.Connections, count);
        await Task.WhenAll(Enumerable.Range(0, workerCount).Select(WorkerAsync));

        await using var output = new FileStream(assembled, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
        for (var index = 0; index < count; index++)
        {
            await using var input = File.OpenRead(PartPath(index));
            await input.CopyToAsync(output, token);
        }
        await output.FlushAsync(token);
        output.Flush(flushToDisk: true);

        string PartPath(int index) => Path.Combine(work, $"{index:D4}.chunk");

        async Task WorkerAsync(int worker)
        {
            try
            {
                while (true)
                {
                    workers.Token.ThrowIfCancellationRequested();
                    var part = Interlocked.Increment(ref next);
                    if (part >= count)
                        return;
                    var start = part * chunkSize;
                    var size = Math.Min(chunkSize, length - start);
                    var path = PartPath(part);
                    if (File.Exists(path) && new FileInfo(path).Length == size)
                    {
                        progress(size);
                        continue;
                    }
                    await FetchPartAsync(sources, worker, connections[worker], path, start, size, progress, workers.Token);
                }
            }
            catch
            {
                await workers.CancelAsync();
                throw;
            }
        }
    }

    private async Task FetchPartAsync(Source[] sources, int worker, ConnectionMeter connection, string path, long start, long size,
        Action<long> progress, CancellationToken token)
    {
        Exception? lastError = null;
        for (var attempt = 0; attempt < Math.Max(3, sources.Length * 2); attempt++)
        {
            long transferred = 0;
            try
            {
                await http.CopyAsync(sources[(worker + attempt) % sources.Length], connection, path + ".tmp",
                    start, start + size - 1, size, count =>
                    {
                        transferred += count;
                        progress(count);
                    }, token);
                File.Move(path + ".tmp", path, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                progress(-transferred);
                lastError = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(2000, 150 * (attempt + 1))), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                progress(-transferred);
                throw;
            }
        }
        if (lastError is RangeRejected)
            throw lastError;
        throw new IOException($"Não foi possível concluir um segmento. {lastError?.Message}");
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
        foreach (var file in Directory.EnumerateFiles(work))
            File.Delete(file);
        Directory.Delete(work);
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

    private static void MarkInternetFile(string path)
    {
        if (!OperatingSystem.IsWindows())
            return;
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 1 or 50 or 123) { }
    }

    internal static void WriteAtomic(string path, string value)
    {
        var temporary = path + ".tmp";
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            output.Write(System.Text.Encoding.UTF8.GetBytes(value));
            output.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    public void Dispose() => http.Dispose();

    private sealed record Publication(string Name, long Size);
}
