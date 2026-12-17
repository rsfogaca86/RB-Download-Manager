using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Rbdm.Core;

/// <summary>Programa externo usado pelo download de vídeos, fixado por versão e SHA-256 da fonte oficial.</summary>
public sealed record VideoTool(string Name, string Url, string Sha256, long Size, string[] Files, bool Archive);

public sealed record VideoToolsStatus(bool Installing, int Percent, string? Error);

/// <summary>
/// Baixa yt-dlp, FFmpeg e Node.js para %LOCALAPPDATA%\RBDM\tools sem pedir nada ao usuário.
/// Cada arquivo é conferido pelo SHA-256 antes de ser usado; um selo registra a versão instalada,
/// então uma nova versão do RBDM com outra fixação troca a ferramenta sozinha.
/// </summary>
public static class VideoTools
{
    public static readonly VideoTool[] Pinned =
    [
        new("yt-dlp", "https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe",
            "4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6", 18_000_000, ["yt-dlp.exe"], false),
        new("FFmpeg", "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip",
            "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd", 119_467_219, ["ffmpeg.exe", "ffprobe.exe"], true),
        new("Node.js", "https://nodejs.org/dist/v26.15.1/node-v26.15.1-win-x64.zip",
            "d2547f11d5f9b9d227c73ae32ce7c47ea9acfdf1fe77421268909c5e0c37de1e", 34_000_000, ["node.exe"], true),
    ];

    public static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RBDM", "tools");

    public static bool Supported => Environment.Is64BitOperatingSystem;

    private static string Stamp => Path.Combine(Folder, "versoes.json");
    private static string LockPath => Path.Combine(Folder, "instalando.lock");
    private static string StatusPath => Path.Combine(Folder, "preparo.json");

    private static Dictionary<string, string> ReadStamp()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Stamp)) ?? []; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Ferramentas que ainda faltam: ausentes da pasta do RBDM ou de outra versão.</summary>
    public static VideoTool[] Missing()
    {
        var stamp = ReadStamp();
        return Pinned.Where(tool => !stamp.TryGetValue(tool.Name, out var hash) || hash != tool.Sha256 ||
            !tool.Files.All(file => File.Exists(Path.Combine(Folder, file)))).ToArray();
    }

    public static bool Ready => Supported && Missing().Length == 0;

    public static VideoToolsStatus Status()
    {
        var installing = false;
        try
        {
            if (File.Exists(LockPath))
                using (new FileStream(LockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
        catch (IOException) { installing = true; }
        catch (UnauthorizedAccessException) { installing = true; }
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(StatusPath));
            var percent = json.RootElement.GetProperty("percent").GetInt32();
            var error = json.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            return new(installing, percent, installing ? null : error);
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or
            InvalidOperationException or UnauthorizedAccessException)
        { return new(installing, 0, null); }
    }

    private static readonly Lock Gate = new();
    private static Task? running;

    /// <summary>Inicia o preparo se faltar algo; chamadas repetidas reaproveitam o mesmo preparo.</summary>
    public static Task PrepareAsync(HttpClient client)
    {
        lock (Gate)
        {
            if (running is { IsCompleted: false }) return running;
            return running = Task.Run(() => EnsureAsync(client, null, CancellationToken.None));
        }
    }

    public static async Task EnsureAsync(HttpClient client, IProgress<int>? progress, CancellationToken token)
    {
        if (!Supported) throw new PlatformNotSupportedException("O download de vídeos precisa do Windows 64 bits.");
        var missing = Missing();
        if (missing.Length == 0) return;
        Directory.CreateDirectory(Folder);
        FileStream gate;
        try { gate = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException) { return; } // outro processo do RBDM já está preparando
        using (gate)
        {
            missing = Missing();
            var total = missing.Sum(t => t.Size);
            long done = 0;
            var last = -1;
            void Report(long bytes)
            {
                var percent = (int)Math.Min(99, (done + bytes) * 100 / Math.Max(1, total));
                if (percent == last) return;
                last = percent;
                WriteStatus(percent, null);
                progress?.Report(percent);
            }
            try
            {
                Report(0);
                foreach (var tool in missing)
                {
                    await InstallAsync(client, tool, Report, token);
                    done += tool.Size;
                    var stamp = ReadStamp();
                    stamp[tool.Name] = tool.Sha256;
                    File.WriteAllText(Stamp, JsonSerializer.Serialize(stamp));
                }
                WriteStatus(100, null);
                progress?.Report(100);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                WriteStatus(Math.Max(0, last), ex is IOException ? ex.Message : "Sem conexão para preparar o suporte a vídeo.");
                throw;
            }
        }
    }

    private static void WriteStatus(int percent, string? error)
    {
        try { File.WriteAllText(StatusPath, JsonSerializer.Serialize(new { percent, error })); }
        catch (IOException) { }
    }

    private static async Task InstallAsync(HttpClient client, VideoTool tool, Action<long> report, CancellationToken token)
    {
        var temp = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var response = await client.GetAsync(tool.Url, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                if (response.RequestMessage?.RequestUri is not { Scheme: "https" })
                    throw new IOException($"Download do {tool.Name} recusado.");
                await using var input = await response.Content.ReadAsStreamAsync(token);
                await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long read = 0;
                for (int n; (n = await input.ReadAsync(buffer, token)) > 0;)
                {
                    sha.AppendData(buffer, 0, n);
                    await output.WriteAsync(buffer.AsMemory(0, n), token);
                    read += n;
                    report(Math.Min(read, tool.Size));
                }
                if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(tool.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"O {tool.Name} baixado não confere com a versão esperada.");
            }
            if (!tool.Archive)
            {
                File.Move(temp, Path.Combine(Folder, tool.Files[0]), true);
                return;
            }
            using var zip = ZipFile.OpenRead(temp);
            foreach (var file in tool.Files)
            {
                var entry = zip.Entries.Where(e => e.Name.Equals(file, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.FullName.Length).FirstOrDefault()
                    ?? throw new IOException($"{file} não veio no pacote do {tool.Name}.");
                var part = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    entry.ExtractToFile(part);
                    File.Move(part, Path.Combine(Folder, file), true);
                }
                finally { File.Delete(part); }
            }
        }
        finally { File.Delete(temp); }
    }
}
