using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Rbdm.Core;

/// <summary>
/// Arquivo publicado na release. O SHA-256 vem do campo digest que o GitHub calcula para cada arquivo
/// (Checksum) ou, em releases antigas, de um arquivo .sha256 anexado (ChecksumUrl).
/// </summary>
public sealed record ReleaseAsset(string Name, string Url, string? ChecksumUrl, string? Checksum = null);

/// <summary>Release publicada no GitHub: instalador e, só nas antigas, o pacote portátil (ZIP).</summary>
public sealed record AppRelease(Version Version, string Tag, ReleaseAsset? Package, ReleaseAsset? Setup,
    string PageUrl, string Notes);

/// <summary>Consulta, baixa e prepara atualizações publicadas em GitHub Releases.</summary>
public static class AppUpdates
{
    public const string PackageSuffix = "-win-x86-x64-autonomo.zip";
    public const string SetupPrefix = "RBDM-Setup-";
    /// <summary>Marca o ZIP sem programa que só faz as versões até a 0.5.23 enxergarem a release.</summary>
    public const string CompatibilityMark = "-compatibilidade-";

    /// <summary>Desinstalador do Inno Setup na raiz: o RBDM foi instalado pelo instalador.</summary>
    public static bool IsInstalled(string packageRoot) => File.Exists(Path.Combine(packageRoot, "unins000.exe"));

    /// <summary>A cópia instalada usa o instalador. A portátil precisa do ZIP, que as releases novas não trazem.</summary>
    public static bool CanApply(AppRelease release, string? packageRoot) => packageRoot != null &&
        (release.Package != null || release.Setup != null && IsInstalled(packageRoot));

    public static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RBDM-Updater", "1.0"));
        return client;
    }

    public static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        var value = text?.Trim().TrimStart('v', 'V');
        if (string.IsNullOrEmpty(value) || value.Contains('-')) return false;
        if (!Version.TryParse(value, out var parsed) || parsed.Build < 0) return false;
        version = new Version(parsed.Major, parsed.Minor, parsed.Build);
        return true;
    }

    public static bool IsNewer(Version candidate, Version current) =>
        new Version(candidate.Major, candidate.Minor, Math.Max(candidate.Build, 0)) >
        new Version(current.Major, current.Minor, Math.Max(current.Build, 0));

    /// <summary>Lê a resposta de /releases/latest. Ignora rascunhos, pré-lançamentos e releases sem arquivo com checksum.</summary>
    public static AppRelease? Parse(JsonElement root)
    {
        if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
        if (!TryParseVersion(tag, out var version)) return null;
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var digests = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var asset in assets.EnumerateArray())
                if (asset.TryGetProperty("name", out var n) && n.GetString() is { } name &&
                    asset.TryGetProperty("browser_download_url", out var u) && u.GetString() is { } url && IsTrustedUrl(url))
                {
                    files[name] = url;
                    if (asset.TryGetProperty("digest", out var d) && ReadDigest(d.GetString()) is { } digest) digests[name] = digest;
                }
        ReleaseAsset? Find(string name)
        {
            if (!files.TryGetValue(name, out var url)) return null;
            if (digests.TryGetValue(name, out var digest)) return new ReleaseAsset(name, url, null, digest);
            return files.TryGetValue(name + ".sha256", out var sum) ? new ReleaseAsset(name, url, sum) : null;
        }
        var package = files.Keys.Where(k => k.EndsWith(PackageSuffix, StringComparison.OrdinalIgnoreCase) &&
                !k.Contains(CompatibilityMark, StringComparison.OrdinalIgnoreCase))
            .Select(Find).FirstOrDefault(a => a != null);
        var setup = Find($"{SetupPrefix}{version.ToString(3)}.exe");
        if ((setup ?? package) is not { } main) return null;
        var page = root.TryGetProperty("html_url", out var h) && IsTrustedUrl(h.GetString()) ? h.GetString()! : main.Url;
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        return new AppRelease(version, tag!, package, setup, page, notes);
    }

    private static bool IsTrustedUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase));

    public static async Task<AppRelease?> LatestAsync(HttpClient client, string repository, CancellationToken cancel) =>
        (await LatestConditionalAsync(client, repository, null, cancel).ConfigureAwait(false)).Release;

    /// <summary>
    /// Consulta condicional (ETag): se nada mudou o GitHub responde 304, que não consome a cota de requisições.
    /// NotModified indica que o chamador deve manter a release que já tinha.
    /// </summary>
    public static async Task<(AppRelease? Release, string? ETag, bool NotModified)> LatestConditionalAsync(
        HttpClient client, string repository, string? etag, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/releases/latest");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        if (etag != null) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        using var response = await client.SendAsync(request, cancel).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotModified) return (null, etag, true);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return (null, null, false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancel).ConfigureAwait(false);
        return (Parse(json.RootElement), response.Headers.ETag?.ToString(), false);
    }

    /// <summary>Campo digest do GitHub ("sha256:hex"). Outros algoritmos são ignorados.</summary>
    public static string? ReadDigest(string? digest) =>
        digest is { Length: 71 } && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
        digest[7..].All(Uri.IsHexDigit) ? digest[7..].ToUpperInvariant() : null;

    /// <summary>Primeiro campo hexadecimal de 64 caracteres no arquivo .sha256 (formato de sha256sum ou Get-FileHash).</summary>
    public static string? ReadChecksum(string text)
    {
        foreach (var token in text.Split([' ', '\t', '\r', '\n', '*'], StringSplitOptions.RemoveEmptyEntries))
            if (token.Length == 64 && token.All(Uri.IsHexDigit)) return token.ToUpperInvariant();
        return null;
    }

    /// <summary>
    /// Raiz do pacote universal (RBDM.exe na raiz e app/x86, app/x64) a partir da pasta do executável em execução.
    /// Retorna null fora do pacote, por exemplo ao rodar pelo dotnet build.
    /// </summary>
    public static string? PackageRoot(string baseDirectory)
    {
        var folder = new DirectoryInfo(Path.TrimEndingDirectorySeparator(baseDirectory));
        if (folder.Parent is not { Name: var parentName } app || !parentName.Equals("app", StringComparison.OrdinalIgnoreCase))
            return null;
        var root = app.Parent;
        if (root is null || !File.Exists(Path.Combine(root.FullName, "RBDM.exe"))) return null;
        return root.FullName;
    }

    /// <summary>Baixa o instalador da release e confere o SHA-256. Devolve o caminho do .exe verificado.</summary>
    public static async Task<string> DownloadSetupAsync(HttpClient client, AppRelease release, string workFolder,
        IProgress<double>? progress, CancellationToken cancel)
    {
        var setup = release.Setup ?? throw new InvalidOperationException("Esta versão não tem instalador.");
        var stage = NewStage(workFolder, release);
        var file = Path.Combine(stage, setup.Name);
        await DownloadVerifiedAsync(client, setup, file, progress, cancel).ConfigureAwait(false);
        return file;
    }

    /// <summary>Baixa o ZIP, confere o SHA-256 publicado e extrai em uma pasta nova. Devolve a pasta do pacote extraído.</summary>
    public static async Task<string> DownloadAsync(HttpClient client, AppRelease release, string workFolder,
        IProgress<double>? progress, CancellationToken cancel)
    {
        var package = release.Package ?? throw new InvalidOperationException("Esta versão não tem pacote portátil.");
        var stage = NewStage(workFolder, release);
        var archive = Path.Combine(stage, package.Name);
        await DownloadVerifiedAsync(client, package, archive, progress, cancel).ConfigureAwait(false);
        var extracted = Path.Combine(stage, "pacote");
        ZipFile.ExtractToDirectory(archive, extracted);
        File.Delete(archive);
        return LocatePackage(extracted) ?? throw new InvalidDataException("O pacote baixado não contém RBDM.exe.");
    }

    private static string NewStage(string workFolder, AppRelease release)
    {
        var stage = Path.Combine(workFolder, release.Version.ToString(3));
        if (Directory.Exists(stage)) Directory.Delete(stage, true);
        Directory.CreateDirectory(stage);
        return stage;
    }

    private static async Task DownloadVerifiedAsync(HttpClient client, ReleaseAsset asset, string target,
        IProgress<double>? progress, CancellationToken cancel)
    {
        var expected = asset.Checksum ?? (asset.ChecksumUrl is { } sumUrl
                ? ReadChecksum(await client.GetStringAsync(sumUrl, cancel).ConfigureAwait(false)) : null)
            ?? throw new InvalidDataException("O arquivo de verificação da atualização é inválido.");
        using var response = await client.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cancel)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0;
        string actual;
        await using (var input = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
        await using (var output = File.Create(target))
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
            {
                sha.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                done += read;
                if (total > 0) progress?.Report((double)done / total);
            }
            actual = Convert.ToHexString(sha.GetHashAndReset());
        }
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(target);
            throw new InvalidDataException("O SHA-256 da atualização não confere. O download foi descartado.");
        }
    }

    /// <summary>O ZIP traz uma pasta RBDM-x.y.z-...; aceita também RBDM.exe direto na raiz.</summary>
    public static string? LocatePackage(string extracted)
    {
        if (File.Exists(Path.Combine(extracted, "RBDM.exe"))) return extracted;
        var inner = Directory.GetDirectories(extracted);
        return inner.Length == 1 && File.Exists(Path.Combine(inner[0], "RBDM.exe")) ? inner[0] : null;
    }
}
