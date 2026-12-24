using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Rbdm.Core;

if (args is ["--torrent", .. var torrentArgs])
{
    if (torrentArgs is [var publicLink, .. var way]) await TorrentChecks.PublicAsync(publicLink, way is ["--so-utp"]);
    else await TorrentChecks.RunAsync();
    return;
}
// Partes independentes, para rodar ao mesmo tempo: --torrent, --videos e --resto. Sem argumento, roda tudo.
if (args is ["--videos"])
{
    StreamChecks.Offline();
    await StreamChecks.LocalAsync();
    return;
}
var everything = args is not ["--resto"];
if (args is ["--par", var pictureUrl, var soundUrl])
{
    await StreamChecks.PairAsync(pictureUrl, soundUrl);
    return;
}
if (args is ["--url", var link, ..])
{
    if (args.Contains("--protegido")) StreamChecks.Guard();
    await StreamChecks.PublicAsync(link, args.Length > 2 ? int.Parse(args[2]) : 16384);
    return;
}
{
    Version now = new(0, 5, 17);
    const string mine = @"C:\Apps\RBDM\app\x64\RBDM.exe", old = @"C:\dist\RBDM-0.5.0\app\x64\RBDM.exe";
    bool Stale(string? command, Version? other) => StartupEntry.IsStale(command, mine, now, _ => other);
    Check(Stale($"\"{old}\" --startup", new(0, 5, 0)) && Stale($"\"{old}\" --startup", null), "cópia antiga ou ausente trocada");
    Check(!Stale($"\"{old}\" --startup", now) && !Stale($"\"{old}\" --startup", new(0, 6, 0)) &&
          !Stale($"\"{mine.ToLowerInvariant()}\" --startup", now) && !Stale(null, null) && !Stale("\"C:\\outro.exe\" --startup", null),
        "opção desligada, cópia atual e outros programas preservados");
    Console.WriteLine("Início com o Windows: cópia antiga substituída: OK.");
}
{
    // Registro real que o Chrome deixa depois de remover: o ID continua lá, vazio.
    ExtensionEntry? Entry(string json)
    {
        using var data = System.Text.Json.JsonDocument.Parse("{\"extensions\":{\"settings\":{\"abc\":" + json + "}}}");
        return BrowserLink.ReadEntry(data.RootElement, "abc");
    }
    Check(Entry("{}") is null && Entry("null") is null, "extensão removida não conta como instalada");
    Check(Entry("""{"path":"C:\\x","location":4,"disable_reasons":[]}""") is { Folder: "C:\\x", Disabled: false }, "extensão ativa");
    Check(Entry("""{"path":"C:\\x","disable_reasons":[16777216]}""") is { DeveloperModeOff: true } &&
          Entry("""{"path":"C:\\x","disable_reasons":1}""") is { Disabled: true, DeveloperModeOff: false }, "extensão desativada");
    Check(Entry("""{"path":"C:\\x","incognito":true}""") is { Private: true } && Entry("""{"path":"C:\\x"}""") is { Private: false },
        "liberação em janelas anônimas");
    var saved = DateTimeOffset.Now;
    ExtensionContact Seen(int seconds, bool left) => new("abc", "0.5.18", saved.AddSeconds(seconds), left);
    Check(BrowserLink.IsPresent(false, saved, Seen(1, false)) && !BrowserLink.IsPresent(true, saved, Seen(1, true)) &&
          !BrowserLink.IsPresent(false, saved, Seen(-1, false)) && BrowserLink.IsPresent(true, saved, null), "contato mais novo que o perfil");
    Check(BrowserLink.CallerId(["chrome-extension://" + new string('a', 32) + "/", "--parent-window=0"]) == new string('a', 32) &&
          BrowserLink.CallerId(["https://a.example/"]) is null, "origem informada pelo navegador");
    var folder = BrowserLink.Folder;
    BrowserLink.Folder = Path.Combine(Path.GetTempPath(), "rbdm-link-" + Guid.NewGuid().ToString("N"));
    try
    {
        BrowserLink.Record("chrome", "abc", "0.5.18");
        Check(BrowserLink.Contact("chrome") is { Version: "0.5.18", Left: false } && BrowserLink.Contact("edge") is null, "contato gravado");
        BrowserLink.RequestRemoval("chrome");
        Check(BrowserLink.Pending("chrome") == "remove" && BrowserLink.Pending("edge") is null, "pedido só para o navegador certo");
        BrowserLink.RequestPrivate("edge");
        Check(BrowserLink.Pending("edge") == "private" && BrowserLink.Pending("chrome") == "remove", "pedido de liberação");
        BrowserLink.ClearRequest("chrome");
        Check(BrowserLink.Pending("chrome") is null, "pedido recolhido");
        var refused = false;
        try { BrowserLink.Record("..\\x", "abc", "1.0"); } catch (ArgumentException) { refused = true; }
        Check(refused, "navegador desconhecido recusado");
    }
    finally { Directory.Delete(BrowserLink.Folder, true); BrowserLink.Folder = folder; }
    Console.WriteLine("Navegadores: extensão removida, desativada, contato e pedido: OK.");
}
StreamChecks.Offline();
if (everything) await TorrentChecks.RunAsync();
Check(YouTube.RequiresSignIn("ERROR: [youtube] abc: Sign in to confirm you’re not a bot.") &&
    YouTube.RequiresSignIn("ERROR: [youtube] abc: Sign in to confirm your age") &&
    !YouTube.RequiresSignIn("ERROR: [youtube] HTTP Error 403: Forbidden") &&
    !YouTube.RequiresSignIn("[generic] Sign in to confirm"), "distinguir pedido de login do YouTube");
Check(YouTube.Explain("WARNING: x\r\nERROR: unable to download video data: HTTP Error 403: Forbidden\r\n") ==
    "O YouTube mostrou o vídeo, mas recusou a entrega do arquivo. Motivo: unable to download video data: HTTP Error 403: Forbidden" &&
    YouTube.Explain("ERROR: HTTP Error 429: Too Many Requests").StartsWith("O YouTube limitou os pedidos") &&
    YouTube.Explain("") == "O YouTube não entregou o vídeo. Verifique a conexão e tente de novo.", "motivo real da falha do YouTube");
Check(YouTube.Explain("ERROR: failed https://rr1.googlevideo.com/videoplayback?sig=segredo now") ==
    "O YouTube não entregou o vídeo. Motivo: failed [link] now" &&
    YouTube.Explain(@"ERROR: unable to open 'C:\Users\Nome Sobrenome\AppData\Local\RBDM\sessao\a.txt'") ==
    "O YouTube não entregou o vídeo. Motivo: unable to open [arquivo]", "motivo sem links nem caminhos");
using (var pipe = new MemoryStream())
{
    await BrowserWire.WriteAsync(pipe, new BrowserReply(false, "Acesso", NeedsSignIn: true), CancellationToken.None);
    pipe.Position = 0;
    Check(await BrowserWire.ReadAsync<BrowserReply>(pipe, CancellationToken.None) is { Ok: false, NeedsSignIn: true },
        "pedido de login preservado na ponte");
}
if (everything) await StreamChecks.LocalAsync();

using (var sample = System.Text.Json.JsonDocument.Parse("""
    {"title":"Teste de áudio","formats":[
        {"format_id":"18","ext":"mp4","protocol":"https","height":360,"width":640,"vcodec":"avc1","acodec":"aac","language":"es"},
        {"format_id":"134","ext":"mp4","protocol":"https","height":360,"width":640,"vcodec":"avc1","acodec":"none","filesize":1000},
        {"format_id":"140-1","ext":"m4a","protocol":"https","vcodec":"none","acodec":"aac","language":"es","abr":320},
        {"format_id":"140-2","ext":"m4a","protocol":"https","vcodec":"none","acodec":"aac","language":"en","format_note":"English original (default)"},
        {"format_id":"140-3","ext":"m4a","protocol":"https","vcodec":"none","acodec":"aac","language":"pt","abr":192},
        {"format_id":"140-4","ext":"m4a","protocol":"https","vcodec":"none","acodec":"aac","language":"pt-BR","abr":128,"filesize":100}
    ]}
    """))
{
    var result = YouTube.ReadFormats(sample.RootElement);
    Check(result.Tracks!.Select(t => t.Language).SequenceEqual(["pt-BR", "pt", "en", "es"]), "prioridade dos idiomas");
    Check(result.Formats!.Single() is { Language: "pt-BR", Format: "134+140-4", Bytes: 1100 }, "áudio da resolução");
    Console.WriteLine("Áudio pt-BR, português, original e demais faixas: OK.");
}

using (var sample = System.Text.Json.JsonDocument.Parse("""
    {"title":"Premium","formats":[
        {"format_id":"137","ext":"mp4","protocol":"https","height":1080,"width":1920,"fps":30,"vcodec":"avc1","acodec":"none","filesize":2000,"format_note":"1080p"},
        {"format_id":"356","ext":"webm","protocol":"https","height":1080,"width":1920,"fps":30,"vcodec":"vp9","acodec":"none","filesize":5000,"format_note":"1080p Premium"},
        {"format_id":"140","ext":"m4a","protocol":"https","vcodec":"none","acodec":"aac","language":"pt","abr":128,"filesize":100},
        {"format_id":"251","ext":"webm","protocol":"https","vcodec":"none","acodec":"opus","language":"pt","abr":130,"filesize":120}
    ]}
    """))
{
    var open = YouTube.ReadFormats(sample.RootElement);
    Check(open.Account == null && open.Formats!.Single() is { Format: "137+140", Premium: false }, "sem conta, Premium fica de fora");
    var account = YouTube.ReadFormats(sample.RootElement, account: true);
    Check(account.Account == true && account.Formats!.Length == 2 && account.Formats[0] is { Format: "137+140", Premium: false } &&
        account.Formats[1] is { Format: "356+251", Ext: "webm", Premium: true, Bytes: 5120 }, "Premium ao lado da resolução comum");
    Check(YouTube.PickAuto(account.Formats!, 1080)!.Format == "137+140", "playlist mantém o formato comum");

    BrowserCookie[] cookies = [new("LOGIN_INFO", "a", ".youtube.com"), new("SAPISID", "b", ".youtube.com", Expires: 1800000000.5)];
    Check(YouTubeSession.From(null) == null && YouTubeSession.From(cookies[..1]) == null &&
        YouTubeSession.From([cookies[0] with { Domain = ".google.com" }, cookies[1]]) == null &&
        YouTubeSession.From([cookies[0] with { Domain = "evilyoutube.com" }, cookies[1]]) == null &&
        YouTubeSession.From([cookies[0] with { Value = "x\n.google.com" }, cookies[1]]) == null, "sessão só do YouTube e conectada");
    string path;
    using (var file = YouTubeSession.From([.. cookies, new("fora", "c", ".example.com")])!.Open())
    {
        path = file.Path;
        Check(File.ReadAllText(path) == "# Netscape HTTP Cookie File\n.youtube.com\tTRUE\t/\tTRUE\t0\tLOGIN_INFO\ta\n" +
            ".youtube.com\tTRUE\t/\tTRUE\t1800000000\tSAPISID\tb\n", "arquivo de cookies do yt-dlp");
    }
    Check(!File.Exists(path), "cópia temporária da sessão apagada");
    Console.WriteLine("Formatos Premium e sessão do YouTube: OK.");
}

{
    var click = new BypassClick();
    var now = DateTimeOffset.UtcNow;
    Check(!click.Take("chrome", now), "sem Alt, o RBDM assume");
    click.Note("chrome", now);
    Check(!click.Take("edge", now) && click.Take("chrome", now.AddSeconds(3)) && !click.Take("chrome", now.AddSeconds(3)),
        "Alt + clique vale para um download do mesmo navegador");
    click.Note("chrome", now);
    Check(!click.Take("chrome", now.AddSeconds(16)), "Alt + clique antigo não vale");
    Console.WriteLine("Alt + clique deixa o download no navegador: OK.");
}

using (var sample = System.Text.Json.JsonDocument.Parse("""
    {"title":"Minha playlist","entries":[
        {"id":"aaaaaaaaaaa","title":"Primeiro","duration":61.4},
        {"id":"bbbbbbbbbbb","title":"[Private video]"},
        {"id":"ccccccccccc","title":"[Deleted video]"},
        {"id":"aaaaaaaaaaa","title":"Repetido"},
        {"id":"curto","title":"ID inválido"},
        {"id":"ddddddddddd","title":"  "}
    ]}
    """))
{
    var list = YouTube.ReadPlaylist("PL123", sample.RootElement);
    Check(list.Title == "Minha playlist" && list.Entries.Length == 2, "entradas válidas da playlist");
    Check(list.Entries[0] is { Id: "aaaaaaaaaaa", Title: "Primeiro", Seconds: 61 } && list.Entries[1].Title == "ddddddddddd",
        "título e duração da playlist");
    Check(YouTube.PlaylistId("https://www.youtube.com/watch?v=aaaaaaaaaaa&list=PLx_Y-9z") == "PLx_Y-9z", "playlist no link do vídeo");
    Check(YouTube.PlaylistId("https://m.youtube.com/playlist?list=OLAK5uy_abc") == "OLAK5uy_abc", "página da playlist");
    Check(YouTube.PlaylistId("https://www.youtube.com/watch?v=aaaaaaaaaaa") == null &&
          YouTube.PlaylistId("https://evil.example/playlist?list=PL123") == null &&
          YouTube.PlaylistId("https://www.youtube.com/playlist?list=PL%2F..") == null, "links sem playlist válida");
    var auto = VideoSelection.Auto(720);
    auto.Validate();
    Check(auto.IsAuto, "seleção automática");
    VideoSelection[] formats = [
        new(2160, 3840, 30, "313+140", "webm", 9), new(1080, 1920, 30, "137+140", "mp4", 5),
        new(720, 1280, 30, "247+251", "webm", 3), new(720, 1280, 30, "136+140", "mp4", 3), new(360, 640, 30, "18", "mp4", 1)];
    Check(YouTube.PickAuto(formats, 720)!.Format == "136+140", "maior resolução até o limite, preferindo MP4");
    Check(YouTube.PickAuto(formats, 16384)!.Height == 2160, "melhor disponível");
    Check(YouTube.PickAuto(formats, 240)!.Height == 360, "nenhuma cabe: a menor");
    Check(YouTube.PickAuto([new(1920, 1080, 30, "137", "mp4", 1)], 1080)!.Height == 1920, "vídeo vertical pelo lado menor");
    Console.WriteLine("Playlist: leitura, link, seleção automática de resolução: OK.");
}

Check(DownloadQueue.InSchedule(22,22,6) && DownloadQueue.InSchedule(2,22,6) &&
    !DownloadQueue.InSchedule(6,22,6) && !DownloadQueue.InSchedule(21,22,6) &&
    DownloadQueue.InSchedule(8,8,17) && !DownloadQueue.InSchedule(17,8,17), "horários diurnos e noturnos");
{
    // Atualizador: leitura da release, comparação de versões, checksum e pacote verificado.
    Check(AppUpdates.TryParseVersion("v0.5.1", out var newer) && AppUpdates.TryParseVersion("0.5.0", out var older) &&
        AppUpdates.IsNewer(newer, older) && !AppUpdates.IsNewer(older, newer) && !AppUpdates.IsNewer(older, older) &&
        AppUpdates.TryParseVersion("v1.10.0", out var ten) && AppUpdates.IsNewer(ten, new Version(1, 9, 9)) &&
        !AppUpdates.TryParseVersion("v0.6.0-beta", out _), "comparação de versões");
    var name = "RBDM-0.5.1" + AppUpdates.PackageSuffix;
    using var release = System.Text.Json.JsonDocument.Parse($$"""
        {"tag_name":"v0.5.1","draft":false,"prerelease":false,"html_url":"https://github.com/o/r/releases/tag/v0.5.1","body":"notas",
         "assets":[{"name":"{{name}}","browser_download_url":"https://github.com/o/r/releases/download/v0.5.1/{{name}}"},
                   {"name":"{{name}}.sha256","browser_download_url":"https://github.com/o/r/releases/download/v0.5.1/{{name}}.sha256"}]}
        """);
    Check(AppUpdates.Parse(release.RootElement) is { Tag: "v0.5.1", Package.Name: var pn, Setup: null } && pn == name, "release válida");
    using var evil = System.Text.Json.JsonDocument.Parse($$"""
        {"tag_name":"v0.5.1","assets":[{"name":"{{name}}","browser_download_url":"https://evil.example/{{name}}"},
                   {"name":"{{name}}.sha256","browser_download_url":"https://evil.example/x.sha256"}]}
        """);
    Check(AppUpdates.Parse(evil.RootElement) is null, "release com host não confiável");
    using var withSetup = System.Text.Json.JsonDocument.Parse($$"""
        {"tag_name":"v0.5.1","assets":[
          {"name":"{{name}}","browser_download_url":"https://github.com/o/r/releases/download/v0.5.1/{{name}}"},
          {"name":"{{name}}.sha256","browser_download_url":"https://github.com/o/r/releases/download/v0.5.1/{{name}}.sha256"},
          {"name":"RBDM-Setup-0.5.1.exe","browser_download_url":"https://github.com/o/r/releases/download/v0.5.1/RBDM-Setup-0.5.1.exe"},
          {"name":"RBDM-Setup-0.5.1.exe.sha256","browser_download_url":"https://github.com/o/r/releases/download/v0.5.1/RBDM-Setup-0.5.1.exe.sha256"}]}
        """);
    var setupRelease = AppUpdates.Parse(withSetup.RootElement);
    Check(setupRelease?.Setup?.Name == "RBDM-Setup-0.5.1.exe", "instalador da release");
    // Release sem o ZIP portátil: vale para a cópia instalada; a portátil só abre a página da versão.
    using var onlySetup = System.Text.Json.JsonDocument.Parse($$"""
        {"tag_name":"v0.5.1","assets":[{"name":"RBDM-Setup-0.5.1.exe","digest":"sha256:{{new string('a', 64)}}",
          "browser_download_url":"https://github.com/o/r/releases/download/v0.5.1/RBDM-Setup-0.5.1.exe"}]}
        """);
    var setupOnly = AppUpdates.Parse(onlySetup.RootElement);
    Check(setupOnly is { Package: null, Setup.Checksum: not null }, "release só com o instalador");
    // ZIP de compatibilidade: só as versões antigas o leem; para esta, a release continua sendo só o instalador.
    using var compatible = System.Text.Json.JsonDocument.Parse($$"""
        {"tag_name":"v0.5.1","assets":[
          {"name":"RBDM-0.5.1-compatibilidade-win-x86-x64-autonomo.zip","digest":"sha256:{{new string('b', 64)}}",
           "browser_download_url":"https://github.com/o/r/releases/download/v0.5.1/RBDM-0.5.1-compatibilidade-win-x86-x64-autonomo.zip"},
          {"name":"RBDM-Setup-0.5.1.exe","digest":"sha256:{{new string('a', 64)}}",
           "browser_download_url":"https://github.com/o/r/releases/download/v0.5.1/RBDM-Setup-0.5.1.exe"}]}
        """);
    Check(AppUpdates.Parse(compatible.RootElement) is { Package: null, Setup.Checksum: not null }, "ZIP de compatibilidade ignorado");
    Check(AppUpdates.ReadChecksum("ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789  x.zip") ==
        "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789", "leitura do checksum");

    var work = Path.Combine(Path.GetTempPath(), "rbdm-update-check-" + Guid.NewGuid().ToString("N"));
    var package = Path.Combine(work, "instalado");
    Directory.CreateDirectory(Path.Combine(package, "app", "x64"));
    File.WriteAllText(Path.Combine(package, "RBDM.exe"), "");
    Check(AppUpdates.PackageRoot(Path.Combine(package, "app", "x64") + Path.DirectorySeparatorChar) == package &&
        AppUpdates.PackageRoot(work) is null, "raiz do pacote universal");

    using var zipStream = new MemoryStream();
    using (var zip = new System.IO.Compression.ZipArchive(zipStream, System.IO.Compression.ZipArchiveMode.Create, true))
    {
        using (var w = new StreamWriter(zip.CreateEntry("RBDM-0.5.1-win-x86-x64-autonomo/RBDM.exe").Open())) w.Write("novo");
        using (var w = new StreamWriter(zip.CreateEntry("RBDM-0.5.1-win-x86-x64-autonomo/app/x64/RBDM.exe").Open())) w.Write("novo");
    }
    var zipBytes = zipStream.ToArray();
    var good = Convert.ToHexString(SHA256.HashData(zipBytes)) + "  " + name;
    var parsed = AppUpdates.Parse(release.RootElement)!;
    foreach (var (checksum, ok) in new[] { (good, true), (new string('0', 64), false) })
    {
        using var client = new HttpClient(new StubHandler(url => url.EndsWith(".sha256") ? System.Text.Encoding.ASCII.GetBytes(checksum) : zipBytes));
        try
        {
            var staged = await AppUpdates.DownloadAsync(client, parsed, Path.Combine(work, "updates"), null, CancellationToken.None);
            Check(ok && File.ReadAllText(Path.Combine(staged, "app", "x64", "RBDM.exe")) == "novo", "pacote extraído");
        }
        catch (InvalidDataException) { Check(!ok, "SHA-256 válido rejeitado"); }
    }
    // Release nova: sem .sha256 anexado, o SHA-256 vem do campo digest calculado pelo GitHub.
    var zipHash = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
    foreach (var (digest, ok) in new[] { (zipHash, true), (new string('0', 64), false) })
    {
        using var digestRelease = System.Text.Json.JsonDocument.Parse($$"""
            {"tag_name":"v0.5.1","assets":[{"name":"{{name}}","digest":"sha256:{{digest}}",
              "browser_download_url":"https://github.com/o/r/releases/download/v0.5.1/{{name}}"}]}
            """);
        var withDigest = AppUpdates.Parse(digestRelease.RootElement);
        Check(withDigest is { Package: { ChecksumUrl: null, Checksum: not null } }, "release só com digest");
        using var client = new HttpClient(new StubHandler(url => url.EndsWith(".sha256") ? throw new InvalidOperationException() : zipBytes));
        try
        {
            var staged = await AppUpdates.DownloadAsync(client, withDigest!, Path.Combine(work, "updates"), null, CancellationToken.None);
            Check(ok && File.ReadAllText(Path.Combine(staged, "app", "x64", "RBDM.exe")) == "novo", "pacote conferido pelo digest");
        }
        catch (InvalidDataException) { Check(!ok, "digest válido rejeitado"); }
    }
    using (var noHash = System.Text.Json.JsonDocument.Parse($$"""
        {"tag_name":"v0.5.1","assets":[{"name":"{{name}}","digest":"md5:abc",
          "browser_download_url":"https://github.com/o/r/releases/download/v0.5.1/{{name}}"}]}
        """))
        Check(AppUpdates.Parse(noHash.RootElement) is null, "release sem SHA-256 recusada");
    var setupBytes = new byte[] { 0x4D, 0x5A, 1, 2, 3 };
    using (var client = new HttpClient(new StubHandler(url => url.EndsWith(".sha256")
               ? System.Text.Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(setupBytes))) : setupBytes)))
    {
        var exe = await AppUpdates.DownloadSetupAsync(client, setupRelease!, Path.Combine(work, "updates"), null, CancellationToken.None);
        Check(File.ReadAllBytes(exe).SequenceEqual(setupBytes) && exe.EndsWith("RBDM-Setup-0.5.1.exe"), "instalador baixado");
    }
    File.WriteAllText(Path.Combine(package, "unins000.exe"), "");
    Check(AppUpdates.IsInstalled(package), "detecção da instalação");
    Check(AppUpdates.CanApply(setupOnly!, package) && !AppUpdates.CanApply(setupOnly!, work) && !AppUpdates.CanApply(setupOnly!, null) &&
        AppUpdates.CanApply(parsed, work), "atualização automática sem o ZIP");
    Directory.Delete(work, true);
    Console.WriteLine("Atualizador: versões, release, instalador, SHA-256 e extração: OK.");
}
{
    // Ferramentas de vídeo: nada é instalado se o arquivo baixado não bater com o SHA-256 fixado.
    var original = VideoTools.Folder;
    VideoTools.Folder = Path.Combine(Path.GetTempPath(), "rbdm-tools-" + Guid.NewGuid().ToString("N"));
    try
    {
        Check(VideoTools.Missing().Length == VideoTools.Pinned.Length, "ferramentas ausentes detectadas");
        Check(VideoTools.Pinned.All(t => t.Url.StartsWith("https://") && t.Sha256.Length == 64), "fixação das ferramentas");
        using var client = new HttpClient(new StubHandler(_ => [1, 2, 3]));
        var rejected = false;
        try { await VideoTools.EnsureAsync(client, null, CancellationToken.None); }
        catch (IOException) { rejected = true; }
        Check(rejected && !Directory.EnumerateFiles(VideoTools.Folder, "*.exe").Any() &&
              !Directory.EnumerateFiles(VideoTools.Folder, "*.tmp").Any(), "ferramenta adulterada recusada");
        var status = VideoTools.Status();
        Check(!status.Installing && status.Error != null, "falha registrada para nova tentativa");
    }
    finally
    {
        if (Directory.Exists(VideoTools.Folder)) Directory.Delete(VideoTools.Folder, true);
        VideoTools.Folder = original;
    }
    Console.WriteLine("Ferramentas de vídeo: detecção, SHA-256 e recusa: OK.");
}
{
    // Consulta condicional: com ETag o GitHub responde 304 e o atualizador mantém o que já sabia.
    using var client = new HttpClient(new EtagHandler());
    var first = await AppUpdates.LatestConditionalAsync(client, "dono/repo", null, CancellationToken.None);
    var second = await AppUpdates.LatestConditionalAsync(client, "dono/repo", first.ETag, CancellationToken.None);
    Check(!first.NotModified && first.ETag == "\"v1\"" && second.NotModified && second.Release is null, "ETag e 304");
    Console.WriteLine("Atualizador: consulta condicional com ETag: OK.");
}
{
    var pastas = Path.Combine(Path.GetTempPath(), "rbdm-pastas-" + Guid.NewGuid().ToString("N"));
    DownloadFolders.Prepare(pastas);
    Check(DownloadFolders.Names.All(n => Directory.Exists(Path.Combine(pastas, n))), "subpastas criadas");
    foreach (var (file, folder) in new[] { ("a.pdf", "PDFs"), ("a.mp3", "Musicas"), ("a.FLAC", "Musicas"), ("a.m4a", "Musicas"),
                 ("a.docx", "Documentos"), ("a.mp4", "Videos"), ("a.zip", "Programas"), ("a.torrent", "Torrents") })
        Check(DownloadFolders.ForFile(pastas, file) == Path.Combine(pastas, folder), "pasta de " + file);
    Directory.Delete(pastas, true);
    Console.WriteLine("Subpastas Documentos, PDFs, Musicas, Videos, Programas e Torrents: OK.");
}
const int MiB = 1024 * 1024;
var bytes = new byte[12 * MiB];
new Random(12).NextBytes(bytes);
var wrong = (byte[])bytes.Clone();
wrong[0] ^= 0xff;
var hash = Convert.ToHexString(SHA256.HashData(bytes));
var requests = new ConcurrentBag<(string Name, long Start, bool Complete)>();
var running = 0;
var peak = 0;
var concurrency = new object();
var busy = new ConcurrentDictionary<string, int>();
var most = new ConcurrentDictionary<string, int>();
var host = WebApplication.CreateBuilder();
host.Logging.ClearProviders();
host.WebHost.UseUrls("http://127.0.0.1:0");
await using var server = host.Build();
var fresh = 0;
server.Run(async context =>
{
    var file = context.Request.Path.Value!.Trim('/');
    if (file == "preview")
        context.Response.Headers.ContentDisposition = "attachment; filename*=UTF-8''Servidor%20final.iso";
    var data = file == "wrong" ? wrong : bytes;
    var tag = $"\"{file}-1\"";
    if (file is "untagged" or "slow") { } // Aceita partes, mas não informa versão: nem ETag nem data.
    else if (!file.StartsWith("dated", StringComparison.Ordinal))
        context.Response.Headers.ETag = tag;
    else
    {
        // Como o Yandex: sem ETag, só com a data. Em "dated-moved" ela muda depois da consulta; em "dated-fresh" é de menos
        // de um minuto e muda a cada pedido (a data HTTP só tem segundos: com a hora atual, dois pedidos podiam coincidir).
        var changed = file == "dated-moved" && context.Request.Headers.Range != "bytes=0-0" ? 2 : 1;
        context.Response.GetTypedHeaders().LastModified = file == "dated-fresh" ? DateTimeOffset.UtcNow.AddSeconds(Interlocked.Increment(ref fresh) - 40) : new DateTimeOffset(2026, 11, changed, 0, 0, 0, TimeSpan.Zero);
    }
    context.Response.ContentType = file == "html" ? "text/html" : "application/octet-stream";
    if (context.Request.Headers.IfMatch.Count != 0 && context.Request.Headers.IfMatch != tag)
    {
        context.Response.StatusCode = 412;
        return;
    }
    if (file == "empty")
    {
        if (context.Request.Headers.ContainsKey("Range"))
        {
            context.Response.StatusCode = 416;
            context.Response.Headers.ContentRange = "bytes */0";
        }
        context.Response.ContentLength = 0;
        return;
    }
    var range = context.Request.Headers.Range.ToString().Replace("bytes=", "").Split('-');
    if (range.Length == 2 && long.TryParse(range[0], out var start) && long.TryParse(range[1], out var end)
        && file != "plain" && (file != "liar" || end == 0))
    {
        var size = checked((int)(end - start + 1));
        context.Response.StatusCode = 206;
        context.Response.Headers.ContentRange = $"bytes {start}-{end}/{data.Length}";
        context.Response.ContentLength = size;
        if (size == 1)
        {
            await context.Response.Body.WriteAsync(data.AsMemory((int)start, size), context.RequestAborted);
            return;
        }
        if (file.StartsWith("mirror", StringComparison.Ordinal))
        {
            lock (concurrency) peak = Math.Max(peak, ++running);
        }
        requests.Add((file, start, false));
        if (file is "few" or "cut" or "slow")
        {
            // "few" responde 429 e "cut" derruba acima de três conexões; "slow" limita cada conexão a cerca de 2 MiB/s.
            var now = busy.AddOrUpdate(file, 1, (_, n) => n + 1);
            try
            {
                most.AddOrUpdate(file, now, (_, n) => Math.Max(n, now));
                if (file != "slow" && now > 3)
                {
                    if (file == "cut") { context.Abort(); return; }
                    context.Response.Headers.ContentRange = default;
                    context.Response.ContentLength = 0;
                    context.Response.StatusCode = 429;
                    return;
                }
                for (var sent = 0; sent < size; sent += 65536)
                {
                    await Task.Delay(31, context.RequestAborted);
                    await context.Response.Body.WriteAsync(data.AsMemory((int)start + sent, Math.Min(65536, size - sent)), context.RequestAborted);
                }
                requests.Add((file, start, true));
            }
            finally { busy.AddOrUpdate(file, 0, (_, n) => n - 1); }
            return;
        }
        try
        {
            if (file == "offline")
            {
                context.Abort();
                return;
            }
            await Task.Delay(file == "resume" && start >= 2 * MiB ? 1300 : 90, context.RequestAborted);
            await context.Response.Body.WriteAsync(data.AsMemory((int)start, size), context.RequestAborted);
            requests.Add((file, start, true));
        }
        finally
        {
            if (file.StartsWith("mirror", StringComparison.Ordinal))
                lock (concurrency) running--;
        }
        return;
    }
    context.Response.ContentLength = data.Length;
    await context.Response.Body.WriteAsync(data, context.RequestAborted);
});
await server.StartAsync();
var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
var root = Directory.CreateTempSubdirectory("rbdm-check-").FullName;
var output = Path.Combine(root, "output");
var store = Path.Combine(root, "store");

try
{
    using var inspector = new TransferEngine();
    var info = await inspector.PreviewAsync($"{address}/preview", CancellationToken.None);
    Check(info is { Name: "Servidor final.iso", CanSplit: true, StrongTag: true } &&
        info.Length == bytes.Length, "prévia de arquivo com nome UTF-8");
    var single = await inspector.PreviewAsync($"{address}/plain", CancellationToken.None);
    Check(!single.CanSplit, "prévia de fluxo único");
    Console.WriteLine("Prévia, nome, tamanho e divisão: OK.");
    Guid resume;
    string[] saved;
    await using (var scheduled = new DownloadQueue(Path.Combine(root, "scheduled")))
    {
        scheduled.Configure(1, false);
        var ids = scheduled.AddBatch([$"{address}/empty", $"{address}/plain"], Path.Combine(root,"schedule-output"), 1);
        Check(scheduled.Snapshot().All(t => t.State == TransferState.Queued), "início bloqueado");
        scheduled.Configure(1, true);
        Check(scheduled.Snapshot().Count(t => t.State == TransferState.Running) <= 1, "limite da fila");
        await WaitAsync(scheduled, ids.Last(), TransferState.Completed);
        Console.WriteLine("Agendamento e concorrência da fila OK.");
    }
    await using (var queue = new DownloadQueue(store))
    {
        try
        {
            queue.AddBatch([$"{address}/empty", "invalid"], output, 2);
            throw new InvalidOperationException("lote inválido aceito");
        }
        catch (ArgumentException) { Check(queue.Snapshot().Length == 0, "lote inválido parcial"); }
        var batch = queue.AddBatch([$"{address}/empty", $"{address}/empty", $"{address}/empty?x=1"], output, 2);
        Check(batch.Length == 2, "deduplicação do lote");
        await Task.WhenAll(batch.Select(id => WaitAsync(queue, id, TransferState.Completed)));
        Console.WriteLine("Lote, validação e deduplicação: OK.");
        Check(queue.Snapshot().Where(t => batch.Contains(t.Id)).All(t => t.Added is { } added && t.Finished is { } finished &&
            finished >= added && DateTimeOffset.Now - added < TimeSpan.FromMinutes(5)), "data de entrada e de conclusão");
        Console.WriteLine("Data de entrada e de conclusão: OK.");
        var timed = Stopwatch.StartNew();
        var serial = await queue.AddAsync(new($"{address}/mirror-a", output, "serial.bin", Connections: 1));
        VerifyFile(await WaitAsync(queue, serial, TransferState.Completed));
        var serialTime = timed.Elapsed;

        timed.Restart();
        var mixed = await queue.AddAsync(new($"{address}/mirror-a", output, "mixed.bin",
            [$"{address}/mirror-b"], hash));
        var finished = await WaitAsync(queue, mixed, TransferState.Completed);
        VerifyFile(finished);
        Check(finished.Sources is { Length: 2 } stats && stats.Sum(s => s.Bytes) == bytes.Length &&
            stats.All(s => s.Bytes > 0 && s.Seconds > 0 && s.Connections == 0), "estatísticas por fonte");
        Check(finished.Connections is { Length: 8 } connections &&
            connections.Select(c => c.Number).Distinct().Count() == 8 &&
            connections.Sum(c => c.Traffic) == bytes.Length &&
            connections.All(c => c.Status == "Concluída" && c.Received == c.Length),
            "detalhamento das oito conexões");
        var parallelTime = timed.Elapsed;
        var renamed = await queue.AddAsync(new($"{address}/original.iso?test=1", output, "tiny"));
        var iso = await WaitAsync(queue, renamed, TransferState.Completed);
        VerifyFile(iso);
        Check(Path.GetFileName(iso.Output) == "tiny.iso", "nome personalizado preserva extensão");
        Check(DownloadRequest.ResolveName("novo", "relatorio.pdf", address, address, null) == "novo.pdf" &&
            DownloadRequest.ResolveName("novo", "stream", address, address, "application/zip") == "novo.zip" &&
            DownloadRequest.ResolveName("novo.img", "original.iso", address, address, null) == "novo.img",
            "extensão explícita, cabeçalho e MIME");
        Check(peak >= 2 && requests.Any(item => item.Name == "mirror-b" && item.Complete), "fontes simultâneas");
        Console.WriteLine($"HTTP paralelo e SHA-256: OK (pico {peak}; serial {serialTime.TotalMilliseconds:F0} ms; espelhos {parallelTime.TotalMilliseconds:F0} ms).");

        var failover = await queue.AddAsync(new($"{address}/offline", output, "failover.bin", [$"{address}/mirror-b"], hash));
        VerifyFile(await WaitAsync(queue, failover, TransferState.Completed));
        Check(requests.Any(item => item.Name == "offline" && !item.Complete), "fonte indisponível exercitada");
        Console.WriteLine("Troca de fonte após falha: OK.");

        var existing = Path.Combine(output, "file.bin");
        await File.WriteAllTextAsync(existing, "arquivo anterior");
        var plain = await queue.AddAsync(new($"{address}/plain", output, "file.bin"));
        var plainResult = await WaitAsync(queue, plain, TransferState.Completed);
        VerifyFile(plainResult);
        Check(Path.GetFileName(plainResult.Output) == "file (1).bin" && File.ReadAllText(existing) == "arquivo anterior",
            "colisão preserva arquivo");
        var liar = await queue.AddAsync(new($"{address}/liar", output, "lied.bin"));
        var lied = await WaitAsync(queue, liar, TransferState.Completed);
        VerifyFile(lied);
        Check(plainResult.Notice is { Reason: ConnectionLimit.NoRanges, Used: 1, Wanted: 8 } &&
            lied.Notice is { Reason: ConnectionLimit.WrongParts, Used: 1 }, "motivo do fluxo único");
        var empty = await queue.AddAsync(new($"{address}/empty", output, "empty.bin"));
        Check(new FileInfo((await WaitAsync(queue, empty, TransferState.Completed)).Output!).Length == 0, "arquivo vazio");
        Console.WriteLine("Fluxo único, Range recusado, arquivo vazio e colisão de nome: OK.");

        foreach (var kind in new[] { "dated", "dated-moved", "dated-fresh" })
        {
            var id = await queue.AddAsync(new($"{address}/{kind}", output, kind + ".bin", Connections: 4));
            VerifyFile(await WaitAsync(queue, id, TransferState.Completed));
        }
        Check(requests.Count(item => item.Name == "dated" && item.Complete) >= 4, "data estável divide o arquivo");
        Check(requests.Any(item => item.Name == "dated-moved"), "data que muda no meio volta ao fluxo único");
        Check(queue.Snapshot().Single(t => t.Request.FileName == "dated-fresh.bin").Notice?.Reason == ConnectionLimit.WrongParts,
            "arquivo que muda durante o download volta ao fluxo único");
        Console.WriteLine("Divisão pela data de modificação, sem ETag: OK.");

        async Task<(Transfer Result, TimeSpan Time)> TimedAsync(string kind, int wanted, int attempt = 1)
        {
            var clock = Stopwatch.StartNew();
            var id = await queue.AddAsync(new($"{address}/{kind}", output, $"{kind}-{wanted}-{attempt}.bin", Connections: wanted));
            var result = await WaitAsync(queue, id, TransferState.Completed);
            VerifyFile(result);
            return (result, clock.Elapsed);
        }
        var untagged = await TimedAsync("untagged", 16);
        Check(untagged.Result is { Notice: null, Connections.Length: 16 }, "servidor sem ETag nem data usa todas as conexões");
        var one = await TimedAsync("slow", 1);
        var eight = await TimedAsync("slow", 8);
        var many = await TimedAsync("slow", 32);
        Check(most["slow"] == 32 && many.Result.Notice is null, "32 conexões ao mesmo tempo");
        // Uma máquina ocupada só acrescenta tempo: vale a melhor de até três medições, com a mesma exigência.
        for (var attempt = 2; attempt <= 3 && !(eight.Time * 4 < one.Time && many.Time < eight.Time); attempt++)
        {
            var (again, more) = (await TimedAsync("slow", 8, attempt), await TimedAsync("slow", 32, attempt));
            if (again.Time < eight.Time) eight = again;
            if (more.Time < many.Time) many = more;
        }
        Check(eight.Time * 4 < one.Time && many.Time < eight.Time, $"aceleração: {one.Time} / {eight.Time} / {many.Time}");
        Console.WriteLine($"Aceleração (servidor limita cada conexão): 1 = {one.Time.TotalSeconds:F1} s, 8 = {eight.Time.TotalSeconds:F1} s, 32 = {many.Time.TotalSeconds:F1} s.");
        foreach (var kind in new[] { "few", "cut" })
        {
            ConnectionNotice? live = null;
            var id = await queue.AddAsync(new($"{address}/{kind}", output, kind + ".bin", Connections: 8));
            await UntilAsync(() => (live = queue.Snapshot().Single(t => t.Id == id).Notice) is { Used: <= 3 });
            Check(live is { Wanted: 8, Used: > 0 } && (kind == "few" ? live is { Reason: ConnectionLimit.Refused, Status: 429 }
                : live.Reason == ConnectionLimit.Dropped), "aviso durante o download: " + live);
            VerifyFile(await WaitAsync(queue, id, TransferState.Completed));
            Check(requests.Where(r => r.Name == kind && r.Complete).GroupBy(r => r.Start).All(g => g.Count() == 1), "nenhuma parte baixada duas vezes");
            Console.WriteLine($"Servidor que aceita só três conexões ({kind}): continua com as aceitas e avisa: OK.");
        }

        queue.Remove(plain);
        Check(File.Exists(plainResult.Output), "remoção da lista preserva arquivo");
        try
        {
            queue.Remove(liar, _ => throw new IOException("indisponível"));
            throw new InvalidOperationException("esperava falha de exclusão");
        }
        catch (IOException) { }
        Check(queue.Snapshot().Any(t => t.Id == liar), "falha de exclusão mantém registro");
        var fileToDelete = queue.Snapshot().Single(t => t.Id == liar).Output!;
        queue.Remove(liar, File.Delete);
        Check(!File.Exists(fileToDelete) && File.Exists(existing), "exclusão dirigida somente ao destino");
        Console.WriteLine("Remoção da lista, falha e exclusão no destino temporário: OK.");

        var broken = await queue.AddAsync(new($"{address}/wrong", output, "wrong.bin", Sha256: hash));
        var failed = await WaitAsync(queue, broken, TransferState.Failed);
        Check(failed.Error!.Contains("SHA-256") && !File.Exists(Path.Combine(output, "wrong.bin")), "integridade rejeitada");
        await RejectAsync(() => queue.AddAsync(new($"{address}/plain", output, Mirrors: [$"{address}/mirror-b"])));
        await RejectAsync(() => queue.AddAsync(new($"{address}/html", output, ExpectedSize: bytes.Length)));
        Console.WriteLine("SHA-256 inválido e transferência automática de HTML rejeitados: OK.");

        resume = await queue.AddAsync(new($"{address}/resume", output, "resume.bin", Connections: 4));
        var stage = queue.Snapshot().Single(item => item.Id == resume).WorkDirectory;
        await UntilAsync(() => File.Exists(Path.Combine(stage, "0000.chunk")));
        Check(queue.Snapshot().Single(t => t.Id == resume).Connections is { Length: 4 }, "conexões em tempo real");
        queue.PauseAll();
        await WaitAsync(queue, resume, TransferState.Paused);
        saved = Directory.GetFiles(stage, "*.chunk");
        Check(saved.Length is > 0 and < 12, "segmentos persistidos antes de reiniciar");
    }

    await using (var reopened = new DownloadQueue(store))
    {
        Check(reopened.Snapshot().Single(item => item.Id == resume).State == TransferState.Paused, "fila persistida");
        var before = requests.Count(item => item.Name == "resume" && !item.Complete && item.Start == 0);
        reopened.SetLimit(6 * MiB);
        var watch = Stopwatch.StartNew();
        reopened.ResumeAll();
        var result = await WaitAsync(reopened, resume, TransferState.Completed);
        VerifyFile(result);
        Check(watch.Elapsed.TotalSeconds >= 1.5, "limite de tráfego agregado");
        Check(before == 1 && requests.Count(item => item.Name == "resume" && !item.Complete && item.Start == 0) == before,
            "retomada sem pedir novamente o segmento concluído");
        Console.WriteLine($"Pausa, reinício e retomada de {saved.Length} segmento(s): OK.");
        if (OperatingSystem.IsWindows())
        {
            Check(File.ReadAllText(result.Output + ":Zone.Identifier").Contains("ZoneId=3"), "zona gravada no NTFS");
            Console.WriteLine("Marcação de zona do Windows: OK.");
        }
        var canceling = await reopened.AddAsync(new($"{address}/resume", output, "cancelar.bin", Connections: 4));
        var canceledWork = reopened.Snapshot().Single(item => item.Id == canceling).WorkDirectory;
        await UntilAsync(() => File.Exists(Path.Combine(canceledWork, "0000.chunk")));
        Check(await reopened.CancelAsync(canceling) && reopened.Snapshot().All(item => item.Id != canceling) &&
            !Directory.Exists(canceledWork) && !File.Exists(Path.Combine(output, "cancelar.bin")), "cancelar em andamento descarta tudo");
        var finished = reopened.Snapshot().First(item => item.State == TransferState.Completed);
        Check(!await reopened.CancelAsync(finished.Id) && File.Exists(finished.Output) && !await reopened.CancelAsync(Guid.NewGuid()),
            "cancelar não toca em download concluído");
        Console.WriteLine("Cancelar: para o download, descarta as partes e preserva concluídos: OK.");
        var clearing = await reopened.AddAsync(new($"{address}/resume", output, "limpar.bin", Connections: 4));
        var runningWork = reopened.Snapshot().Single(item => item.Id == clearing).WorkDirectory;
        await UntilAsync(() => File.Exists(Path.Combine(runningWork, "0000.chunk")));
        var total = reopened.Snapshot().Length;
        Check(await reopened.ClearAsync() == total && reopened.Snapshot().Length == 0, "limpar todos esvazia a lista");
        Check(File.Exists(result.Output) && !Directory.Exists(runningWork) && !File.Exists(Path.Combine(output, "limpar.bin")),
            "limpar todos mantém arquivos concluídos e descarta partes");
        Console.WriteLine("Limpar todos: lista vazia, arquivos preservados e partes descartadas: OK.");
    }
}
finally
{
    Directory.Delete(root, recursive: true);
}

void VerifyFile(Transfer result)
{
    using var file = File.OpenRead(result.Output!);
    Check(Convert.ToHexString(SHA256.HashData(file)) == hash, result.DisplayName + " íntegro");
}

static void Check(bool condition, string detail)
{
    if (!condition) throw new InvalidOperationException(detail);
}

static async Task RejectAsync(Func<Task<Guid>> action)
{
    try { await action(); }
    catch (Exception ex) when (ex is ArgumentException or IOException) { return; }
    throw new InvalidOperationException("A solicitação inválida foi aceita.");
}

static async Task UntilAsync(Func<bool> condition)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (!condition()) await Task.Delay(25, timeout.Token);
}

static async Task<Transfer> WaitAsync(DownloadQueue queue, Guid id, TransferState expected)
{
    Transfer? value = null;
    await UntilAsync(() =>
    {
        value = queue.Snapshot().Single(item => item.Id == id);
        return value.State == expected || value.State == TransferState.Failed;
    });
    Check(value!.State == expected, $"Esperado {expected}, encontrado {value.State}. {value.Error}");
    return value;
}

sealed class EtagHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Headers.IfNoneMatch.Any(tag => tag.Tag == "\"v1\""))
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotModified));
        var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new StringContent("""{"tag_name":"v9.9.9","draft":false,"prerelease":false,"html_url":"https://github.com/dono/repo","assets":[]}""") };
        response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\"");
        return Task.FromResult(response);
    }
}

sealed class StubHandler(Func<string, byte[]> body) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new ByteArrayContent(body(request.RequestUri!.ToString())) });
}
