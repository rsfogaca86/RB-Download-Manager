<#
.SYNOPSIS
    Gera o ZIP de compatibilidade que faz as versões antigas enxergarem uma release.
.DESCRIPTION
    Até a 0.5.23, o atualizador ignora qualquer release sem um arquivo *-win-x86-x64-autonomo.zip com
    SHA-256 e responde "Você já tem a versão mais recente". A cópia instalada só confere que o arquivo
    existe: quem ela baixa e executa é o RBDM-Setup. Por isso o ZIP leva apenas um aviso em texto.
    Não inclua RBDM.exe nele: uma cópia portátil antiga copiaria o conteúdo por cima da própria pasta.
#>
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+$')] [string]$Versao,
    [Parameter(Mandatory)] [string]$Destino
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path $Destino -Force | Out-Null
# O final do nome é o que as versões antigas procuram; "-compatibilidade-" faz as novas ignorarem o arquivo.
$zip = Join-Path (Resolve-Path -LiteralPath $Destino).ProviderPath "RBDM-$Versao-compatibilidade-win-x86-x64-autonomo.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
    $writer = [IO.StreamWriter]::new($archive.CreateEntry('LEIA-ME.txt').Open(), [Text.UTF8Encoding]::new($true))
    try {
        $writer.WriteLine('Este arquivo não contém o RB Download Manager.')
        $writer.WriteLine('Ele só permite que versões antigas encontrem a atualização.')
        $writer.WriteLine("Para instalar ou atualizar, baixe RBDM-Setup-$Versao.exe na mesma página.")
    }
    finally { $writer.Dispose() }
}
finally { $archive.Dispose() }
# As versões 0.5.0 a 0.5.9 só aceitam o SHA-256 em arquivo separado.
$hash = Get-FileHash -LiteralPath $zip -Algorithm SHA256
"$($hash.Hash)  $(Split-Path $zip -Leaf)" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
$hash
