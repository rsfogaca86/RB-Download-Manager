using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rbdm.Core;

public sealed record BrowserCommand(string Command, string? Url = null, string? FileName = null, long? Size = null, VideoSelection? Video = null,
    string? Client = null, string? ClientVersion = null, BrowserCookie[]? Session = null, bool? Automatic = null,
    byte[]? Torrent = null, string? Audio = null, string? Capture = null, string? Track = null, long? Offset = null, byte[]? Data = null);
public sealed record BrowserReply(bool Ok, string Message, VideoSelection[]? Formats = null, string? Title = null,
    AudioTrack[]? Tracks = null, bool? Pending = null, string? Order = null, bool? NeedsSignIn = null, bool? Account = null, bool? Bypass = null)
{
    /// <summary>Alt + clique: o download é do navegador, sem aviso de erro.</summary>
    public static readonly BrowserReply Bypassed = new(false, "Baixando pelo navegador.", Bypass: true);
}

public static class BrowserWire
{
    // Um arquivo .torrent grande cabe inteiro na mensagem (até 16 MB, mais o acréscimo do Base64).
    private const int MaxMessage = 24 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static string PipeName { get; } = "rbdownloadmanager.v1." + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{Environment.UserDomainName}\\{Environment.UserName}:{Process.GetCurrentProcess().SessionId}")))[..24];

    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        var size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is <= 0 or > MaxMessage)
            throw new IOException("Tamanho inválido da mensagem.");
        var bytes = new byte[size];
        await stream.ReadExactlyAsync(bytes, token);
        return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new IOException("Mensagem inválida.");
    }

    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(bytes, token);
        await stream.FlushAsync(token);
    }
}
