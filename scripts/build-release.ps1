#Requires -Version 5.1
<#
.SYNOPSIS
    Gera os artefatos de release (zip win-x64 self-contained + SHA256SUMS.txt).
    NAO publica nada: o envio ao GitHub e um passo manual e deliberado.

.PARAMETER Version
    Versao semantica sem o 'v' (ex.: 0.1.0 ou 0.1.0-local). O asset sera
    central-oportunidades-win-x64-<Version>.zip.

.PARAMETER SkipWebBuild
    Nao compila a UI; usa src\Opportunity.Web\dist como esta (precisa conter index.html).

.PARAMETER SkipNpmCi
    Compila a UI, mas sem 'npm ci' (usa o node_modules existente; 'npm ci' apaga e recria node_modules).

.PARAMETER OutDir
    Pasta de saida do zip e do SHA256SUMS.txt. Padrao: artifacts\release.

.PARAMETER WorkDir
    Pasta de trabalho (publish + UI compilada). Padrao: artifacts\publish. So e esvaziada se estiver
    vazia, nao existir ou contiver o marcador .co-release-work criado por este script.

.PARAMETER DotnetArtifactsPath
    Repassado como 'dotnet publish --artifacts-path' (isola bin/obj; util em builds concorrentes).

.EXAMPLE
    ./scripts/build-release.ps1 -Version 0.1.0
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+([-+][0-9A-Za-z.-]+)?$')][string]$Version,
    [switch]$SkipWebBuild,
    [switch]$SkipNpmCi,
    [string]$OutDir,
    [string]$WorkDir,
    [string]$DotnetArtifactsPath
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$apiProj = Join-Path $root 'src\Opportunity.Api\Opportunity.Api.csproj'
$webDir = Join-Path $root 'src\Opportunity.Web'
$out = [IO.Path]::GetFullPath($(if ($OutDir) { $OutDir } else { Join-Path $root 'artifacts\release' }))
$work = [IO.Path]::GetFullPath($(if ($WorkDir) { $WorkDir } else { Join-Path $root 'artifacts\publish' }))
$name = "central-oportunidades-win-x64-$Version.zip"
$marker = '.co-release-work'

function Invoke-Checked([string]$What, [scriptblock]$Cmd) {
    Write-Host "==> $What" -ForegroundColor Cyan
    & $Cmd
    if ($LASTEXITCODE -ne 0) { throw "Falhou: $What (codigo $LASTEXITCODE)" }
}

# Esvazia $Dir somente se for seguro: inexistente/vazio, ou com o marcador deste script.
function Reset-WorkDir([string]$Dir) {
    $full = [IO.Path]::GetFullPath($Dir).TrimEnd('\')
    if ($full.Length -le 3) { throw "Recusado: '$full' parece ser a raiz de uma unidade." }
    if (Test-Path -LiteralPath $full) {
        $hasItems = @(Get-ChildItem -LiteralPath $full -Force).Count -gt 0
        if ($hasItems -and -not (Test-Path -LiteralPath (Join-Path $full $marker))) {
            throw "Recusado: '$full' nao esta vazia e nao foi criada por este script (sem $marker). Escolha outra pasta ou esvazie-a manualmente."
        }
        Remove-Item -LiteralPath $full -Recurse -Force
    }
    New-Item -ItemType Directory -Path $full -Force | Out-Null
    New-Item -ItemType File -Path (Join-Path $full $marker) -Force | Out-Null
}

foreach ($t in 'dotnet', 'npm') {
    if (-not (Get-Command $t -ErrorAction SilentlyContinue)) { throw "Ferramenta '$t' nao encontrada no PATH (necessaria para gerar a release)." }
}
if (-not (Test-Path -LiteralPath $apiProj)) { throw "Projeto nao encontrado: $apiProj" }
if ($out.StartsWith($work + '\', [StringComparison]::OrdinalIgnoreCase) -or $work.StartsWith($out + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutDir e WorkDir nao podem ficar um dentro do outro.'
}

Reset-WorkDir $work
$publishDir = Join-Path $work 'publish'
$webOut = Join-Path $work 'web-dist'

# 1. UI (Vite). Compila direto para a pasta de trabalho: nao toca em src\Opportunity.Web\dist.
if ($SkipWebBuild) {
    $dist = Join-Path $webDir 'dist'
} else {
    Push-Location $webDir
    try {
        if (-not $SkipNpmCi) { Invoke-Checked 'npm ci' { npm ci } }
        Invoke-Checked 'npm run build' { npm run build -- --outDir $webOut --emptyOutDir }
    } finally { Pop-Location }
    $dist = $webOut
}
if (-not (Test-Path -LiteralPath (Join-Path $dist 'index.html'))) { throw "UI nao compilada: $dist\index.html ausente." }

# 2. API self-contained win-x64
$extra = @()
if ($DotnetArtifactsPath) { $extra += @('--artifacts-path', [IO.Path]::GetFullPath($DotnetArtifactsPath)) }
Invoke-Checked 'dotnet publish (Release, win-x64, self-contained)' {
    dotnet publish $apiProj -c Release -r win-x64 --self-contained true -p:Version=$Version -o $publishDir @extra
}
$exe = Join-Path $publishDir 'Opportunity.Api.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'Opportunity.Api.exe nao foi gerado pelo publish.' }

# 3. UI -> wwwroot (substitui qualquer wwwroot que o publish tenha trazido; o publish e nosso, dentro de $work)
$www = Join-Path $publishDir 'wwwroot'
if (Test-Path -LiteralPath $www) { Remove-Item -LiteralPath $www -Recurse -Force }
Write-Host '==> Copiando UI para wwwroot' -ForegroundColor Cyan
Copy-Item -LiteralPath $dist -Destination $www -Recurse
if (-not (Test-Path -LiteralPath (Join-Path $www 'index.html'))) { throw 'wwwroot sem index.html apos a copia.' }

# 4. zip (entradas com '/', exe na raiz) + SHA256SUMS.txt
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path $out -Force | Out-Null
$zip = Join-Path $out $name
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Write-Host "==> Gerando $name" -ForegroundColor Cyan
# Entradas escritas a mao com '/': CreateFromDirectory do Windows PowerShell 5.1 grava barra invertida (fora da especificacao ZIP).
$archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
try {
    $base = [IO.Path]::GetFullPath($publishDir).TrimEnd('\') + '\'
    foreach ($f in Get-ChildItem -LiteralPath $publishDir -Recurse -File -Force) {
        $rel = $f.FullName.Substring($base.Length).Replace('\', '/')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $f.FullName, $rel, [IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $archive.Dispose() }

# 5. confere o conteudo do zip
$a = [IO.Compression.ZipFile]::OpenRead($zip)
try { $entries = @($a.Entries | ForEach-Object { $_.FullName }) } finally { $a.Dispose() }
foreach ($must in 'Opportunity.Api.exe', 'wwwroot/index.html') {
    if ($entries -notcontains $must) { throw "O zip gerado nao contem '$must'." }
}
if (@($entries | Where-Object { $_ -like 'wwwroot/assets/*' }).Count -eq 0) { throw 'O zip gerado nao contem wwwroot/assets (UI incompleta).' }
Write-Host "    zip OK: $($entries.Count) entradas, incluindo Opportunity.Api.exe e wwwroot (UI)" -ForegroundColor Green

$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
$sums = Join-Path $out 'SHA256SUMS.txt'
[IO.File]::WriteAllText($sums, "$hash  $name`n", (New-Object Text.UTF8Encoding($false)))

Write-Host "`nPronto (nada foi publicado):" -ForegroundColor Green
Write-Host "  $zip`n  $sums`n  SHA256: $hash"
Write-Host "`nPublicacao manual (apos revisar), por exemplo:"
Write-Host "  gh release create v$Version `"$zip`" `"$sums`" --repo <OWNER>/<REPO> --title v$Version"
