using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using MonoTorrent;
using MonoTorrent.BEncoding;
using MonoTorrent.Client;

namespace Rbdm.Core;

/// <summary>
/// Torrents híbridos trazem a mesma lista em dois formatos, v1 e v2. O MonoTorrent 3.0.2 recusa em silêncio os que não
/// têm as duas listas idênticas (ordem ou preenchimento diferentes, comum em outros programas) e, nos demais, não baixa
/// nada até alguém enviar os códigos v2, que muitos programas não enviam. Aqui eles são usados só pela parte v1, que
/// todos entendem e que confere cada parte sozinha. O MonoTorrent não oferece essa escolha, então é feito por dentro;
/// os testes conferem.
/// </summary>
internal static class HybridTorrents
{
    private const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    public static Torrent Open(byte[] data)
    {
        var (all, hashes) = BEncodedDictionary.DecodeTorrent(data);
        if (all["info"] is not BEncodedDictionary info || !info.ContainsKey("pieces") ||
            !info.ContainsKey("meta version") && !info.ContainsKey("file tree")) return Torrent.Load(data);
        if (typeof(Torrent).GetProperty("InfoHashes", Inside) is not { } identity ||
            typeof(Torrent).GetProperty("InfoMetadata", Inside) is not { } original) return Torrent.Load(data);
        ReadOnlyMemory<byte> complete = info.Encode();
        info.Remove("meta version");
        info.Remove("file tree");
        all.Remove("piece layers");
        var torrent = Torrent.Load(all);
        // O código e a lista entregue a outros computadores continuam os do torrent original.
        identity.SetValue(torrent, InfoHashes.FromV1(InfoHash.FromMemory(hashes.SHA1)));
        original.SetValue(torrent, complete);
        return torrent;
    }

    /// <summary>O mesmo link, só com o código v1 quando ele tem os dois.</summary>
    public static MagnetLink Simplify(MagnetLink link) => link.InfoHashes is { IsHybrid: true, V1: { } v1 }
        ? new(InfoHashes.FromV1(v1), link.Name, link.AnnounceUrls, link.Webseeds, link.Size) : link;

    /// <summary>
    /// Busca a lista de arquivos. Quando ela chega certa e o motor a recusa, ele pede tudo de novo para sempre; por isso
    /// o que chegou também é conferido aqui.
    /// </summary>
    public static async Task<byte[]> FetchAsync(ClientEngine engine, MagnetLink link, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var fetch = engine.DownloadMetadataAsync(link, stop.Token);
        while (await Task.WhenAny(fetch, Task.Delay(500, CancellationToken.None)) != fetch)
        {
            if (Received(engine, link.InfoHashes) is not { } info) continue;
            stop.Cancel();
            try { return (await fetch).ToArray(); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Wrap(info, link.AnnounceUrls); }
        }
        return (await fetch).ToArray();
    }

    private static byte[] Wrap(byte[] info, IEnumerable<string> trackers)
    {
        var tiers = new BEncodedList(trackers.Select(url => (BEncodedValue)new BEncodedList { (BEncodedString)url }));
        return [.. "d13:announce-list"u8, .. tiers.Encode(), .. "4:info"u8, .. info, .. "e"u8];
    }

    /// <summary>A lista que o motor já recebeu, só se o código dela for o do link.</summary>
    internal static byte[]? Received(ClientEngine engine, InfoHashes hashes)
    {
        if (typeof(ClientEngine).GetField("allTorrents", Inside)?.GetValue(engine) is not List<TorrentManager> all) return null;
        TorrentManager? manager;
        try { manager = all.ToArray().FirstOrDefault(item => item?.InfoHashes == hashes); }
        catch (ArgumentException) { return null; /* A lista mudou durante a cópia: fica para a próxima vez. */ }
        if (manager is null || typeof(TorrentManager).GetProperty("Mode", Inside)?.GetValue(manager) is not { } mode ||
            mode.GetType().GetProperty("Stream", Inside)?.GetValue(mode) is not byte[] stream) return null;
        var copy = (byte[])stream.Clone();
        return hashes.V1 is { } v1 && v1.Span.SequenceEqual(SHA1.HashData(copy)) ||
            hashes.V2 is { } v2 && v2.Span.SequenceEqual(SHA256.HashData(copy)) ? copy : null;
    }
}
