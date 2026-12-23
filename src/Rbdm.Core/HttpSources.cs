using System.Net;
using System.Net.Http.Headers;

namespace Rbdm.Core;

internal sealed record Source(string Endpoint, long? Length, string? Tag, bool Ranges, string Name,
    string? MediaType, DateTimeOffset? Modified = null)
{
    /// <summary>Há como garantir que todas as partes são do mesmo arquivo: ETag forte ou data de modificação.</summary>
    public bool Verifiable => Tag is not null || Modified is not null;
    public string? Identity => Tag ?? Modified?.ToString("O");
    /// <summary>Pista fraca (ETag fraca ou data recente). Não garante a versão, mas mudar no meio revela outro arquivo.</summary>
    public string? Hint { get; init; }

    internal SourceMeter Meter { get; init; } = null!;
}

internal sealed class RangeRejected() : IOException("A origem retornou um intervalo diferente do solicitado.");

/// <summary>A origem não quis atender esta conexão: respondeu com erro (Status) ou nem respondeu.</summary>
internal sealed class SourceRefused(string message, int? status = null, TimeSpan? retryAfter = null) : IOException(message)
{
    public int? Status => status;
    public TimeSpan? RetryAfter => retryAfter;
}

internal sealed class HttpSources : IDisposable
{
    private readonly Lock bandwidth = new();
    private double nextSlot;
    private long bytesPerSecond;

    public void SetLimit(long limit)
    {
        lock (bandwidth)
        {
            bytesPerSecond = limit;
            nextSlot = 0;
        }
    }

    private Task ThrottleAsync(int bytes, CancellationToken token)
    {
        lock (bandwidth)
        {
            if (bytesPerSecond <= 0)
                return Task.CompletedTask;
            double now = Environment.TickCount64;
            nextSlot = Math.Max(now, nextSlot) + bytes * 1000d / bytesPerSecond;
            return Task.Delay(TimeSpan.FromMilliseconds(nextSlot - now), token);
        }
    }

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private readonly HttpClient client = new(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = true, MaxAutomaticRedirections = 10,
        AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(8),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5), MaxConnectionsPerServer = 256
    }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    public async Task<Source> ProbeAsync(string url, CancellationToken token)
    {
        using var response = await SendAsync(url, 0, 0, null, token);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable &&
            response.Content.Headers.ContentRange is { Unit: "bytes", Length: 0 })
        {
            using var empty = await SendAsync(url, null, null, null, token);
            return Describe(empty);
        }
        return Describe(response);
    }

    /// <summary>Lê para a memória um arquivo pequeno, recusando o que passar do limite.</summary>
    public async Task<byte[]> ReadSmallAsync(string url, int limit, CancellationToken token)
    {
        using var response = await SendAsync(url, null, null, null, token);
        if (response.StatusCode != HttpStatusCode.OK) throw Refusal(response);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var output = new MemoryStream();
            var buffer = new byte[65536];
            while (await input.ReadAsync(buffer, deadline.Token) is > 0 and var count)
            {
                if (output.Length + count > limit) throw new IOException("O arquivo é maior que o esperado.");
                output.Write(buffer, 0, count);
            }
            return output.ToArray();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new IOException("A origem parou de enviar dados."); }
    }

    private static Source Describe(HttpResponseMessage response)
    {
        var endpoint = response.RequestMessage!.RequestUri!.AbsoluteUri;
        var range = response.Content.Headers.ContentRange;
        var supportsRange = response.StatusCode == HttpStatusCode.PartialContent &&
            range is { Unit: "bytes", From: 0, To: 0, Length: > 0 };
        if (!supportsRange && response.StatusCode != HttpStatusCode.OK)
            throw new IOException($"A origem recusou o download (HTTP {(int)response.StatusCode}).");
        EnsureIdentity(response);
        var contentName = response.Content.Headers.ContentDisposition?.FileNameStar ??
            response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        return new Source(endpoint, supportsRange ? range!.Length : response.Content.Headers.ContentLength,
            response.Headers.ETag is { IsWeak: false } eTag ? eTag.ToString() : null, supportsRange,
            string.IsNullOrWhiteSpace(contentName) ? DownloadRequest.NameFromUrl(endpoint) : DownloadRequest.CleanName(contentName),
            response.Content.Headers.ContentType?.MediaType, StableDate(response)) { Hint = HintOf(response) };
    }

    private static string? HintOf(HttpResponseMessage response) =>
        response.Headers.ETag?.ToString() ?? response.Content.Headers.LastModified?.ToString("O");

    /// <summary>Impressão digital do começo do arquivo, para retomar partes de um servidor que não informa versão.</summary>
    public async Task<string?> SampleAsync(Source source, CancellationToken token)
    {
        try
        {
            var size = Math.Min(65536, source.Length!.Value);
            using var response = await SendAsync(source.Endpoint, 0, size - 1, null, token);
            if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.Length != source.Length) return null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(Timeout);
            var data = await response.Content.ReadAsByteArrayAsync(deadline.Token);
            return data.Length == size ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)) : null;
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException && !token.IsCancellationRequested) { return null; }
    }

    /// <summary>
    /// Data de modificação que serve de validador quando não há ETag forte. Como manda a RFC 9110 (8.8.2.2), só
    /// se for ao menos um minuto anterior à resposta: um arquivo recém-alterado pode mudar no mesmo segundo.
    /// </summary>
    private static DateTimeOffset? StableDate(HttpResponseMessage response) =>
        response.Content.Headers.LastModified is { } modified && response.Headers.Date is { } date &&
        date - modified >= TimeSpan.FromMinutes(1) ? modified : null;

    public async Task CopyAsync(Source source, ConnectionMeter connection, string path, long? first, long? last, long? length,
        Action<long> progress, CancellationToken token)
    {
        connection.Start(source.Meter.Host, first ?? 0, length);
        source.Meter.Start();
        try
        {
            await ReceiveAsync(source, path, first, last, length, count =>
            {
                connection.Add(count);
                progress(count);
            }, token);
            connection.Stop("Concluída");
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            connection.Stop("Falhou");
            source.Meter.Fail();
            throw;
        }
        catch
        {
            connection.Stop("Interrompida");
            throw;
        }
        finally { source.Meter.Stop(); }
    }

    private async Task ReceiveAsync(Source source, string path, long? first, long? last, long? length,
        Action<long> progress, CancellationToken token)
    {
        using var response = await SendAsync(source.Endpoint, first, last, source.Tag, token,
            first is not null && source.Tag is null ? source.Modified : null);
        EnsureIdentity(response);
        if (response.RequestMessage!.RequestUri!.AbsoluteUri != source.Endpoint ||
            (source.Tag is not null && response.Headers.ETag is { } actual && source.Tag != actual.ToString()))
            throw new IOException("A origem mudou durante o download.");
        if (first is { } start)
        {
            var range = response.Content.Headers.ContentRange;
            // 412 e 416: o arquivo mudou. Outros erros são recusa desta conexão, não do arquivo.
            if ((int)response.StatusCode is >= 400 and not (412 or 416))
                throw Refusal(response);
            if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" ||
                range.From != start || range.To != last || range.Length != source.Length)
                throw new RangeRejected();
            // Sem ETag, cada parte precisa trazer a mesma data; se não, baixa o arquivo inteiro de uma vez.
            if (source.Tag is null && source.Modified is { } modified && response.Content.Headers.LastModified != modified)
                throw new RangeRejected();
            if (!source.Verifiable && HintOf(response) != source.Hint)
                throw new RangeRejected();
        }
        else if (response.StatusCode != HttpStatusCode.OK)
            throw Refusal(response);

        if (length is not null && response.Content.Headers.ContentLength is { } declared && declared != length)
            throw new IOException("O tamanho informado pela origem mudou.");

        await using var input = await response.Content.ReadAsStreamAsync(token);
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
        var buffer = new byte[65536];
        long received = 0;
        while (true)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(Timeout);
            int count;
            try { count = await input.ReadAsync(buffer, deadline.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new IOException("A origem parou de enviar dados."); }
            if (count == 0)
                break;
            received += count;
            if (length is not null && received > length)
                throw new IOException("A resposta excedeu o tamanho esperado.");
            await ThrottleAsync(count, token);
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            source.Meter.Add(count);
            progress(count);
        }
        if (length is not null && received != length)
            throw new IOException("A origem encerrou a transferência antes do tamanho esperado.");
        await output.FlushAsync(token);
        output.Flush(flushToDisk: true);
    }

    private async Task<HttpResponseMessage> SendAsync(string url, long? first, long? last, string? tag, CancellationToken token,
        DateTimeOffset? unmodifiedSince = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("RBDM/0.1");
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if (first is not null)
            request.Headers.Range = new RangeHeaderValue(first, last);
        if (tag is not null)
            request.Headers.IfMatch.ParseAdd(tag);
        request.Headers.IfUnmodifiedSince = unmodifiedSince;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(Timeout);
        try { return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new SourceRefused("A origem demorou para responder."); }
        catch (HttpRequestException)
        { throw new SourceRefused("Não foi possível conectar à origem."); }
    }

    private static SourceRefused Refusal(HttpResponseMessage response)
    {
        var wait = response.Headers.RetryAfter is not { } after ? null : after.Delta ?? after.Date - DateTimeOffset.UtcNow;
        return new($"A origem recusou o download (HTTP {(int)response.StatusCode}).", (int)response.StatusCode, wait > TimeSpan.Zero ? wait : null);
    }

    private static void EnsureIdentity(HttpResponseMessage response)
    {
        if (response.Content.Headers.ContentEncoding.Any(value => !value.Equals("identity", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("A origem retornou uma codificação incompatível com transferência de bytes.");
    }

    public void Dispose() => client.Dispose();
}
