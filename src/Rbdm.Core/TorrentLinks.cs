using System.Text;
using MonoTorrent;

namespace Rbdm.Core;

/// <summary>O que baixar de um torrent. Files nulo significa todos os arquivos.</summary>
public sealed record TorrentSelection(string Hash, int[]? Files = null, bool Sequential = false, bool Private = false);

public sealed record TorrentFile(int Index, string Path, long Size)
{
    private static readonly string[] Playable = [".mp4", ".mkv", ".webm", ".avi", ".mov", ".m4v", ".mpg", ".mpeg", ".wmv", ".flv",
        ".ts", ".3gp", ".ogv", ".mp3", ".m4a", ".flac", ".wav", ".ogg", ".opus", ".aac", ".wma"];

    public bool IsMedia => Playable.Contains(System.IO.Path.GetExtension(Path).ToLowerInvariant());
}

/// <summary>Conteúdo de um torrent já conhecido.</summary>
public sealed record TorrentInfo(string Hash, string Name, long Size, TorrentFile[] Files, bool Private, string Magnet);

/// <summary>Reconhece e monta links magnet.</summary>
public static class TorrentLinks
{
    public const string FileType = "application/x-bittorrent";
    private const int MaxLink = 16384;

    public static bool IsTorrentName(string? name) =>
        name is not null && name.TrimEnd('/').EndsWith(".torrent", StringComparison.OrdinalIgnoreCase);

    /// <summary>Link magnet ou o código (hash) do torrent colado sozinho.</summary>
    public static bool IsMagnet(string? text) => Parse(text) is not null;

    /// <summary>Endereço HTTP que termina em .torrent.</summary>
    public static bool IsTorrentUrl(string? text) => Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && IsTorrentName(uri!.AbsolutePath);

    /// <summary>Deixa o link num formato único, só com o que o RBDM usa. Nulo quando não é um magnet válido.</summary>
    public static string? Normalize(string? text) => Parse(text) is { } link
        ? Build(link.InfoHashes, link.Name, link.AnnounceUrls, link.Webseeds) : null;

    public static string HashOf(string magnet) => Key((Parse(magnet) ??
        throw new ArgumentException("O link magnet não é válido.")).InfoHashes);

    /// <summary>Nome que vem no próprio link, antes de conhecer os arquivos.</summary>
    public static string NameOf(string magnet) => Parse(magnet) is not { } link ? "Torrent" :
        string.IsNullOrWhiteSpace(link.Name) ? "Torrent " + Key(link.InfoHashes)[..8] : DownloadRequest.CleanName(link.Name);

    internal static string Key(InfoHashes hashes) => hashes.V1OrV2.ToHex();

    internal static MagnetLink? Parse(string? text)
    {
        var value = text?.Trim() ?? "";
        if (value.Length is 0 or > MaxLink) return null;
        if (value.Length == 40 && value.All(Uri.IsHexDigit)) value = "magnet:?xt=urn:btih:" + value;
        if (!value.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) return null;
        try { return MagnetLink.Parse(value); }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IndexOutOfRangeException or NotSupportedException) { return null; }
    }

    internal static string Build(InfoHashes hashes, string? name, IEnumerable<string>? trackers, IEnumerable<string>? webSeeds = null)
    {
        var link = new StringBuilder("magnet:?");
        if (hashes.V1 is { } v1) link.Append("xt=urn:btih:").Append(v1.ToHex());
        if (hashes.V2 is { } v2) link.Append(hashes.V1 is null ? "" : "&").Append("xt=urn:btmh:1220").Append(v2.ToHex());
        if (!string.IsNullOrWhiteSpace(name)) link.Append("&dn=").Append(Uri.EscapeDataString(name));
        Append("tr", trackers, "http", "https", "udp");
        Append("ws", webSeeds, "http", "https");
        return link.ToString();

        void Append(string key, IEnumerable<string>? urls, params string[] schemes)
        {
            foreach (var url in (urls ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Take(40))
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && schemes.Contains(uri.Scheme) && link.Length + url.Length * 2 < MaxLink)
                    link.Append('&').Append(key).Append('=').Append(Uri.EscapeDataString(url));
        }
    }
}
