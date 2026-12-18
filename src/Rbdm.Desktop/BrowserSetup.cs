using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace Rbdm.Desktop;

/// <summary>Navegador encontrado no Windows e o que o RBDM precisa para instalar a extensão nele.</summary>
internal sealed record BrowserTarget(string Name, string Executable, string ExtensionsPage, string Family,
    string[] ProfileRoots);

/// <summary>
/// Detecta navegadores, mantém a extensão em uma pasta fixa da conta (atualizada junto com o RBDM)
/// e confere nos perfis se a extensão já foi carregada.
/// </summary>
internal static class BrowserSetup
{
    public static string PackageRoot { get; } = new DirectoryInfo(AppContext.BaseDirectory).Parent is { Name: "app", Parent: { } root }
        && File.Exists(Path.Combine(root.FullName, "RBDM.exe")) ? root.FullName : AppContext.BaseDirectory;

    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static string ExtensionsRoot { get; } = Path.Combine(Local, "RBDM", "extensao");

    public static string FolderFor(string family) => Path.Combine(ExtensionsRoot, family);

    /// <summary>ID da extensão na loja do Edge (RbdmEdgeStoreId no Directory.Build.props), ou null antes de publicada.</summary>
    public static string? EdgeStoreId { get; } = StoreId("EdgeStoreId");

    /// <summary>ID da extensão na Chrome Web Store (RbdmChromeStoreId no Directory.Build.props), ou null.</summary>
    public static string? ChromeStoreId { get; } = StoreId("ChromeStoreId");

    private static string? StoreId(string name) => typeof(BrowserSetup).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == name)?.Value is { Length: 32 } id && id.All(c => c is >= 'a' and <= 'p') ? id : null;

    /// <summary>Extensões que a ponte aceita: a da pasta fixa e as das lojas, que dão a cada uma um ID próprio.</summary>
    public static string[] AllowedOrigins() => new[] { ChromiumId(), EdgeStoreId, ChromeStoreId }
        .OfType<string>().Select(id => $"chrome-extension://{id}/").ToArray();

    /// <summary>O Edge instala pela loja quando a extensão já está publicada lá.</summary>
    public static bool UsesStore(BrowserTarget target) => target.Name == "Microsoft Edge" && EdgeStoreId != null;

    public static string EdgeStorePage => $"https://microsoftedge.microsoft.com/addons/detail/{EdgeStoreId}";

    /// <summary>
    /// Extensão do Firefox assinada pela Mozilla, quando o pacote a trouxer: instala com um clique e permanece.
    /// O nome leva a versão porque o Firefox mantém aberto o XPI que instalou: um arquivo novo nunca
    /// precisa sobrescrever o anterior.
    /// </summary>
    public static string SignedFirefox => Path.Combine(ExtensionsRoot, $"rbdm-firefox-{PackageVersionOrZero("firefox")}.xpi");

    public static bool HasSignedFirefox => File.Exists(SignedFirefox);

    /// <summary>Caminho que o usuário cola no navegador: a pasta no Chromium, o manifest.json no Firefox.</summary>
    public static string PathToPaste(BrowserTarget target) => target.Family == "firefox"
        ? Path.Combine(FolderFor("firefox"), "manifest.json") : FolderFor("chromium");

    /// <summary>Versão da extensão que acompanha este RBDM.</summary>
    public static string PackageVersion(string family)
    {
        using var manifest = ReadManifest(family);
        return manifest.RootElement.GetProperty("version").GetString()!;
    }

    private static string PackageVersionOrZero(string family)
    {
        try { return PackageVersion(family); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException) { return "0.0.0"; }
    }

    /// <summary>Versão da extensão na pasta fixa da conta (null se ausente ou ilegível).</summary>
    public static string? FixedFolderVersion(string family)
    {
        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(FolderFor(family), "manifest.json")));
            return manifest.RootElement.GetProperty("version").GetString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException) { return null; }
    }

    /// <summary>
    /// Copia as extensões do pacote para a pasta fixa quando o conteúdo mudou. Cada arquivo é gravado à parte
    /// (cópia temporária e troca, com novas tentativas): um arquivo em uso não impede a atualização dos outros.
    /// Devolve as falhas; vazio quando tudo ficou igual ao pacote.
    /// </summary>
    public static IReadOnlyList<string> SyncExtensions()
    {
        var failures = new List<string>();
        Directory.CreateDirectory(ExtensionsRoot);
        foreach (var family in new[] { "chromium", "firefox" })
        {
            var source = Path.Combine(PackageRoot, "extensions", family);
            if (!File.Exists(Path.Combine(source, "manifest.json"))) continue;
            var target = FolderFor(family);
            try
            {
                Directory.CreateDirectory(target);
                var wanted = Directory.GetFiles(source).ToDictionary(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
                // O manifest.json vai por último e só se os outros arquivos entraram: a versão nova nunca aparece
                // com parte dos arquivos antiga (a extensão se recarregaria misturada).
                var familyFailed = false;
                foreach (var (name, file) in wanted.OrderBy(w => w.Key.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)))
                {
                    var isManifest = name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase);
                    if (isManifest && familyFailed) { failures.Add($"{family}/manifest.json: aguardando os outros arquivos"); continue; }
                    try { Place(file, Path.Combine(target, name)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { familyFailed = true; failures.Add($"{family}/{name}: {ex.Message}"); }
                }
                foreach (var extra in Directory.GetFiles(target).Where(f => !wanted.ContainsKey(Path.GetFileName(f))))
                {
                    try { File.Delete(extra); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures.Add($"{family}: {ex.Message}"); }
        }
        var xpi = Path.Combine(PackageRoot, "extensions", "rbdm-firefox.xpi");
        if (File.Exists(xpi))
        {
            try { Place(xpi, SignedFirefox); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures.Add($"firefox.xpi: {ex.Message}"); }
        }
        // XPIs de versões anteriores: apaga quando o Firefox já os soltou; os presos ficam para a próxima vez.
        foreach (var old in Directory.GetFiles(ExtensionsRoot, "rbdm-firefox*.xpi"))
        {
            if (old.Equals(SignedFirefox, StringComparison.OrdinalIgnoreCase) && File.Exists(xpi)) continue;
            try { File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        try
        {
            File.WriteAllLines(Path.Combine(ExtensionsRoot, "sincronizacao.log"),
                [$"{DateTime.Now:O} RBDM {PackageVersionOrZero("chromium")}", .. failures.DefaultIfEmpty("OK")]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return failures;
    }

    /// <summary>Grava o arquivo só se mudou, por cópia temporária e troca, tentando de novo enquanto estiver em uso.</summary>
    internal static void Place(string source, string destination)
    {
        if (File.Exists(destination) && SameContent(source, destination)) return;
        var temp = $"{destination}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(source, temp, overwrite: true);
            for (var attempt = 0; ; attempt++)
            {
                try { File.Move(temp, destination, overwrite: true); return; }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 8) { Thread.Sleep(100 * (attempt + 1)); }
            }
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool SameContent(string a, string b)
    {
        using var first = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var second = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (first.Length != second.Length) return false;
        return SHA256.HashData(first).AsSpan().SequenceEqual(SHA256.HashData(second));
    }

    /// <summary>
    /// Motivo para a extensão carregada no navegador não ser a desta versão, ou null quando está em dia.
    /// Chromium: carregada de outra pasta, ou pasta fixa com outra versão. Firefox: versão instalada diferente.
    /// </summary>
    public static string? Outdated(BrowserTarget target, string chromiumId, string geckoId)
    {
        if (target.Family == "firefox")
        {
            var installed = FirefoxVersions(target, geckoId);
            var wanted = PackageVersionOrZero("firefox");
            return installed.FirstOrDefault(v => Older(v, wanted)) is { } old ? old : null;
        }
        var fixedFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(FolderFor("chromium")));
        // Instalada pela loja do Edge: o próprio navegador a atualiza; só uma cópia antiga por pasta precisa sair.
        var fromStore = UsesStore(target) && ChromiumInstalled(target, EdgeStoreId!);
        var paths = ChromiumPaths(target, chromiumId);
        if (fromStore) return paths.Count > 0 ? "folder" : null;
        if (paths.Any(p => !Path.TrimEndingDirectorySeparator(p).Equals(fixedFolder, StringComparison.OrdinalIgnoreCase)))
            return "folder";
        var current = FixedFolderVersion("chromium");
        return current is null || Older(current, PackageVersionOrZero("chromium")) ? current ?? "?" : null;
    }

    private static bool Older(string version, string wanted) =>
        !Version.TryParse(version, out var have) || !Version.TryParse(wanted, out var want) ? version != wanted : have < want;

    /// <summary>Pastas de onde os perfis do Chromium carregam a extensão sem compactação (somente leitura).</summary>
    public static IReadOnlyList<string> ChromiumPaths(BrowserTarget target, string id)
    {
        var paths = new List<string>();
        var files = target.ProfileRoots.SelectMany(root => Profiles(root).Append(root))
            .SelectMany(p => new[] { Path.Combine(p, "Secure Preferences"), Path.Combine(p, "Preferences") });
        foreach (var file in files)
        {
            var text = ReadShared(file);
            if (text is null || !text.Contains('"' + id + '"', StringComparison.Ordinal)) continue;
            try
            {
                using var json = JsonDocument.Parse(text);
                if (json.RootElement.TryGetProperty("extensions", out var extensions) &&
                    extensions.TryGetProperty("settings", out var settings) &&
                    settings.TryGetProperty(id, out var entry) &&
                    entry.TryGetProperty("path", out var path) && path.GetString() is { } folder && Path.IsPathFullyQualified(folder))
                    paths.Add(folder);
            }
            catch (JsonException) { }
        }
        return paths;
    }

    /// <summary>Versões permanentes da extensão instaladas nos perfis do Firefox.</summary>
    public static IReadOnlyList<string> FirefoxVersions(BrowserTarget target, string geckoId)
    {
        var versions = new List<string>();
        foreach (var profile in target.ProfileRoots.SelectMany(Profiles))
        {
            var text = ReadShared(Path.Combine(profile, "extensions.json"));
            if (text is null) continue;
            try
            {
                using var json = JsonDocument.Parse(text);
                if (!json.RootElement.TryGetProperty("addons", out var addons)) continue;
                foreach (var addon in addons.EnumerateArray())
                    if (addon.TryGetProperty("id", out var id) && id.GetString() == geckoId &&
                        !(addon.TryGetProperty("location", out var location) && location.GetString() == "app-temporary") &&
                        addon.TryGetProperty("version", out var version) && version.GetString() is { } value)
                        versions.Add(value);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        }
        return versions;
    }

    public static string ChromiumId()
    {
        using var manifest = ReadManifest("chromium");
        var key = Convert.FromBase64String(manifest.RootElement.GetProperty("key").GetString()!);
        var hash = Convert.ToHexString(SHA256.HashData(key))[..32];
        return new string(hash.Select(c => (char)('a' + Convert.ToInt32(c.ToString(), 16))).ToArray());
    }

    public static string GeckoId()
    {
        using var manifest = ReadManifest("firefox");
        return manifest.RootElement.GetProperty("browser_specific_settings").GetProperty("gecko").GetProperty("id").GetString()!;
    }

    public static JsonDocument ReadManifest(string family) => JsonDocument.Parse(
        File.ReadAllText(Path.Combine(PackageRoot, "extensions", family, "manifest.json")));

    public static IReadOnlyList<BrowserTarget> Detect()
    {
        var found = new List<BrowserTarget>();
        void Add(string name, string? exe, string page, string family, params string[] profiles)
        {
            if (exe != null && File.Exists(exe)) found.Add(new BrowserTarget(name, exe, page, family, profiles));
        }
        Add("Google Chrome", AppPath("chrome.exe"), "chrome://extensions/", "chromium",
            Path.Combine(Local, @"Google\Chrome\User Data"));
        Add("Microsoft Edge", AppPath("msedge.exe"), "edge://extensions/", "chromium",
            Path.Combine(Local, @"Microsoft\Edge\User Data"));
        Add("Brave", AppPath("brave.exe"), "brave://extensions/", "chromium",
            Path.Combine(Local, @"BraveSoftware\Brave-Browser\User Data"));
        Add("Opera", AppPath("opera.exe") ?? FirstExisting(Path.Combine(Local, @"Programs\Opera\opera.exe"),
                Path.Combine(Local, @"Programs\Opera\launcher.exe")), "opera://extensions/", "chromium",
            Path.Combine(Roaming, @"Opera Software\Opera Stable"));
        Add("Mozilla Firefox", AppPath("firefox.exe"), "about:debugging#/runtime/this-firefox", "firefox",
            Path.Combine(Roaming, @"Mozilla\Firefox\Profiles"));
        return found;
    }

    private static string? FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists);

    private static string? AppPath(string exe)
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exe}");
                if (key?.GetValue("") is string path && File.Exists(path.Trim('"'))) return path.Trim('"');
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        }
        return null;
    }

    /// <summary>Procura o ID da extensão nos perfis do navegador (somente leitura).</summary>
    public static bool IsInstalled(BrowserTarget target, string chromiumId, string geckoId) =>
        target.Family == "firefox" ? FirefoxState(target, geckoId) == "permanent"
            : ChromiumInstalled(target, chromiumId) || (UsesStore(target) && ChromiumInstalled(target, EdgeStoreId!))
                || (target.Name == "Google Chrome" && ChromeStoreId != null && ChromiumInstalled(target, ChromeStoreId));

    /// <summary>"permanent", "temporary" ou null, lido do extensions.json dos perfis do Firefox.</summary>
    public static string? FirefoxState(BrowserTarget target, string geckoId)
    {
        string? found = null;
        foreach (var file in target.ProfileRoots.SelectMany(root => Profiles(root).Select(p => Path.Combine(p, "extensions.json"))))
        {
            try
            {
                if (!File.Exists(file)) continue;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var json = JsonDocument.Parse(stream);
                if (!json.RootElement.TryGetProperty("addons", out var addons)) continue;
                foreach (var addon in addons.EnumerateArray())
                {
                    if (!addon.TryGetProperty("id", out var id) || id.GetString() != geckoId) continue;
                    if (addon.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.False) continue;
                    var temporary = addon.TryGetProperty("location", out var location) && location.GetString() == "app-temporary";
                    if (!temporary) return "permanent";
                    found = "temporary";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        }
        return found;
    }

    /// <summary>Firefox em "Nunca memorizar histórico" (toda janela é privativa) usa preferências deste tipo.</summary>
    public static bool FirefoxAlwaysPrivate(BrowserTarget target) =>
        target.Family == "firefox" && target.ProfileRoots.SelectMany(Profiles).Any(profile =>
            ReadShared(Path.Combine(profile, "prefs.js"))?.Contains("\"browser.privatebrowsing.autostart\", true", StringComparison.Ordinal) == true);

    /// <summary>
    /// Verdadeiro quando o Firefox está sempre em modo privativo e o usuário ainda não permitiu a extensão
    /// em janelas privativas (permissão interna gravada pelo próprio Firefox; o RBDM só lê).
    /// </summary>
    public static bool FirefoxPrivateBlocked(BrowserTarget target, string geckoId)
    {
        foreach (var profile in target.ProfileRoots.SelectMany(Profiles))
        {
            if (ReadShared(Path.Combine(profile, "prefs.js"))?.Contains("\"browser.privatebrowsing.autostart\", true", StringComparison.Ordinal) != true)
                continue;
            var granted = ReadShared(Path.Combine(profile, "extension-preferences.json"));
            if (granted is null) return true;
            try
            {
                using var json = JsonDocument.Parse(granted);
                if (!json.RootElement.TryGetProperty(geckoId, out var entry) ||
                    !entry.TryGetProperty("permissions", out var permissions) ||
                    !permissions.EnumerateArray().Any(p => p.GetString() == "internal:privateBrowsingAllowed"))
                    return true;
            }
            catch (JsonException) { return true; }
        }
        return false;
    }

    /// <summary>Abre o gerenciador de complementos do Firefox (o endereço também vai para a área de transferência).</summary>
    public static void OpenFirefoxAddons(BrowserTarget target)
    {
        CopyText("about:addons");
        var start = new ProcessStartInfo(target.Executable) { UseShellExecute = false };
        start.ArgumentList.Add("about:addons");
        Process.Start(start)?.Dispose();
    }

    /// <summary>
    /// Copia o texto como conveniência. Outro programa pode estar segurando a área de transferência
    /// (erro OpenClipboard 0x800401D0); nesse caso tenta por um instante e segue sem copiar.
    /// </summary>
    private static void CopyText(string text)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try { System.Windows.Clipboard.SetDataObject(text, true); return; }
            catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(60); }
        }
    }

    private static string? ReadShared(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool ChromiumInstalled(BrowserTarget target, string id)
    {
        var files = target.ProfileRoots.SelectMany(root => Profiles(root).Append(root))
            .SelectMany(p => new[] { Path.Combine(p, "Secure Preferences"), Path.Combine(p, "Preferences") });
        foreach (var file in files)
        {
            try
            {
                if (!File.Exists(file)) continue;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                if (reader.ReadToEnd().Contains('"' + id + '"', StringComparison.Ordinal)) return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return false;
    }

    private static IEnumerable<string> Profiles(string root)
    {
        if (!Directory.Exists(root)) return [];
        try { return Directory.GetDirectories(root); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Abre no navegador uma página local com o passo a passo e botões de copiar. O Chromium ignora
    /// endereços internos (chrome://extensions) recebidos pela linha de comando, então o endereço vai
    /// copiado para o usuário colar na barra.
    /// </summary>
    public static void Open(BrowserTarget target, bool replaceOld = false)
    {
        Directory.CreateDirectory(ExtensionsRoot);
        if (target.Family == "firefox" && HasSignedFirefox)
        {
            // O Firefox abre a confirmação nativa "Adicionar RB Download Manager?" para o XPI assinado.
            var install = new ProcessStartInfo(target.Executable) { UseShellExecute = false };
            install.ArgumentList.Add(new Uri(SignedFirefox).AbsoluteUri);
            Process.Start(install)?.Dispose();
            return;
        }
        if (UsesStore(target))
        {
            // Pela loja: o Edge mostra Obter, sem modo do desenvolvedor, e passa a atualizar a extensão sozinho.
            var store = new ProcessStartInfo(target.Executable) { UseShellExecute = false };
            store.ArgumentList.Add(EdgeStorePage);
            Process.Start(store)?.Dispose();
            if (replaceOld) CopyText(target.ExtensionsPage);
            return;
        }
        var slug = new string(target.Name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        var page = Path.Combine(ExtensionsRoot, $"instalar-{slug}.html");
        File.WriteAllText(page, GuidePage(target, replaceOld), System.Text.Encoding.UTF8);
        CopyText(target.ExtensionsPage);
        var uri = new Uri(page).AbsoluteUri;
        var start = new ProcessStartInfo(target.Executable) { UseShellExecute = false };
        if (target.Family == "firefox") start.ArgumentList.Add("-new-tab");
        start.ArgumentList.Add(uri);
        Process.Start(start)?.Dispose();
    }

    public static string GuidePage(BrowserTarget target, bool replaceOld = false)
    {
        static string H(string text) => System.Net.WebUtility.HtmlEncode(text);
        string Copy(string value) =>
            $"<div class=\"copy\"><code>{H(value)}</code><button data-copy=\"{H(value)}\">{H(Ui.T("Copiar"))}</button></div>";
        var firefox = target.Family == "firefox";
        var steps = firefox
            ? new[]
            {
                Ui.T("Clique na barra de endereço, cole (Ctrl+V) e pressione Enter. O endereço já está copiado:") + Copy(target.ExtensionsPage),
                Ui.T("Clique em Carregar extensão temporária, cole o caminho abaixo no nome do arquivo e pressione Enter:") + Copy(PathToPaste(target)),
                H(Ui.T("No Firefox comum, a extensão temporária sai ao fechar o navegador. Repita estes passos depois de reiniciar."))
            }
            : new[]
            {
                Ui.T("Clique na barra de endereço, cole (Ctrl+V) e pressione Enter. O endereço já está copiado:") + Copy(target.ExtensionsPage),
                replaceOld
                    ? H(Ui.T("No cartão RB Download Manager, clique em Remover: ele foi carregado de uma pasta antiga e não recebe atualizações."))
                    : H(Ui.T("Ative o Modo do desenvolvedor (só na primeira vez).")),
                Ui.T("Clique em Carregar sem compactação, cole o caminho abaixo no campo Pasta, pressione Enter e depois Selecionar pasta:") + Copy(PathToPaste(target)),
                H(Ui.T("Pronto. O RBDM percebe a instalação sozinho e a extensão passa a se atualizar junto com o aplicativo."))
            };
        var items = string.Concat(steps.Select(step => $"<li>{step}</li>"));
        return $$"""
            <!DOCTYPE html>
            <html lang="pt-BR"><head><meta charset="utf-8"><title>{{H(Ui.T("Instalar extensão do RBDM"))}}</title>
            <style>
            body{font:15px/1.6 "Segoe UI",system-ui,sans-serif;color:#15283A;background:#F6F8FA;margin:0;padding:40px 16px}
            main{max-width:640px;margin:auto;background:#fff;border:1px solid #E5EBEF;border-radius:10px;padding:28px 32px}
            h1{font-size:22px;margin:0 0 4px}p{color:#536578;margin:0 0 20px}
            ol{padding-left:22px;margin:0}li{margin:0 0 18px}
            .copy{display:flex;gap:8px;margin-top:6px}
            code{flex:1;padding:8px 10px;background:#F6F8FA;border:1px solid #E5EBEF;border-radius:6px;word-break:break-all;font:13px Consolas,monospace}
            button{flex:none;border:0;border-radius:6px;background:#006D59;color:#fff;padding:8px 14px;font:inherit;cursor:pointer}
            button.done{background:#DCF4EC;color:#006D59}
            </style></head>
            <body><main>
            <h1>{{H(string.Format(Ui.T("Instalar o RBDM no {0}"), target.Name))}}</h1>
            <p>{{H(Ui.T("Leva menos de um minuto e só é preciso fazer uma vez."))}}</p>
            <ol>{{items}}</ol>
            </main>
            <script>
            for (const b of document.querySelectorAll("button[data-copy]")) b.addEventListener("click", async () => {
              const v = b.dataset.copy;
              try { await navigator.clipboard.writeText(v); } catch {
                const t = document.createElement("textarea"); t.value = v; document.body.append(t); t.select();
                document.execCommand("copy"); t.remove(); }
              b.textContent = "{{H(Ui.T("Copiado"))}}"; b.classList.add("done");
            });
            </script></body></html>
            """;
    }
}
