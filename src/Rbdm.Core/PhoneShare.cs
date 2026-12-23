using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Rbdm.Core;

/// <summary>Textos da página que abre no celular, já no idioma do aplicativo.</summary>
public sealed record PhoneTexts(string Language, string Heading, string Note, string Play, string Download);

/// <summary>
/// Entrega arquivos concluídos ao celular pela rede local, por um endereço sorteado que só quem lê o QR Code conhece.
/// Vale apenas enquanto a janela do QR Code está aberta e serve somente os arquivos escolhidos. Nada passa pela internet.
/// </summary>
public sealed class PhoneShare : IDisposable
{
    private readonly record struct Item(string Path, string Name, long Length);
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly Item[] files;
    private readonly string root = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) + "/";
    private readonly PhoneTexts texts;
    private readonly long[] sent;
    private int opened;

    public string Url { get; }
    /// <summary>O celular já abriu a página.</summary>
    public bool Opened => opened > 0;
    /// <summary>Maior trecho já entregue, em porcentagem do conjunto. Só conta downloads, não a reprodução na página.</summary>
    public double Percent => files.Sum(file => file.Length) is > 0 and var total ? sent.Sum() * 100.0 / total : 0;
    /// <summary>Quantos arquivos o celular já baixou por inteiro.</summary>
    public int Delivered => files.Where((file, i) => file.Length > 0 && sent[i] >= file.Length).Count();
    public int Count => files.Length;

    /// <param name="path">Arquivo, ou pasta de um torrent.</param>
    /// <param name="address">Endereço deste computador na rede local; ver <see cref="LocalAddress"/>.</param>
    public PhoneShare(string path, PhoneTexts texts, IPAddress address)
    {
        this.texts = texts;
        var folder = Directory.Exists(path);
        files = (folder ? new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true }) : [new FileInfo(path)])
            .Select(file => new Item(file.FullName, folder ? Path.GetRelativePath(path, file.FullName) : file.Name, file.Length)).Take(500).ToArray();
        if (files.Length == 0) throw new IOException("Não há arquivos nesta pasta.");
        sent = new long[files.Length];
        listener = new TcpListener(address, 0);
        listener.Start();
        Url = $"http://{address}:{((IPEndPoint)listener.LocalEndpoint).Port}{root}";
        _ = AcceptAsync();
    }

    /// <summary>Endereço na rede de casa ou do trabalho: o da conexão que tem saída, sem redes virtuais. Nulo sem rede.</summary>
    public static IPAddress? LocalAddress()
    {
        static bool Private(IPAddress address) => address.GetAddressBytes() is var b && (b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and < 32);
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(card => card.OperationalStatus == OperationalStatus.Up && card.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp))
            .Select(card => (card, properties: card.GetIPProperties()))
            .Where(item => item.properties.GatewayAddresses.Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)))
            .OrderBy(item => item.card.Description.Contains("virtual", StringComparison.OrdinalIgnoreCase) || item.card.Description.Contains("vpn", StringComparison.OrdinalIgnoreCase))
            .SelectMany(item => item.properties.UnicastAddresses.Select(unicast => unicast.Address))
            .FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork && Private(address));
    }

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
            try
            {
                var stream = client.GetStream();
                while (await MediaServer.ReadHeadAsync(stream, stop.Token) is { } head && await RespondAsync(stream, head)) { }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task<bool> RespondAsync(NetworkStream stream, string[] head)
    {
        var request = head[0].Split(' ');
        var parts = request.Length < 3 || request[0] is not ("GET" or "HEAD") || !request[1].StartsWith(root, StringComparison.Ordinal) ? null : request[1][root.Length..].Split('/');
        if (parts is [""])
        {
            Interlocked.Increment(ref opened);
            var page = Encoding.UTF8.GetBytes(Page());
            await WriteAsync($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {page.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\n" +
                "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\r\n\r\n");
            if (request[0] == "GET") await stream.WriteAsync(page, stop.Token);
            return true;
        }
        if (parts is not [var action and ("abrir" or "baixar"), var number, _] || !int.TryParse(number, out var index) || index < 0 || index >= files.Length)
        {
            await WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            return false;
        }
        var file = files[index];
        await using var source = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, true);
        long first = 0, last = file.Length - 1;
        var range = head.FirstOrDefault(line => line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))?[6..].Trim();
        if (range is not null && !MediaServer.TryRange(range, file.Length, out first, out last))
        {
            await WriteAsync($"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{file.Length}\r\nContent-Length: 0\r\n\r\n");
            return true;
        }
        await WriteAsync($"HTTP/1.1 {(range is null ? "200 OK" : "206 Partial Content")}\r\nContent-Type: {MediaServer.TypeOf(file.Name)}\r\nAccept-Ranges: bytes\r\n" +
            $"Content-Length: {last - first + 1}\r\n" + (range is null ? "" : $"Content-Range: bytes {first}-{last}/{file.Length}\r\n") +
            (action == "baixar" ? "Content-Disposition: attachment; filename*=UTF-8''" + Uri.EscapeDataString(Path.GetFileName(file.Name)) + "\r\n" : "") +
            "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n\r\n");
        if (request[0] == "HEAD") return true;
        source.Position = first;
        var buffer = new byte[256 * 1024];
        while (first <= last)
        {
            var count = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, last - first + 1)), stop.Token);
            if (count <= 0) return false;
            await stream.WriteAsync(buffer.AsMemory(0, count), stop.Token);
            first += count;
            if (action == "baixar") sent[index] = Math.Max(sent[index], first);
        }
        return true;

        async Task WriteAsync(string text) => await stream.WriteAsync(Encoding.Latin1.GetBytes(text), stop.Token);
    }

    private static string Size(long bytes) => bytes >= 1 << 30 ? $"{bytes / (double)(1 << 30):0.0} GB" : bytes >= 1 << 20 ? $"{bytes / (double)(1 << 20):0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    private string Page()
    {
        var rows = new StringBuilder();
        for (var i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var link = $"{i}/{Uri.EscapeDataString(Path.GetFileName(file.Name))}";
            var plays = MediaServer.TypeOf(file.Name)[..5] is "video" or "audio" or "image";
            rows.Append($"<li><b>{WebUtility.HtmlEncode(file.Name)}</b><small>{Size(file.Length)}</small><div><a class=main href=\"baixar/{link}\">{WebUtility.HtmlEncode(texts.Download)}</a>" +
                (plays ? $"<a href=\"abrir/{link}\">{WebUtility.HtmlEncode(texts.Play)}</a>" : "") + "</div></li>");
        }
        return $$$"""
            <!doctype html><html lang="{{{texts.Language}}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>RBDM</title><style>
            :root{color-scheme:light dark;--canvas:#e9edf4;--card:#fcfdfe;--ink:#0f1b33;--muted:#4f5d78;--soft:#e3e9f3;--accent:#1d4ed0;--on:#fff}
            @media(prefers-color-scheme:dark){:root{--canvas:#0a1122;--card:#121c33;--ink:#ecf1fb;--muted:#9dacc9;--soft:#213052;--accent:#ddbf76;--on:#221a03}}
            *{box-sizing:border-box}body{margin:0;background:var(--canvas);color:var(--ink);font:17px/1.5 system-ui,sans-serif}
            header{background:#0a1a3a;color:#fff;padding:26px 20px 22px}header span{color:#ddbf76;font-weight:650}h1{font-size:25px;line-height:1.2;margin:6px 0 0;text-wrap:balance}
            main{padding:16px 16px 40px;max-width:640px;margin:auto}ul{list-style:none;margin:0;padding:0;display:grid;gap:12px}
            li{background:var(--card);border-radius:12px;padding:18px}b{display:block;font-weight:650;overflow-wrap:anywhere}small{display:block;color:var(--muted);font-size:15px;margin-top:2px}
            div{display:flex;gap:10px;margin-top:14px}a{flex:1;text-align:center;padding:13px;border-radius:8px;background:var(--soft);color:var(--ink);font-weight:650;text-decoration:none}
            a.main{background:var(--accent);color:var(--on)}a:focus-visible{outline:3px solid var(--accent);outline-offset:2px}p{color:var(--muted);font-size:15px;margin:18px 4px}
            </style></head><body><header><span>RB Download Manager</span><h1>{{{WebUtility.HtmlEncode(texts.Heading)}}}</h1></header><main><ul>{{{rows}}}</ul><p>{{{WebUtility.HtmlEncode(texts.Note)}}}</p></main></body></html>
            """;
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
    }
}
