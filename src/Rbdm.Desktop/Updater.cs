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
        var texts = string.Join("|", Ui.T("Atualizando o RB Download Manager"),
            Ui.T("Aguarde. O RBDM abre sozinho quando terminar; não é preciso abrir o programa."),
            Ui.T("Fechando o RBDM…"), Ui.T("Instalando a nova versão…"), Ui.T("Abrindo o RBDM…")).Replace("\"", "'");
        var info = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = workFolder,
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -STA -File \"{script}\" " +
                        $"-ProcessId {Environment.ProcessId} -{(useSetup ? "Installer" : "Source")} \"{source}\" -Stage \"{stage}\" " +
                        $"-Target \"{PackageRoot}\" -Log \"{log}\" -Lock \"{LockFile}\" -Texts \"{texts}\""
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
    /// <summary>Trava lida pelo RBDM.exe e pelo app: enquanto existir com o processo vivo, nada abre por cima da atualização.</summary>
    public static string LockFile { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RBDM", "atualizando.lock");

    public static bool UpdateRunning()
    {
        try
        {
            if (!File.Exists(LockFile) || DateTime.UtcNow - File.GetLastWriteTimeUtc(LockFile) > TimeSpan.FromMinutes(20)) return false;
            if (!int.TryParse(File.ReadAllText(LockFile).Trim(), out var pid)) return false;
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && process.ProcessName.Equals("powershell", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        { return false; }
    }

    // Mostra uma janela de progresso durante toda a troca, grava a trava, espera o RBDM sair, encerra processos
    // remanescentes do pacote (ponte), instala e reabre. Em falha, reabre a versão existente e registra o motivo.
    private const string Script = """
        param([int]$ProcessId, [string]$Source, [string]$Installer, [string]$Stage, [string]$Target, [string]$Log,
              [string]$Lock, [string]$Texts)
        $ErrorActionPreference = 'Stop'
        function Write-Log([string]$Message) { Add-Content -LiteralPath $Log -Value ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $Message) -Encoding UTF8 }
        $launcher = Join-Path $Target 'RBDM.exe'
        $text = $Texts -split '\|'
        Set-Content -LiteralPath $Lock -Value $PID -Encoding ascii

        Add-Type -AssemblyName System.Windows.Forms, System.Drawing
        [System.Windows.Forms.Application]::EnableVisualStyles()
        $form = New-Object System.Windows.Forms.Form
        $form.Text = 'RB Download Manager'
        $form.FormBorderStyle = 'FixedDialog'; $form.MaximizeBox = $false; $form.MinimizeBox = $false; $form.ControlBox = $false
        $form.StartPosition = 'CenterScreen'; $form.TopMost = $true; $form.ShowInTaskbar = $true
        $form.ClientSize = New-Object System.Drawing.Size(440, 150); $form.BackColor = [System.Drawing.Color]::White
        $icon = Join-Path $Target 'RBDM.exe'
        try { $form.Icon = [System.Drawing.Icon]::ExtractAssociatedIcon($icon) } catch { }
        $title = New-Object System.Windows.Forms.Label
        $title.Text = $text[0]; $title.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 12)
        $title.ForeColor = [System.Drawing.Color]::FromArgb(21, 40, 58); $title.SetBounds(22, 18, 400, 26)
        $hint = New-Object System.Windows.Forms.Label
        $hint.Text = $text[1]; $hint.Font = New-Object System.Drawing.Font('Segoe UI', 9.5)
        $hint.ForeColor = [System.Drawing.Color]::FromArgb(83, 101, 120); $hint.SetBounds(22, 48, 400, 38)
        $bar = New-Object System.Windows.Forms.ProgressBar
        $bar.Style = 'Marquee'; $bar.MarqueeAnimationSpeed = 30; $bar.SetBounds(22, 92, 396, 10)
        $step = New-Object System.Windows.Forms.Label
        $step.Font = New-Object System.Drawing.Font('Segoe UI', 9); $step.ForeColor = [System.Drawing.Color]::FromArgb(0, 109, 89)
        $step.SetBounds(22, 112, 400, 22)
        $form.Controls.AddRange(@($title, $hint, $bar, $step))
        $form.Show(); [System.Windows.Forms.Application]::DoEvents()
        function Set-Step([string]$Value) { $step.Text = $Value; [System.Windows.Forms.Application]::DoEvents() }
        function Wait-Running($Process, [int]$Seconds) {
            $until = (Get-Date).AddSeconds($Seconds)
            while (-not $Process.HasExited -and (Get-Date) -lt $until) {
                [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 100 }
        }

        try {
            Write-Log "Atualizando $Target a partir de $Source$Installer"
            Set-Step $text[2]
            try { Wait-Running (Get-Process -Id $ProcessId -ErrorAction Stop) 120 } catch { }
            $prefix = $Target.TrimEnd('\') + '\'
            Get-Process | Where-Object { $_.Id -ne $PID -and $_.Path -and $_.Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) } |
                ForEach-Object { Write-Log "Encerrando $($_.Path)"; Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
            Start-Sleep -Milliseconds 700
            Set-Step $text[3]
            if ($Installer) {
                $setup = Start-Process -FilePath $Installer -PassThru -ArgumentList @(
                    '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CLOSEAPPLICATIONS', "/DIR=`"$Target`"")
                Wait-Running $setup 900
                if (-not $setup.HasExited) { throw 'o instalador não terminou a tempo' }
                if ($setup.ExitCode -ne 0) { throw "instalador terminou com código $($setup.ExitCode)" }
            }
            else {
                $copy = Start-Process -FilePath robocopy.exe -PassThru -WindowStyle Hidden -ArgumentList @(
                    "`"$Source`"", "`"$Target`"", '/E', '/R:30', '/W:1', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
                Wait-Running $copy 900
                if (-not $copy.HasExited -or $copy.ExitCode -ge 8) { throw "robocopy terminou com código $($copy.ExitCode)" }
            }
            Write-Log 'Arquivos substituídos.'
            Remove-Item -LiteralPath $Stage -Recurse -Force -ErrorAction SilentlyContinue
        }
        catch { Write-Log "Falha: $_" }
        Set-Step $text[4]
        Remove-Item -LiteralPath $Lock -Force -ErrorAction SilentlyContinue
        Start-Process -FilePath $launcher -WorkingDirectory $Target
        Start-Sleep -Seconds 2
        $form.Close()
        """;
}
