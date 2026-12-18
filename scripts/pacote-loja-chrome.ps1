# Pacote da Chrome Web Store. A loja proíbe facilitar o download de vídeos do YouTube (Blue Zinc),
# então esta variante sai sem os botões nas páginas do YouTube e do Cinema Livre e recusa links do YouTube.
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $project 'Directory.Build.props'))).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Versão inválida no projeto.' }
$utf8 = [Text.UTF8Encoding]::new($false)
$shared = Join-Path $project 'extensions/shared'
$store = Join-Path $project 'dist/loja'
$output = Join-Path $store 'chrome'
if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Recurse -Force }
New-Item -ItemType Directory -Path $output -Force | Out-Null
# Lista fechada: um script novo em shared só entra na loja do Chrome se for incluído aqui.
foreach ($file in 'icon.png', 'popup.css', 'popup.html', 'popup.js') {
    Copy-Item -LiteralPath (Join-Path $shared $file) -Destination $output
}

$manifest = [IO.File]::ReadAllText((Join-Path $project 'extensions/chromium/manifest.json')) | ConvertFrom-Json
$manifest.PSObject.Properties.Remove('key')
$manifest.PSObject.Properties.Remove('content_scripts')
$manifest.version = $version
$manifest.description = 'Envie downloads do navegador para o RB Download Manager, o gerenciador de downloads para Windows.'
[IO.File]::WriteAllText((Join-Path $output 'manifest.json'), ($manifest | ConvertTo-Json -Depth 10), $utf8)

$background = [IO.File]::ReadAllText((Join-Path $shared 'background.js'))
$changes = @(
    @('(?s)[ \t]*// <fora-da-loja-do-chrome>.*?// </fora-da-loja-do-chrome>\r?\n', ''),
    @('// Sites recusados\.[^\r\n]*\r?\n', ''),
    @('const refusedSites = \[\];', 'const refusedSites = ["youtube.com", "youtu.be", "youtube-nocookie.com", "googlevideo.com"];')
)
foreach ($change in $changes) {
    if ([regex]::Matches($background, $change[0]).Count -ne 1) { throw "Marcação ausente ou repetida em background.js: $($change[0])" }
    $background = [regex]::Replace($background, $change[0], $change[1])
}
if ($background -match 'playlist|cinemalivre|sproutvideo|"formats"') { throw 'Sobrou código de vídeo no pacote da loja do Chrome.' }
[IO.File]::WriteAllText((Join-Path $output 'background.js'), $background, $utf8)

$archive = Join-Path $store "RBDM-Chrome-loja-$version.zip"
Add-Type -AssemblyName System.IO.Compression.FileSystem
if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
[IO.Compression.ZipFile]::CreateFromDirectory($output, $archive, [IO.Compression.CompressionLevel]::Optimal, $false)
Write-Host "Pacote da loja do Chrome: $archive"
