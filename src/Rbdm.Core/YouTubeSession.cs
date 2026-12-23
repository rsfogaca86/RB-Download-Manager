using System.Text;

namespace Rbdm.Core;

/// <summary>Cookie do YouTube enviado pela extensão, só depois que o usuário autoriza no painel.</summary>
public sealed record BrowserCookie(string Name, string Value, string Domain, string Path = "/", bool Secure = true,
    double? Expires = null);

/// <summary>
/// Sessão do YouTube do próprio usuário. Vive só na memória: não entra na fila nem no histórico. O yt-dlp só lê
/// cookies de um arquivo, então cada execução ganha uma cópia temporária, apagada assim que o processo termina.
/// </summary>
public sealed class YouTubeSession
{
    private readonly string content;

    private YouTubeSession(string content) => this.content = content;

    public static string Folder => Path.Combine(Path.GetDirectoryName(BrowserLink.Folder)!, "sessao");

    /// <summary>Aceita só cookies do youtube.com de uma conta conectada; em outro caso não há sessão (null).</summary>
    public static YouTubeSession? From(BrowserCookie[]? cookies)
    {
        static bool Clean(string? text) => text != null && !text.Any(char.IsControl);
        var valid = (cookies ?? []).Where(c => c is not null && !string.IsNullOrEmpty(c.Name) && Clean(c.Name) &&
            Clean(c.Value) && Clean(c.Path) && c.Path.StartsWith('/') && c.Domain is { } domain && Clean(domain) &&
            (domain.TrimStart('.') == "youtube.com" || domain.EndsWith(".youtube.com", StringComparison.Ordinal))).ToArray();
        if (!valid.Any(c => c.Name == "LOGIN_INFO") ||
            !valid.Any(c => c.Name is "SAPISID" or "__Secure-1PAPISID" or "__Secure-3PAPISID"))
            return null;
        var text = new StringBuilder("# Netscape HTTP Cookie File\n");
        foreach (var c in valid)
            text.Append(string.Join('\t', c.Domain, c.Domain.StartsWith('.') ? "TRUE" : "FALSE", c.Path,
                c.Secure ? "TRUE" : "FALSE", c.Expires is > 0 and < 1e11 ? ((long)c.Expires).ToString() : "0",
                c.Name, c.Value)).Append('\n');
        return new(text.ToString());
    }

    /// <summary>Grava a cópia que o yt-dlp vai ler. Descarte o resultado para apagar o arquivo.</summary>
    public TemporaryFile Open()
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".txt");
        try { File.WriteAllText(path, content); }
        catch { TemporaryFile.Delete(path); throw; }
        return new(path);
    }

    /// <summary>Apaga cópias que sobraram de um encerramento forçado. Consultas em andamento duram menos que isso.</summary>
    public static void CleanLeftovers()
    {
        try
        {
            foreach (var file in Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.txt") : [])
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromMinutes(2)) TemporaryFile.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public sealed class TemporaryFile(string path) : IDisposable
    {
        public string Path { get; } = path;
        public void Dispose() => Delete(Path);

        internal static void Delete(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
