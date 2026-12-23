using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using Rbdm.Core;

namespace Rbdm.Desktop;

/// <summary>Navegador encontrado no Windows e o que o RBDM precisa para instalar a extensão nele.</summary>
internal sealed record BrowserTarget(string Name, string Executable, string ExtensionsPage, string Family,
    string[] ProfileRoots)
{
    /// <summary>Nome usado no canal com a extensão (BrowserLink).</summary>
    public string Client => Name switch
        { "Microsoft Edge" => "edge", "Brave" => "brave", "Opera" => "opera", "Mozilla Firefox" => "firefox", _ => "chrome" };

    /// <summary>Como o navegador chama as janelas anônimas e a opção que libera a extensão nelas.</summary>
    public string PrivateWindows => Client switch { "edge" => "Janelas InPrivate", "chrome" => "Janelas anônimas", _ => "Janelas privativas" };
    public string PrivateOption => Client switch
        { "edge" => "Permitir no modo InPrivate", "chrome" => "Permitir na navegação anônima", _ => "a permissão para janelas privativas" };

    /// <summary>Argumentos fixos ao abrir o navegador (usado nos testes, com perfil temporário).</summary>
    public string[] Launch { get; init; } = [];
}

internal enum ExtensionState
{
    Missing, Temporary, PrivateBlocked, DeveloperModeOff, Disabled, OtherFolder, Outdated, Unconfirmed, Ready
}

/// <summary>
/// Situação da extensão num navegador. Profiles: pastas de perfil em que ela está ("" quando não se sabe).
/// Private: liberada em janelas anônimas em todos eles (null quando não se sabe).
/// </summary>
internal sealed record ExtensionStatus(ExtensionState State, string? Version = null, string[]? Profiles = null, bool Store = false,
    bool? Private = null)
{
    public bool Installed => State is not (ExtensionState.Missing or ExtensionState.Temporary);
    /// <summary>A página de controle responde: dá para atualizar e remover sem o usuário mexer no navegador.</summary>
    public bool Controllable => !Store && State is ExtensionState.Outdated or ExtensionState.Unconfirmed or ExtensionState.Ready;
}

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

    public static string ExtensionsRoot { get; } = Path.Combine(Path.GetDirectoryName(BrowserLink.Folder)!, "extensao");

    public static string FolderFor(string family) => Path.Combine(ExtensionsRoot, family);

    /// <summary>ID que a extensão teve na loja do Edge: só para reconhecer instalações antigas e trocá-las.</summary>
    public static string? EdgeStoreId { get; } = StoreId("EdgeStoreId");

    /// <summary>ID que a extensão teve na Chrome Web Store, para o mesmo fim.</summary>
    public static string? ChromeStoreId { get; } = StoreId("ChromeStoreId");

    private static string? StoreId(string name) => typeof(BrowserSetup).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == name)?.Value is { Length: 32 } id && id.All(c => c is >= 'a' and <= 'p') ? id : null;

    /// <summary>Extensões que a ponte aceita: a da pasta fixa e as das lojas, que dão a cada uma um ID próprio.</summary>
    public static string[] AllowedOrigins() => new[] { ChromiumId(), EdgeStoreId, ChromeStoreId }
        .OfType<string>().Select(id => $"chrome-extension://{id}/").ToArray();

    /// <summary>
    /// Extensão do Firefox assinada pela Mozilla, quando o pacote a trouxer: instala com um clique e permanece.
    /// O nome leva a versão porque o Firefox mantém aberto o XPI que instalou: um arquivo novo nunca
    /// precisa sobrescrever o anterior.
    /// </summary>
    public static string SignedFirefox => Path.Combine(ExtensionsRoot, $"rbdm-firefox-{SignedVersion()}.xpi");

    /// <summary>Versão do XPI assinado que veio no pacote. Um pacote local pode não trazer um novo, e aí não há o que atualizar.</summary>
    private static string SignedVersion()
    {
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(Path.Combine(PackageRoot, "extensions", "rbdm-firefox.xpi"));
            using var stream = (zip.GetEntry("manifest.json") ?? throw new InvalidDataException()).Open();
            using var manifest = JsonDocument.Parse(stream);
            return manifest.RootElement.GetProperty("version").GetString() ?? "0.0.0";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException) { return "0.0.0"; }
    }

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
    /// Situação real da extensão no navegador: junta o perfil gravado em disco com o último contato dela com a ponte.
    /// </summary>
    public static ExtensionStatus Inspect(BrowserTarget target, string chromiumId, string geckoId)
    {
        if (target.Family == "firefox")
        {
            var state = FirefoxState(target, geckoId);
            if (state != "permanent") return new(state == "temporary" ? ExtensionState.Temporary : ExtensionState.Missing);
            var versions = FirefoxVersions(target, geckoId);
            var wantedXpi = SignedVersion();
            if (versions.FirstOrDefault(v => Older(v, wantedXpi)) is { } oldXpi) return new(ExtensionState.Outdated, oldXpi);
            return new(FirefoxPrivateBlocked(target, geckoId) ? ExtensionState.PrivateBlocked : ExtensionState.Ready, versions.FirstOrDefault(),
                Private: FirefoxPrivateAllowed(target, geckoId));
        }

        var storeId = target.Client switch { "edge" => EdgeStoreId, "chrome" => ChromeStoreId, _ => null };
        var contact = BrowserLink.Contact(target.Client);
        var own = new List<(string Profile, ExtensionEntry Entry)>();
        var store = new List<(string Profile, ExtensionEntry Entry)>();
        var saved = DateTimeOffset.MinValue;
        foreach (var root in target.ProfileRoots)
        foreach (var profile in Profiles(root).Append(root))
        foreach (var name in new[] { "Secure Preferences", "Preferences" })
        {
            var (time, entries) = ReadProfile(Path.Combine(profile, name), [chromiumId, storeId]);
            if (time > saved && name == "Secure Preferences") saved = time;
            var folder = profile == root ? "" : Path.GetFileName(profile);
            if (entries.TryGetValue(chromiumId, out var mine) && own.All(o => o.Profile != folder)) own.Add((folder, mine));
            if (storeId is not null && entries.TryGetValue(storeId, out var sold) && store.All(o => o.Profile != folder)) store.Add((folder, sold));
        }
        var fromStore = contact is not null && contact.Id == storeId;
        if (!BrowserLink.IsPresent(own.Count > 0, saved, fromStore ? null : contact)) own.Clear();
        else if (own.Count == 0) own.Add(("", new(null, false, false)));

        // A cópia da loja não recebe mais versões: precisa sair, mesmo se a da pasta também estiver instalada.
        if (store.Any(s => !s.Entry.Disabled))
            return new(ExtensionState.OtherFolder, fromStore ? contact!.Version : null, store.Select(s => s.Profile).ToArray(), Store: true);
        if (own.Count == 0) return new(ExtensionState.Missing);
        var profiles = own.Select(o => o.Profile).ToArray();
        var fixedFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(FolderFor("chromium")));
        if (own.Any(o => o.Entry.Folder is { } folder && Path.IsPathFullyQualified(folder) &&
                !Path.TrimEndingDirectorySeparator(folder).Equals(fixedFolder, StringComparison.OrdinalIgnoreCase)))
            return new(ExtensionState.OtherFolder, contact?.Version, profiles);
        if (own.Any(o => o.Entry.DeveloperModeOff)) return new(ExtensionState.DeveloperModeOff, null, profiles);
        if (own.All(o => o.Entry.Disabled)) return new(ExtensionState.Disabled, null, profiles);
        if (contact is null || contact.Left || fromStore) return new(ExtensionState.Unconfirmed, null, profiles);
        return new(contact.Version != PackageVersionOrZero("chromium") ? ExtensionState.Outdated : ExtensionState.Ready, contact.Version, profiles,
            Private: own.Any(o => o.Entry.Private == false) ? false : own.All(o => o.Entry.Private == true) ? true : null);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,
        (DateTime Time, long Length, Dictionary<string, ExtensionEntry> Entries)> ProfileCache = new();

    /// <summary>Lê só o que interessa do perfil, e de novo apenas quando o arquivo muda (são vários MB).</summary>
    private static (DateTimeOffset Time, Dictionary<string, ExtensionEntry> Entries) ReadProfile(string file, string?[] ids)
    {
        var info = new FileInfo(file);
        if (!info.Exists) return (DateTimeOffset.MinValue, []);
        var (time, length) = (info.LastWriteTimeUtc, info.Length);
        if (ProfileCache.TryGetValue(file, out var known) && known.Time == time && known.Length == length) return (time, known.Entries);
        var entries = new Dictionary<string, ExtensionEntry>();
        var text = ReadShared(file);
        if (text is null) return known.Entries is null ? (DateTimeOffset.MinValue, entries) : (known.Time, known.Entries);
        if (ids.Any(id => id is not null && text.Contains('"' + id + '"', StringComparison.Ordinal)))
        {
            try
            {
                using var json = JsonDocument.Parse(text);
                foreach (var id in ids.OfType<string>())
                    if (BrowserLink.ReadEntry(json.RootElement, id) is { } entry) entries[id] = entry;
            }
            catch (JsonException)
            {
                // Lido no meio de uma gravação: vale o anterior até a próxima leitura.
                return known.Entries is null ? (DateTimeOffset.MinValue, entries) : (known.Time, known.Entries);
            }
        }
        ProfileCache[file] = (time, length, entries);
        return (time, entries);
    }

    /// <summary>
    /// Abre a página de controle da extensão em cada perfil que a tem. Ela confere a versão, recarrega a extensão
    /// da pasta fixa ou, se houver pedido, a remove.
    /// </summary>
    public static void OpenControl(BrowserTarget target, string[]? profiles)
    {
        foreach (var profile in profiles is { Length: > 0 } ? profiles : [""])
        {
            var start = new ProcessStartInfo(target.Executable) { UseShellExecute = false };
            foreach (var argument in target.Launch) start.ArgumentList.Add(argument);
            if (profile.Length > 0) start.ArgumentList.Add("--profile-directory=" + profile);
            start.ArgumentList.Add($"chrome-extension://{ChromiumId()}/controle.html");
            Process.Start(start)?.Dispose();
        }
    }

    private static bool Older(string version, string wanted) =>
        !Version.TryParse(version, out var have) || !Version.TryParse(wanted, out var want) ? version != wanted : have < want;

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
            if (!PrivateGranted(profile, geckoId)) return true;
        }
        return false;
    }

    /// <summary>A extensão está liberada em janelas privativas em todos os perfis do Firefox que a têm.</summary>
    private static bool FirefoxPrivateAllowed(BrowserTarget target, string geckoId) => target.ProfileRoots.SelectMany(Profiles)
        .Where(profile => ReadShared(Path.Combine(profile, "extensions.json"))?.Contains('"' + geckoId + '"', StringComparison.Ordinal) == true)
        .All(profile => PrivateGranted(profile, geckoId));

    private static bool PrivateGranted(string profile, string geckoId)
    {
        if (ReadShared(Path.Combine(profile, "extension-preferences.json")) is not { } granted) return false;
        try
        {
            using var json = JsonDocument.Parse(granted);
            return json.RootElement.TryGetProperty(geckoId, out var entry) && entry.TryGetProperty("permissions", out var permissions) &&
                permissions.EnumerateArray().Any(p => p.GetString() == "internal:privateBrowsingAllowed");
        }
        catch (JsonException) { return false; }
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

    private static IEnumerable<string> Profiles(string root)
    {
        if (!Directory.Exists(root)) return [];
        try { return Directory.GetDirectories(root); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>O que o passo a passo ensina: instalar, trocar a pasta antiga, reativar ou remover.</summary>
    public enum Guide { Install, Replace, DeveloperMode, Enable, Remove }

    /// <summary>
    /// Abre no navegador uma página local com o passo a passo e botões de copiar. O Chromium ignora
    /// endereços internos (chrome://extensions) recebidos pela linha de comando, então o endereço vai
    /// copiado para o usuário colar na barra.
    /// </summary>
    public static void Open(BrowserTarget target, Guide guide = Guide.Install)
    {
        Directory.CreateDirectory(ExtensionsRoot);
        if (target.Family == "firefox" && HasSignedFirefox && guide == Guide.Install)
        {
            // O Firefox abre a confirmação nativa "Adicionar RB Download Manager?" para o XPI assinado.
            var install = new ProcessStartInfo(target.Executable) { UseShellExecute = false };
            install.ArgumentList.Add(new Uri(SignedFirefox).AbsoluteUri);
            Process.Start(install)?.Dispose();
            return;
        }
        var slug = new string(target.Name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        var page = Path.Combine(ExtensionsRoot, $"instalar-{slug}.html");
        File.WriteAllText(page, GuidePage(target, guide), System.Text.Encoding.UTF8);
        CopyText(target.ExtensionsPage);
        var uri = new Uri(page).AbsoluteUri;
        var start = new ProcessStartInfo(target.Executable) { UseShellExecute = false };
        foreach (var argument in target.Launch) start.ArgumentList.Add(argument);
        if (target.Family == "firefox") start.ArgumentList.Add("-new-tab");
        start.ArgumentList.Add(uri);
        Process.Start(start)?.Dispose();
    }

    public static string GuidePage(BrowserTarget target, Guide guide = Guide.Install)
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
            : guide switch
            {
                Guide.DeveloperMode => new[]
                {
                    Ui.T("Clique na barra de endereço, cole (Ctrl+V) e pressione Enter. O endereço já está copiado:") + Copy(target.ExtensionsPage),
                    H(Ui.T("Ligue o Modo do desenvolvedor e deixe ligado: sem ele o navegador desativa a extensão.")),
                    H(Ui.T("No cartão RB Download Manager, ligue a chave se ela estiver desligada."))
                },
                Guide.Enable => new[]
                {
                    Ui.T("Clique na barra de endereço, cole (Ctrl+V) e pressione Enter. O endereço já está copiado:") + Copy(target.ExtensionsPage),
                    H(Ui.T("No cartão RB Download Manager, ligue a chave se ela estiver desligada."))
                },
                Guide.Remove => new[]
                {
                    Ui.T("Clique na barra de endereço, cole (Ctrl+V) e pressione Enter. O endereço já está copiado:") + Copy(target.ExtensionsPage),
                    H(Ui.T("No cartão RB Download Manager, clique em Remover e confirme."))
                },
                _ => new[]
                {
                    Ui.T("Clique na barra de endereço, cole (Ctrl+V) e pressione Enter. O endereço já está copiado:") + Copy(target.ExtensionsPage),
                    guide == Guide.Replace
                        ? H(Ui.T("No cartão RB Download Manager, clique em Remover: é uma cópia antiga, que não recebe atualizações."))
                        : H(Ui.T("Ligue o Modo do desenvolvedor e deixe ligado: sem ele o navegador desativa a extensão.")),
                    Ui.T("Clique em Carregar sem compactação, cole o caminho abaixo no campo Pasta, pressione Enter e depois Selecionar pasta:") + Copy(PathToPaste(target)),
                    H(Ui.T("Opcional: para usar o RBDM em janelas anônimas, clique em Detalhes no cartão RB Download Manager e ligue a permissão para modo anônimo.")),
                    H(Ui.T("Pronto. O RBDM percebe a instalação sozinho e a extensão passa a se atualizar junto com o aplicativo."))
                }
            };
        var heading = string.Format(Ui.T(guide switch
        {
            Guide.DeveloperMode or Guide.Enable => "Reativar o RBDM no {0}", Guide.Remove => "Remover o RBDM do {0}", _ => "Instalar o RBDM no {0}"
        }), target.Name);
        var items = string.Concat(steps.Select(step => $"<li>{step}</li>"));
        return $$"""
            <!DOCTYPE html>
            <html lang="pt-BR"><head><meta charset="utf-8"><title>{{H(heading)}}</title>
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
            <h1>{{H(heading)}}</h1>
            <p>{{H(Ui.T("Leva menos de um minuto."))}}</p>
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
