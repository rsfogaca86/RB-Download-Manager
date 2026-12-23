using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Rbdm.Core;

/// <summary>
/// Entrega um arquivo ainda em download ao player deste computador. Só escuta em 127.0.0.1, num endereço sorteado,
/// e serve um único arquivo. A leitura espera os dados chegarem e continua no arquivo final quando o download termina.
/// </summary>
internal sealed class MediaServer : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly string path;
    private readonly string type;
    private readonly long length;
    private readonly Func<long, Memory<byte>, CancellationToken, Task<int>> read;

    public string Url { get; }

    public MediaServer(string name, long length, Func<long, Memory<byte>, CancellationToken, Task<int>> read)
    {
        this.length = length;
        this.read = read;
        type = TypeOf(name);
        path = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) + "/" + Uri.EscapeDataString(name);
        listener.Start();
        Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}{path}";
        _ = AcceptAsync();
    }

    internal static string TypeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4", ".mkv" => "video/x-matroska", ".webm" => "video/webm", ".avi" => "video/x-msvideo",
        ".mov" => "video/quicktime", ".mpg" or ".mpeg" => "video/mpeg", ".ts" => "video/mp2t", ".wmv" => "video/x-ms-wmv",
        ".mp3" => "audio/mpeg", ".m4a" or ".aac" => "audio/mp4", ".flac" => "audio/flac", ".wav" => "audio/wav",
        ".ogg" or ".opus" => "audio/ogg", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif",
        ".webp" => "image/webp", ".pdf" => "application/pdf", ".apk" => "application/vnd.android.package-archive", _ => "application/octet-stream"
    };

    private async Task AcceptAsync()
    {
        try
        {
            while (true) _ = ServeAsync(await listener.AcceptTcpClientAsync(stop.Token));
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                while (await ReadHeadAsync(stream, stop.Token) is { } head && await RespondAsync(stream, head)) { }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException) { }
        }
    }

    internal static async Task<string[]?> ReadHeadAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[16384];
        var count = 0;
        while (count < buffer.Length)
        {
            var got = await stream.ReadAsync(buffer.AsMemory(count), token);
            if (got == 0) return null;
            count += got;
            if (buffer.AsSpan(0, count).EndsWith("\r\n\r\n"u8))
                return Encoding.Latin1.GetString(buffer, 0, count).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        }
        return null;
    }

    private async Task<bool> RespondAsync(NetworkStream stream, string[] head)
    {
        var request = head[0].Split(' ');
        if (request.Length < 3 || request[0] is not ("GET" or "HEAD") || request[1] != path)
        {
            await WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            return false;
        }
        long first = 0, last = length - 1;
        var range = head.FirstOrDefault(line => line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))?[6..].Trim();
        if (range is not null && !TryRange(range, length, out first, out last))
        {
            await WriteAsync($"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{length}\r\nContent-Length: 0\r\n\r\n");
            return true;
        }
        await WriteAsync($"HTTP/1.1 {(range is null ? "200 OK" : "206 Partial Content")}\r\nContent-Type: {type}\r\nAccept-Ranges: bytes\r\n" +
            $"Content-Length: {last - first + 1}\r\n" + (range is null ? "" : $"Content-Range: bytes {first}-{last}/{length}\r\n") +
            "X-Content-Type-Options: nosniff\r\n\r\n");
        if (request[0] == "HEAD") return true;
        var buffer = new byte[128 * 1024];
        while (first <= last)
        {
            var count = await read(first, buffer.AsMemory(0, (int)Math.Min(buffer.Length, last - first + 1)), stop.Token);
            if (count <= 0) return false;
            await stream.WriteAsync(buffer.AsMemory(0, count), stop.Token);
            first += count;
        }
        return true;

        async Task WriteAsync(string text) => await stream.WriteAsync(Encoding.Latin1.GetBytes(text), stop.Token);
    }

    internal static bool TryRange(string value, long length, out long first, out long last)
    {
        (first, last) = (0, length - 1);
        if (!value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = value[6..].Split(',')[0].Split('-');
        if (parts.Length != 2) return false;
        if (parts[0].Length == 0)
        {
            if (!long.TryParse(parts[1], out var tail) || tail <= 0) return false;
            first = Math.Max(0, length - tail);
            return true;
        }
        if (!long.TryParse(parts[0], out first) || first < 0 || first >= length) return false;
        if (parts[1].Length > 0)
        {
            if (!long.TryParse(parts[1], out last) || last < first) return false;
            last = Math.Min(last, length - 1);
        }
        return true;
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
    }
}
