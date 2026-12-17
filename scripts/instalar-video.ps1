$ErrorActionPreference = 'Stop'
$binary = 'yt-dlp.exe'
$hash = '4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6'
if (-not [Environment]::Is64BitOperatingSystem) {
    $binary = 'yt-dlp_x86.exe'
    $hash = '297e4b4e86a1b7fe35c154b1391e99bca7e3025b7dd96afa9fca794389acc863'
}
$folder = Join-Path $env:LOCALAPPDATA 'RBDM/tools'
New-Item -ItemType Directory -Path $folder -Force | Out-Null
$target = Join-Path $folder 'yt-dlp.exe'
$file = Join-Path $folder ([Guid]::NewGuid().ToString('N') + '.tmp')
Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/$binary" -OutFile $file -TimeoutSec 120
if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $hash) { throw 'O SHA-256 do yt-dlp divergiu.' }
Move-Item -LiteralPath $file -Destination $target -Force
& $target --ignore-config --version
foreach ($name in 'ffmpeg.exe','ffprobe.exe','node.exe') {
    if (-not (Get-Command $name -ErrorAction SilentlyContinue)) { Write-Warning "Instale $name e reabra o RBDM." }
}
