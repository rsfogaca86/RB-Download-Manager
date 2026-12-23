using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Rbdm.Core;

public enum TransferState { Queued, Running, Pausing, Paused, Completed, Failed }

public sealed record DownloadRequest(string Url, string Folder, string? FileName = null,
    string[]? Mirrors = null, string? Sha256 = null, int Connections = 8, long? ExpectedSize = null,
    VideoSelection? Video = null, string? WorkRoot = null, TorrentSelection? Torrent = null)
{
    public const int MaxConnections = 32;

    public DownloadRequest Validate()
    {
        if (Torrent is not null || TorrentLinks.IsMagnet(Url)) return ValidateTorrent();
        var primary = ValidateUrl(Url);
        if (Video is { } video)
        {
            video.Validate();
            if (!video.IsStream) primary = YouTube.Canonical(primary);
        }
        var urls = (Mirrors ?? []).Select(ValidateUrl).Distinct().Where(url => url != primary).ToArray();
        var hash = Sha256?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(hash) && (hash.Length != 64 || !hash.All(Uri.IsHexDigit)))
            throw new ArgumentException("O SHA-256 deve ter 64 caracteres hexadecimais.");
        if (urls.Length > 8)
            throw new ArgumentException("Use até oito espelhos por download.");
        if (urls.Length > 0 && string.IsNullOrEmpty(hash))
            throw new ArgumentException("Informe o SHA-256 esperado para usar espelhos.");
        // Um link .m3u8 ou .mpd é só o índice do vídeo: baixa o vídeo, não o índice. Com SHA-256, vale o arquivo exato.
        var media = Video ?? (Streams.IsManifest(primary) && urls.Length == 0 && string.IsNullOrEmpty(hash)
            ? VideoSelection.Stream() : null);
        var stream = media?.IsStream == true;
        if (stream && (urls.Length > 0 || !string.IsNullOrEmpty(hash)))
            throw new ArgumentException("Vídeos em HLS ou DASH não usam espelhos nem SHA-256.");
        if (string.IsNullOrWhiteSpace(Folder))
            throw new ArgumentException("Escolha uma pasta de destino.");
        if (Connections is < 1 or > MaxConnections)
            throw new ArgumentException($"Escolha entre 1 e {MaxConnections} conexões.");
        return this with
        {
            Url = primary, Mirrors = urls, Sha256 = string.IsNullOrEmpty(hash) ? null : hash,
            Video = media, ExpectedSize = stream ? null : ExpectedSize,
            Folder = Path.GetFullPath(Folder), FileName = stream ? Streams.NameFor(primary, FileName) : string.IsNullOrWhiteSpace(FileName) ? null : CleanName(FileName)
        };
    }

    private DownloadRequest ValidateTorrent()
    {
        var magnet = TorrentLinks.Normalize(Url) ?? throw new ArgumentException("O link magnet não é válido.");
        if (string.IsNullOrWhiteSpace(Folder))
            throw new ArgumentException("Escolha uma pasta de destino.");
        if (Torrent?.Files is { Length: 0 })
            throw new ArgumentException("Escolha ao menos um arquivo do torrent.");
        return this with
        {
            Url = magnet, Folder = Path.GetFullPath(Folder), Mirrors = [], Sha256 = null, Video = null, WorkRoot = null, Connections = 1,
            FileName = CleanName(string.IsNullOrWhiteSpace(FileName) ? TorrentLinks.NameOf(magnet) : FileName),
            Torrent = (Torrent ?? new("")) with { Hash = TorrentLinks.HashOf(magnet) }
        };
    }

    public static string ValidateUrl(string value)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0 || uri.AbsoluteUri.Length > 8192)
            throw new ArgumentException("Informe um endereço HTTP ou HTTPS válido, sem credenciais na URL.");
        return uri.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);
    }

    public static string NameFromUrl(string url)
    {
        var path = new Uri(url).AbsolutePath.TrimEnd('/');
        return CleanName(Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]));
    }

    public static string ResolveName(string? custom, string server, string endpoint, string original, string? mime)
    {
        var name = CleanName(custom ?? server);
        if (Path.HasExtension(name))
            return name;

        var extension = new[] { server, NameFromUrl(endpoint), NameFromUrl(original) }
            .Select(Path.GetExtension)
            .FirstOrDefault(ext => ext is { Length: > 1 and <= 16 } && ext.ToLowerInvariant() is not
                (".php" or ".aspx" or ".asp" or ".cgi" or ".jsp" or ".ashx"));
        extension ??= mime?.ToLowerInvariant() switch
        {
            "application/x-iso9660-image" or "application/x-cd-image" => ".iso",
            "application/pdf" => ".pdf",
            "application/zip" => ".zip",
            "application/x-7z-compressed" => ".7z",
            "application/vnd.rar" => ".rar",
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "video/mp4" => ".mp4",
            "audio/mpeg" => ".mp3",
            _ => ""
        };
        return CleanName(name[..Math.Min(name.Length, 160 - extension.Length)] + extension);
    }

    public static string CleanName(string value)
    {
        var leaf = value.Replace('\\', '/').Split('/')[^1];
        leaf = new string(leaf.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray());
        leaf = leaf[..Math.Min(160, leaf.Length)].Trim(' ', '.');
        if (leaf.Length == 0)
            return "download";
        var stem = leaf.Split('.')[0].TrimEnd(' ');
        return Regex.IsMatch(stem, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? "_" + leaf : leaf;
    }
}

public sealed record Transfer(Guid Id, DownloadRequest Request, TransferState State = TransferState.Queued,
    long Received = 0, long? Total = null, string? FileName = null, string? Output = null, string? Error = null, SourceStats[]? Sources = null,
    ConnectionStats[]? Connections = null, bool Pending = false,
    DateTimeOffset? Added = null, DateTimeOffset? Finished = null, ConnectionNotice? Notice = null,
    long Uploaded = 0, bool Seeding = false, bool KeepSeeding = false, bool Hidden = false)
{
    /// <summary>Concluído por inteiro: a chave Compartilhando pode ser ligada. Com arquivos desmarcados faltariam partes.</summary>
    [JsonIgnore] public bool CanSeed => State == TransferState.Completed && Output is not null && Request.Torrent is { Files: null };
    /// <summary>Situação do torrent neste instante. Não vai para o arquivo da fila.</summary>
    [JsonIgnore] public TorrentStats? Swarm { get; init; }
    [JsonIgnore] public bool IsTorrent => Request.Torrent is not null;
    [JsonIgnore] public string DisplayName => FileName ?? Request.FileName ?? DownloadRequest.NameFromUrl(Request.Url);
    [JsonIgnore] public string WorkDirectory => Path.Combine(Request.WorkRoot ?? Request.Folder, $".rbdm-{Id:N}");
}
