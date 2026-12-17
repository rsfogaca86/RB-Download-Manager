using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows.Threading;
using Rbdm.Core;

namespace Rbdm.Desktop;

/// <summary>
/// Procura novas versões no GitHub Releases, baixa o pacote verificado e entrega a troca de arquivos a um
/// script do PowerShell que espera o RBDM encerrar, copia a nova versão sobre a pasta atual e reabre o aplicativo.
/// </summary>
internal sealed class Updater : IDisposable
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    private readonly HttpClient client = AppUpdates.CreateClient();
    private readonly DispatcherTimer timer = new();
    private readonly string workFolder;
    private bool checking;

    public static string? Repository { get; } = typeof(Updater).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "UpdateRepository")?.Value is { Length: > 0 } value && value.Contains('/') ? value : null;

    public static string? PackageRoot { get; } = AppUpdates.PackageRoot(AppContext.BaseDirectory);

    public AppRelease? Available { get; private set; }
    public event Action<AppRelease>? Found;

    public Updater(string stateFolder)
    {
        workFolder = Path.Combine(stateFolder, "updates");
        timer.Interval = FirstCheck;
        timer.Tick += async (_, _) =>
        {
            timer.Interval = Interval;
            await CheckAsync();
        };
    }

    public void Start()
    {
        if (Repository is null) return;
        CleanLeftovers();
        timer.Start();
    }

    /// <summary>Verificação automática: falhas de rede são ignoradas e repetidas no próximo ciclo.</summary>
    public async Task<AppRelease?> CheckAsync()
    {
        try { return await CheckNowAsync(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        { return Available; }
    }

    /// <summary>Verificação pedida pelo usuário: devolve a versão nova ou null se já está atualizado; repassa falhas.</summary>
    public async Task<AppRelease?> CheckNowAsync()
    {
        if (Repository is null) throw new InvalidOperationException("Repositório de atualizações não configurado.");
        if (checking) return Available;
        checking = true;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var release = await AppUpdates.LatestAsync(client, Repository, deadline.Token);
            if (release != null && AppUpdates.TryParseVersion(App.CurrentVersion, out var current) &&
                AppUpdates.IsNewer(release.Version, current))
            {
                var isNew = Available?.Version != release.Version;
                Available = release;
                if (isNew) Found?.Invoke(release);
            }
            return Available;
        }
        finally { checking = false; }
    }

    /// <summary>Baixa e prepara a atualização. Devolve o processo que fará a troca depois que o RBDM sair.</summary>
    public async Task<ProcessStartInfo> PrepareAsync(AppRelease release, IProgress<double> progress, CancellationToken cancel)
    {
        if (PackageRoot is null) throw new InvalidOperationException("Atualização automática disponível apenas no pacote universal.");
        // Instalado pelo instalador: roda o novo instalador em modo silencioso. Portátil: troca os arquivos do ZIP.
        var useSetup = AppUpdates.IsInstalled(PackageRoot) && release.Setup != null;
        var source = useSetup
            ? await AppUpdates.DownloadSetupAsync(client, release, workFolder, progress, cancel)
            : await AppUpdates.DownloadAsync(client, release, workFolder, progress, cancel);
        var script = Path.Combine(workFolder, "aplicar-atualizacao.ps1");
        await File.WriteAllTextAsync(script, Script, System.Text.Encoding.UTF8, cancel);
        var log = Path.Combine(workFolder, "atualizacao.log");
        var stage = Path.Combine(workFolder, release.Version.ToString(3));
        var info = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = workFolder,
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\" " +
                        $"-ProcessId {Environment.ProcessId} -{(useSetup ? "Installer" : "Source")} \"{source}\" -Stage \"{stage}\" -Target \"{PackageRoot}\" -Log \"{log}\""
        };
        if (!useSetup && !CanWrite(PackageRoot)) info.Verb = "runas";
        return info;
    }

    private static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, ".rbdm-update-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return false; }
    }

    private void CleanLeftovers()
    {
        try
        {
            if (!Directory.Exists(workFolder)) return;
            foreach (var folder in Directory.GetDirectories(workFolder))
                if (AppUpdates.TryParseVersion(Path.GetFileName(folder), out var version) &&
                    AppUpdates.TryParseVersion(App.CurrentVersion, out var current) && !AppUpdates.IsNewer(version, current))
                    Directory.Delete(folder, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        timer.Stop();
        client.Dispose();
    }

    // Espera o RBDM sair, encerra processos remanescentes do pacote (ponte dos navegadores),
    // copia a nova versão por cima e reabre. Em falha, reabre a versão existente e registra o motivo.
    private const string Script = """
        param([int]$ProcessId, [string]$Source, [string]$Installer, [string]$Stage, [string]$Target, [string]$Log)
        $ErrorActionPreference = 'Stop'
        function Write-Log([string]$Message) { Add-Content -LiteralPath $Log -Value ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $Message) -Encoding UTF8 }
        $launcher = Join-Path $Target 'RBDM.exe'
        try {
            Write-Log "Atualizando $Target a partir de $Source$Installer"
            try { Wait-Process -Id $ProcessId -Timeout 120 -ErrorAction Stop } catch { }
            $prefix = $Target.TrimEnd('\') + '\'
            Get-Process | Where-Object { $_.Id -ne $PID -and $_.Path -and $_.Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) } |
                ForEach-Object { Write-Log "Encerrando $($_.Path)"; Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
            Start-Sleep -Milliseconds 700
            if ($Installer) {
                $setup = Start-Process -FilePath $Installer -Wait -PassThru -ArgumentList @(
                    '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CLOSEAPPLICATIONS', "/DIR=`"$Target`"")
                if ($setup.ExitCode -ne 0) { throw "instalador terminou com código $($setup.ExitCode)" }
            }
            else {
                & robocopy.exe $Source $Target /E /R:30 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
                if ($LASTEXITCODE -ge 8) { throw "robocopy terminou com código $LASTEXITCODE" }
            }
            Write-Log 'Arquivos substituídos.'
            Remove-Item -LiteralPath $Stage -Recurse -Force -ErrorAction SilentlyContinue
        }
        catch { Write-Log "Falha: $_" }
        Start-Process -FilePath $launcher -WorkingDirectory $Target
        """;
}
