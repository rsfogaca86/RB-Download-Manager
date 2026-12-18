param(
    [ValidateSet('universal', 'win-x64', 'win-x86', 'win-arm64')]
    [string]$Architecture = 'universal',
    [switch]$FrameworkDependent,
    [string]$Dotnet = 'dotnet',
    [string]$Iscc,
    # Extensão do Firefox assinada pela Mozilla: entra no pacote para instalar com um clique.
    [string]$FirefoxXpi
)

$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$mode = if ($FrameworkDependent) { 'portatil' } else { 'autonomo' }
$base = Join-Path $project 'dist'
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $project 'Directory.Build.props'))).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Versão inválida no projeto.' }
$universal = $Architecture -eq 'universal'
$target = if ($universal) { 'win-x86-x64' } else { $Architecture }
$packageName = "RBDM-$version-$target-$mode"
$package = Join-Path $base $packageName
$contained = (-not $FrameworkDependent.IsPresent).ToString().ToLowerInvariant()

$rids = if ($universal) { 'win-x86', 'win-x64' } else { $Architecture }
foreach ($rid in $rids) {
    $dest = if ($universal) { Join-Path $package ("app/" + $rid.Substring(4)) } else { $package }
    foreach ($component in 'Rbdm.Desktop', 'Rbdm.Bridge') {
        $source = Join-Path $project "src/$component/$component.csproj"
        & $Dotnet publish $source -c Release -r $rid --self-contained $contained -p:DebugType=None -o $dest
        if ($LASTEXITCODE -ne 0) { throw "Falha ao publicar $component ($rid)." }
    }
}
if ($universal) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319/csc.exe'
    $icon = Join-Path $project 'src/Rbdm.Desktop/Rbdm.ico'
    $metadata = Join-Path $base 'LauncherVersion.cs'
    ('[assembly: System.Reflection.AssemblyVersion("' + $version + '.0")]') | Set-Content -LiteralPath $metadata -Encoding ascii
    & $compiler /nologo /target:winexe /platform:anycpu /codepage:65001 "/win32icon:$icon" "/out:$package/RBDM.exe" (Join-Path $PSScriptRoot 'Launcher.cs') $metadata
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao gerar o inicializador.' }
}

foreach ($browser in 'chromium', 'firefox') {
    $output = Join-Path $package "extensions/$browser"
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    Copy-Item -Path (Join-Path $project 'extensions/shared/*') -Destination $output -Force
    Copy-Item -LiteralPath (Join-Path $project "extensions/$browser/manifest.json") -Destination $output -Force
}

# Pacote da loja do Edge (a Chrome Web Store recebe a variante de pacote-loja-chrome.ps1): os arquivos na raiz do ZIP e o
# manifest sem "key", porque a loja dá à extensão um ID próprio. Fica fora da release do GitHub.
$store = Join-Path $base "loja/RBDM-Chromium-loja-$version.zip"
New-Item -ItemType Directory -Path (Split-Path $store) -Force | Out-Null
$storeSource = Join-Path $base 'loja/chromium'
if (Test-Path -LiteralPath $storeSource) { Remove-Item -LiteralPath $storeSource -Recurse -Force }
Copy-Item -LiteralPath (Join-Path $package 'extensions/chromium') -Destination $storeSource -Recurse
$storeManifest = Get-Content -Raw -LiteralPath (Join-Path $storeSource 'manifest.json') | ConvertFrom-Json
$storeManifest.PSObject.Properties.Remove('key')
[IO.File]::WriteAllText((Join-Path $storeSource 'manifest.json'), ($storeManifest | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
Add-Type -AssemblyName System.IO.Compression.FileSystem
if (Test-Path -LiteralPath $store) { Remove-Item -LiteralPath $store -Force }
[IO.Compression.ZipFile]::CreateFromDirectory($storeSource, $store, [IO.Compression.CompressionLevel]::Optimal, $false)
& (Join-Path $PSScriptRoot 'pacote-loja-chrome.ps1')

if ($FirefoxXpi) {
    if (-not (Test-Path -LiteralPath $FirefoxXpi)) { throw "Extensão assinada não encontrada: $FirefoxXpi" }
    Copy-Item -LiteralPath $FirefoxXpi -Destination (Join-Path $package 'extensions/rbdm-firefox.xpi') -Force
}
Copy-Item -LiteralPath (Join-Path $project 'docs/LEIA-ME.html') -Destination $package -Force
$delivery = if ($universal) { Join-Path $base 'Entrega' } else { $base }
New-Item -ItemType Directory -Path $delivery -Force | Out-Null
$archive = Join-Path $delivery "$packageName.zip"
# ZipFile é várias vezes mais rápido que Compress-Archive; mantém a pasta do pacote na raiz do ZIP.
Add-Type -AssemblyName System.IO.Compression.FileSystem
if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
[IO.Compression.ZipFile]::CreateFromDirectory($package, $archive, [IO.Compression.CompressionLevel]::Optimal, $true)
# Cada arquivo publicado leva um .sha256, conferido pelo atualizador automático antes de instalar.
function Write-Checksum([string]$Path) {
    $hash = Get-FileHash -LiteralPath $Path -Algorithm SHA256
    "$($hash.Hash)  $(Split-Path $Path -Leaf)" | Set-Content -LiteralPath "$Path.sha256" -Encoding ascii
    $hash
}
Write-Checksum $archive

if ($universal -and -not $FrameworkDependent) {
    $candidates = @($Iscc, (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
        (Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6/ISCC.exe')) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }
    if (-not $candidates) {
        Write-Warning 'Inno Setup 6 não encontrado: instalador não gerado. Instale com: winget install JRSoftware.InnoSetup'
    }
    else {
        & @($candidates)[0] /Q "/DAppVersion=$version" "/DSourceDir=$package" "/DOutputDir=$delivery" (Join-Path $project 'installer/rbdm.iss')
        if ($LASTEXITCODE -ne 0) { throw 'Falha ao gerar o instalador.' }
        Write-Checksum (Join-Path $delivery "RBDM-Setup-$version.exe")
    }
}
