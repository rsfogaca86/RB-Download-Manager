<#
.SYNOPSIS
    Publica uma nova versão do RBDM no GitHub.
.DESCRIPTION
    Atualiza a versão em Directory.Build.props e nas extensões, compila, roda os testes, cria o commit
    e a tag vX.Y.Z e envia ao GitHub. O workflow Release gera o ZIP universal e o .sha256 e publica a
    release. Os aplicativos instalados detectam a nova versão e oferecem "Atualizar agora".
.EXAMPLE
    .\scripts\nova-versao.ps1 -Versao 0.5.1 -Notas "Correção na retomada de downloads."
#>
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+$')] [string]$Versao,
    [Parameter(Mandatory)] [string]$Notas,
    [string]$Dotnet = 'dotnet',
    [switch]$SemEnviar
)

$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
Push-Location $project
try {
    if (git status --porcelain) { throw 'Há alterações sem commit. Faça o commit antes de publicar uma versão.' }
    $props = Join-Path $project 'Directory.Build.props'
    $atual = ([xml](Get-Content -Raw -LiteralPath $props)).Project.PropertyGroup.Version
    if ([version]$Versao -le [version]$atual) { throw "A nova versão ($Versao) precisa ser maior que a atual ($atual)." }
    if (git tag -l "v$Versao") { throw "A tag v$Versao já existe." }

    $utf8 = [System.Text.UTF8Encoding]::new($false)
    $text = [IO.File]::ReadAllText($props) -replace "<Version>$([regex]::Escape($atual))</Version>", "<Version>$Versao</Version>"
    [IO.File]::WriteAllText($props, $text, $utf8)
    # App e extensões sobem sempre juntos, com a mesma versão: a extensão se recarrega quando a ponte
    # informa outra versão, e o Firefox só instala a assinada nova se o número mudar.
    foreach ($browser in 'chromium', 'firefox') {
        $manifest = Join-Path $project "extensions/$browser/manifest.json"
        $json = [IO.File]::ReadAllText($manifest) -replace '"version":\s*"[^"]+"', "`"version`": `"$Versao`""
        [IO.File]::WriteAllText($manifest, $json, $utf8)
    }

    & $Dotnet build RBDM.sln -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Falha na compilação.' }
    & $Dotnet run --project tests/Rbdm.Checks -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Falha nos testes.' }

    git add -A
    git commit -m "Versão $Versao" -m $Notas
    git tag -a "v$Versao" -m $Notas
    if ($SemEnviar) { Write-Host "Commit e tag v$Versao criados localmente. Envie com: git push origin main --follow-tags"; return }
    git push origin HEAD --follow-tags
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao enviar ao GitHub.' }
    Write-Host "Tag v$Versao enviada. Acompanhe a publicação em Actions no GitHub."
}
finally { Pop-Location }
