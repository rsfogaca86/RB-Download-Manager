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

    /// <summary>Extensão do Firefox assinada pela Mozilla, quando o pacote a trouxer: instala com um clique e permanece.</summary>
    public static string SignedFirefox => Path.Combine(ExtensionsRoot, "rbdm-firefox.xpi");

    public static bool HasSignedFirefox => File.Exists(SignedFirefox);

    /// <summary>Caminho que o usuário cola no navegador: a pasta no Chromium, o manifest.json no Firefox.</summary>
    public static string PathToPaste(BrowserTarget target) => target.Family == "firefox"
        ? Path.Combine(FolderFor("firefox"), "manifest.json") : FolderFor("chromium");

    /// <summary>Copia as extensões do pacote para a pasta fixa quando o conteúdo mudou.</summary>
    public static void SyncExtensions()
    {
        var xpi = Path.Combine(PackageRoot, "extensions", "rbdm-firefox.xpi");
        Directory.CreateDirectory(ExtensionsRoot);
        if (File.Exists(xpi))
        {
            if (!File.Exists(SignedFirefox) || !File.ReadAllBytes(SignedFirefox).AsSpan().SequenceEqual(File.ReadAllBytes(xpi)))
                File.Copy(xpi, SignedFirefox, overwrite: true);
        }
        else if (File.Exists(SignedFirefox)) File.Delete(SignedFirefox);
        foreach (var family in new[] { "chromium", "firefox" })
        {
            var source = Path.Combine(PackageRoot, "extensions", family);
            if (!File.Exists(Path.Combine(source, "manifest.json"))) continue;
            var target = FolderFor(family);
            Directory.CreateDirectory(target);
            var wanted = Directory.GetFiles(source).ToDictionary(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
            foreach (var (name, file) in wanted)
            {
                var destination = Path.Combine(target, name);
                if (!File.Exists(destination) || !File.ReadAllBytes(destination).AsSpan().SequenceEqual(File.ReadAllBytes(file)))
                    File.Copy(file, destination, overwrite: true);
            }
            foreach (var extra in Directory.GetFiles(target))
                if (!wanted.ContainsKey(Path.GetFileName(extra))) File.Delete(extra);
        }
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
        target.Family == "firefox" ? FirefoxState(target, geckoId) == "permanent" : ChromiumInstalled(target, chromiumId);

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
    public static void Open(BrowserTarget target)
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
        var slug = new string(target.Name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        var page = Path.Combine(ExtensionsRoot, $"instalar-{slug}.html");
        File.WriteAllText(page, GuidePage(target), System.Text.Encoding.UTF8);
        CopyText(target.ExtensionsPage);
        var uri = new Uri(page).AbsoluteUri;
        var start = new ProcessStartInfo(target.Executable) { UseShellExecute = false };
        if (target.Family == "firefox") start.ArgumentList.Add("-new-tab");
        start.ArgumentList.Add(uri);
        Process.Start(start)?.Dispose();
    }

    public static string GuidePage(BrowserTarget target)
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
                H(Ui.T("Ative o Modo do desenvolvedor (só na primeira vez).")),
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
