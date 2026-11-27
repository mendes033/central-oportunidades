#Requires -Version 5.1
<#
.SYNOPSIS
    Instalador da Central de Oportunidades (Windows, por usuario, sem administrador).

.DESCRIPTION
    Baixa a release do GitHub, VERIFICA o SHA256 antes de extrair, instala em
    %LOCALAPPDATA%\Programs\CentralOportunidades\app e registra uma Tarefa Agendada
    por usuario (gatilho: logon) que inicia o app em segundo plano.
    Os dados do usuario ficam em %LOCALAPPDATA%\CentralOportunidades\data e nunca sao
    apagados sem opcao explicita.

    Acoes: Install (padrao), Update, Stop, Start, Status, Uninstall.
    Use -WhatIf para ver o que seria feito sem alterar nada.

.PARAMETER Repo
    Repositorio GitHub no formato <dono>/<repo>. Obrigatorio em Install/Update remotos
    (na primeira vez; depois fica gravado em install.json).

.PARAMETER Version
    'latest' (padrao) ou uma tag de release (ex.: v0.1.0). Recomenda-se FIXAR a versao.

.PARAMETER FromLocal
    Zip (central-oportunidades-win-x64-<versao>.zip) ou pasta ja extraida com
    Opportunity.Api.exe. Nao usa rede. Para zip, se houver SHA256SUMS.txt ao lado, o hash e conferido.

.PARAMETER Sha256
    Hash SHA256 esperado do zip, obtido por outro canal (opcional; reforca a verificacao).

.PARAMETER RemoveData
    Somente em Uninstall: apaga tambem os dados do usuario (banco, logs, backups).

.EXAMPLE
    ./install.ps1 -Repo <OWNER>/<REPO> -Version v0.1.0 -WhatIf
.EXAMPLE
    ./install.ps1 -Action Uninstall -RemoveData
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [ValidateSet('Install', 'Update', 'Stop', 'Start', 'Status', 'Uninstall')]
    [string]$Action = 'Install',
    [string]$Repo,
    [string]$Version = 'latest',
    [string]$FromLocal,
    [string]$Sha256,
    [switch]$RemoveData,
    [switch]$Force,
    [switch]$NoStart,
    [switch]$SkipTask,
    [ValidatePattern('^[A-Za-z0-9._-]{1,64}$')][string]$TaskName = 'CentralOportunidades',
    [ValidateRange(1024, 65535)][int]$Port = 47831,
    [ValidateRange(1, 600)][int]$HealthTimeoutSec = 45
)

$script:TaskName = $TaskName   # padrao 'CentralOportunidades'; outro nome so para testes
$script:NoTask = [bool]$SkipTask # -SkipTask: nenhuma acao toca na Tarefa Agendada (nem Stop/Start/Uninstall/Status)
$script:ExeName = 'Opportunity.Api.exe'
$script:MinFreeMB = 600
$script:MaxUnzipBytes = 2GB

# ---------------------------------------------------------------- utilidades

function New-InstallerError([string]$Message, [int]$Code = 1) {
    $ex = New-Object System.Exception $Message
    $ex.Data['ExitCode'] = $Code
    return $ex
}
function Write-Step([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }
function Write-Ok([string]$m) { Write-Host "    OK: $m" -ForegroundColor Green }
function Write-Warn([string]$m) { Write-Host "    AVISO: $m" -ForegroundColor Yellow }

function Confirm-Choice([string]$Question) {
    # Padrao = Nao. Em sessao nao interativa, devolve $false.
    try {
        if (-not [Environment]::UserInteractive) { return $false }
        $opts = [System.Management.Automation.Host.ChoiceDescription[]]@(
            (New-Object System.Management.Automation.Host.ChoiceDescription '&Nao', 'Manter'),
            (New-Object System.Management.Automation.Host.ChoiceDescription '&Sim', 'Confirmar'))
        return ($Host.UI.PromptForChoice('Confirmacao', $Question, $opts, 0) -eq 1)
    } catch { return $false }
}

function Get-Paths {
    if (-not $env:LOCALAPPDATA) { throw (New-InstallerError 'A variavel LOCALAPPDATA nao esta definida; execute como usuario normal no Windows.' 2) }
    $root = Join-Path $env:LOCALAPPDATA 'Programs\CentralOportunidades'
    $dataRoot = Join-Path $env:LOCALAPPDATA 'CentralOportunidades'
    $data = Join-Path $dataRoot 'data'
    $menu = if ($env:APPDATA) { Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs' } else { $null }
    @{
        InstallRoot = $root
        AppDir      = Join-Path $root 'app'
        OldDir      = Join-Path $root 'app.old'
        Manifest    = Join-Path $root 'install.json'
        Exe         = Join-Path $root "app\$script:ExeName"
        DataRoot    = $dataRoot
        DataDir     = $data
        LogsDir     = Join-Path $dataRoot 'logs'   # o app grava em <data-dir>\..\logs (ver Program.cs)
        BackupsDir  = Join-Path $data 'backups'
        Shortcut    = if ($menu) { Join-Path $menu 'Central de Oportunidades.url' } else { $null }
    }
}

function Read-Manifest($Paths) {
    if (-not (Test-Path -LiteralPath $Paths.Manifest)) { return $null }
    try { return (Get-Content -LiteralPath $Paths.Manifest -Raw -Encoding UTF8 | ConvertFrom-Json) } catch { return $null }
}
function Write-Manifest($Paths, [hashtable]$Data) {
    $json = $Data | ConvertTo-Json
    [IO.File]::WriteAllText($Paths.Manifest, $json, (New-Object Text.UTF8Encoding($false)))
}

function Test-Health([int]$Port, [int]$TimeoutSec = 3) {
    try {
        $r = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/api/health" -TimeoutSec $TimeoutSec -UseBasicParsing
        if ($r -and $r.status -eq 'ok') { return $r }
    } catch { }
    return $null
}
function Wait-Health([int]$Port, [int]$TimeoutSec) {
    $end = (Get-Date).AddSeconds($TimeoutSec)
    do {
        $h = Test-Health -Port $Port -TimeoutSec 2
        if ($h) { return $h }
        Start-Sleep -Milliseconds 700
    } while ((Get-Date) -lt $end)
    return $null
}

# ------------------------------------------------- validacao de entradas/hash

function Assert-RepoName([string]$Repo) {
    if ([string]::IsNullOrWhiteSpace($Repo) -or $Repo -match '<|>') {
        throw (New-InstallerError "Informe o repositorio real com -Repo <dono>/<repo> (o valor '<OWNER>/<REPO>' e apenas um placeholder). Ou use -FromLocal para instalar de um zip/pasta local." 1)
    }
    if ($Repo -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*/[A-Za-z0-9._-]+$') {
        throw (New-InstallerError "Repositorio invalido: '$Repo'. Use o formato <dono>/<repo>." 1)
    }
}
function Assert-VersionString([string]$Tag) {
    if ($Tag -notmatch '^[vV]?[0-9][0-9A-Za-z.+-]*$') {
        throw (New-InstallerError "Versao/tag invalida: '$Tag'. Exemplo valido: v0.1.0." 1)
    }
}
function Get-AssetName([string]$Version) { "central-oportunidades-win-x64-$Version.zip" }

function Read-SumsFile([string]$Path) {
    # Formato sha256sum: "<64 hex>  <arquivo>" ou "<64 hex> *<arquivo>"
    $map = @{}
    foreach ($line in (Get-Content -LiteralPath $Path -Encoding UTF8)) {
        if ($line -match '^\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$') { $map[$Matches[2]] = $Matches[1].ToLowerInvariant() }
    }
    return $map
}
function Assert-FileSha256([string]$Path, [string]$Expected, [string]$Label) {
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $Expected.Trim().ToLowerInvariant()) {
        throw (New-InstallerError "FALHA DE INTEGRIDADE: o SHA256 de $Label nao confere (esperado $Expected, obtido $actual). Nada foi extraido nem instalado. Nao use este arquivo; baixe novamente ou verifique a release." 3)
    }
}

function Expand-ZipSafe([string]$Zip, [string]$Dest) {
    # Protecao contra zip-slip (entradas fora do destino) e zip bomb (tamanho total).
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $destFull = [IO.Path]::GetFullPath($Dest).TrimEnd('\') + '\'
    New-Item -ItemType Directory -Path $destFull -Force | Out-Null
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        $total = [int64]0
        foreach ($e in $archive.Entries) {
            $total += $e.Length
            if ($total -gt $script:MaxUnzipBytes) { throw (New-InstallerError 'O zip descompactado excede o limite de seguranca (2 GB); abortado.' 3) }
            try { $target = [IO.Path]::GetFullPath([IO.Path]::Combine($destFull, $e.FullName)) }
            catch { throw (New-InstallerError "Entrada de zip com nome invalido: '$($e.FullName)'. Abortado." 3) }
            if (-not $target.StartsWith($destFull, [StringComparison]::OrdinalIgnoreCase)) {
                throw (New-InstallerError "Zip malicioso ou corrompido: a entrada '$($e.FullName)' tenta escrever fora da pasta de destino. Abortado." 3)
            }
            if ($e.FullName.EndsWith('/') -or $e.FullName.EndsWith('\')) {
                New-Item -ItemType Directory -Path $target -Force | Out-Null
                continue
            }
            New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $target, $true)
        }
    } finally { $archive.Dispose() }
}

function Test-SafeDataDir([string]$Dir, $Paths) {
    # Barreira extra antes de apagar dados: nunca raiz/perfil/pastas conhecidas.
    $full = [IO.Path]::GetFullPath($Dir).TrimEnd('\')
    if ($full.Length -le 3) { return $false }
    foreach ($bad in @($env:USERPROFILE, $env:LOCALAPPDATA, $env:APPDATA, $env:SystemRoot, $env:ProgramFiles,
            [Environment]::GetFolderPath('MyDocuments'), [Environment]::GetFolderPath('Desktop'))) {
        if ($bad -and ($full -ieq ([IO.Path]::GetFullPath($bad).TrimEnd('\')))) { return $false }
    }
    $expected = [IO.Path]::GetFullPath($Paths.DataDir).TrimEnd('\')
    return ($full -ieq $expected)
}

# Remocao recursiva somente dentro das pastas do proprio app (raiz de binarios, raiz de dados) ou da
# pasta temporaria de trabalho do instalador. Resolve o caminho absoluto final antes de apagar.
function Remove-Safe([string]$Path, $Paths, [string]$Tmp) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    $ok = $false
    foreach ($root in @($Paths.InstallRoot, $Paths.DataRoot)) {
        $r = [IO.Path]::GetFullPath($root).TrimEnd('\')
        if ($r.Length -gt 3 -and (Split-Path -Leaf $r) -ieq 'CentralOportunidades' -and
            ($full -ieq $r -or $full.StartsWith($r + '\', [StringComparison]::OrdinalIgnoreCase))) { $ok = $true }
    }
    if ($Tmp) {
        $t = [IO.Path]::GetFullPath($Tmp).TrimEnd('\')
        if ((Split-Path -Leaf $t) -like 'central-oportunidades-*' -and ($full -ieq $t -or $full.StartsWith($t + '\', [StringComparison]::OrdinalIgnoreCase))) { $ok = $true }
    }
    if (-not $ok) { throw (New-InstallerError "Recusado por seguranca: '$full' esta fora das pastas do aplicativo; nada foi apagado." 1) }
    Remove-Item -LiteralPath $full -Recurse -Force
}

# Mover pastas pode falhar por instantes (antivirus/indexador segurando um arquivo recem-copiado).
function Move-WithRetry([string]$From, [string]$To) {
    for ($i = 1; $i -le 6; $i++) {
        try { Move-Item -LiteralPath $From -Destination $To -ErrorAction Stop; return }
        catch { if ($i -eq 6) { throw }; Start-Sleep -Milliseconds (400 * $i) }
    }
}

# ----------------------------------------------------- pre-requisitos

function Test-PortInUse([int]$Port) {
    $l = $null
    try {
        $l = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $Port)
        $l.Start(); return $false
    } catch { return $true } finally { if ($l) { try { $l.Stop() } catch { } } }
}

function Get-AppProcess($Paths) {
    Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($script:ExeName)) -ErrorAction SilentlyContinue | Where-Object {
        try { $_.Path -and [string]::Equals([IO.Path]::GetFullPath($_.Path), [IO.Path]::GetFullPath($Paths.Exe), [StringComparison]::OrdinalIgnoreCase) } catch { $false }
    }
}

function Assert-Prerequisites($Paths, [int]$Port, [bool]$CheckPort = $true) {
    $problems = New-Object System.Collections.Generic.List[string]
    if ($PSVersionTable.PSVersion -lt [version]'5.1') { $problems.Add("PowerShell $($PSVersionTable.PSVersion) e antigo. Atualize para o PowerShell 5.1 ou superior (Windows 10 ja inclui o 5.1).") }
    if (($PSVersionTable.PSEdition -eq 'Core') -and (-not $IsWindows)) { $problems.Add('Este instalador funciona apenas no Windows.') }
    elseif ([Environment]::OSVersion.Version.Major -lt 10) { $problems.Add('E necessario Windows 10 ou superior.') }
    $arch = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    if ($arch -eq 'ARM64') { Write-Warn 'Windows ARM64 detectado: o app e x64 e rodara por emulacao (nao testado).' }
    elseif ($arch -and $arch -ne 'AMD64') { $problems.Add("Arquitetura '$arch' nao suportada: o app e somente win-x64 (Windows de 64 bits).") }
    try {
        $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($Paths.InstallRoot))
        $freeMB = [math]::Floor($drive.AvailableFreeSpace / 1MB)
        if ($freeMB -lt $script:MinFreeMB) { $problems.Add("Pouco espaco em $($drive.Name): $freeMB MB livres, minimo $($script:MinFreeMB) MB. Libere espaco e tente novamente.") }
    } catch { Write-Warn 'Nao foi possivel medir o espaco livre em disco; prosseguindo.' }
    if ($CheckPort -and (Test-PortInUse $Port)) {
        $ours = @(Get-AppProcess $Paths).Count -gt 0
        if (-not $ours) { $problems.Add("A porta $Port (127.0.0.1) ja esta em uso por outro programa. Feche-o (veja: netstat -ano | findstr :$Port) ou use -Port <outra>.") }
    }
    if ($problems.Count -gt 0) {
        throw (New-InstallerError ("Requisitos nao atendidos:`n  - " + ($problems -join "`n  - ")) 2)
    }
}

# --------------------------------------------- tarefa agendada / processo

function Get-AppTask {
    if ($script:NoTask) { return $null }
    if (-not (Get-Command Get-ScheduledTask -ErrorAction SilentlyContinue)) { return $null }
    Get-ScheduledTask -TaskName $script:TaskName -ErrorAction SilentlyContinue
}

# Monta (sem registrar) a definicao da tarefa; separado para poder ser inspecionado nos testes.
function New-AppTaskDefinition($Paths, [int]$Port) {
    $q = { param($s) $s.Replace("'", "''") }
    $inner = "& '$(& $q $Paths.Exe)' '--data-dir' '$(& $q $Paths.DataDir)' '--port' '$Port'; exit `$LASTEXITCODE"
    $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $action = New-ScheduledTaskAction -Execute $psExe -Argument "-NoProfile -NonInteractive -WindowStyle Hidden -Command `"$inner`"" -WorkingDirectory $Paths.AppDir
    $user = "$env:USERDOMAIN\$env:USERNAME"
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable `
        -MultipleInstances IgnoreNew -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit (New-TimeSpan -Seconds 0)
    $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
    [pscustomobject]@{ Action = $action; Trigger = $trigger; Settings = $settings; Principal = $principal
        Description = 'Central de Oportunidades: inicia o servico local (127.0.0.1) no logon do usuario.' }
}

function Register-AppTask($Paths, [int]$Port) {
    $d = New-AppTaskDefinition $Paths $Port
    Register-ScheduledTask -TaskName $script:TaskName -Action $d.Action -Trigger $d.Trigger -Settings $d.Settings -Principal $d.Principal `
        -Description $d.Description -Force | Out-Null
}

function Stop-App($Paths) {
    if (Get-AppTask) { try { Stop-ScheduledTask -TaskName $script:TaskName -ErrorAction Stop } catch { } }
    $end = (Get-Date).AddSeconds(15)
    do {
        $procs = @(Get-AppProcess $Paths)
        foreach ($p in $procs) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
        if ($procs.Count -eq 0) { return }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $end)
    if (@(Get-AppProcess $Paths).Count -gt 0) { throw (New-InstallerError 'Nao foi possivel encerrar o app em execucao. Feche-o pelo Gerenciador de Tarefas (Opportunity.Api.exe) e tente novamente.' 1) }
}

function Start-App($Paths, [int]$Port) {
    if (@(Get-AppProcess $Paths).Count -gt 0) { return }
    if (Get-AppTask) { Start-ScheduledTask -TaskName $script:TaskName; return }
    Start-Process -FilePath $Paths.Exe -ArgumentList "--data-dir `"$($Paths.DataDir)`" --port $Port" -WorkingDirectory $Paths.AppDir -WindowStyle Hidden
}

# ----------------------------------------------------- backup / restauracao

function Backup-Database($Paths, [string]$Reason) {
    $db = Join-Path $Paths.DataDir 'central.db'
    if (-not (Test-Path -LiteralPath $db)) { return $null }
    $dest = Join-Path $Paths.BackupsDir ("{0}-{1}" -f (Get-Date -Format 'yyyyMMdd-HHmmss'), $Reason)
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
    foreach ($f in 'central.db', 'central.db-wal', 'central.db-shm') {
        $src = Join-Path $Paths.DataDir $f
        if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination $dest -Force }
    }
    return $dest
}
function Restore-Database($Paths, [string]$BackupDir) {
    $ts = Get-Date -Format 'yyyyMMdd-HHmmss'
    $db = Join-Path $Paths.DataDir 'central.db'
    if (Test-Path -LiteralPath $db) { Move-Item -LiteralPath $db -Destination "$db.failed-$ts" -Force }
    foreach ($f in 'central.db-wal', 'central.db-shm') { Remove-Item -LiteralPath (Join-Path $Paths.DataDir $f) -Force -ErrorAction SilentlyContinue }
    foreach ($f in 'central.db', 'central.db-wal', 'central.db-shm') {
        $src = Join-Path $BackupDir $f
        if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination $Paths.DataDir -Force }
    }
}

# ------------------------------------------------------- obtencao do pacote

function Get-ReleaseInfo([string]$Repo, [string]$Version) {
    Assert-RepoName $Repo
    $tag = $Version
    if ($Version -eq 'latest') {
        $headers = @{ 'User-Agent' = 'central-oportunidades-installer'; 'Accept' = 'application/vnd.github+json' }
        try { $tag = (Invoke-RestMethod -Uri "https://api.github.com/repos/$Repo/releases/latest" -Headers $headers -UseBasicParsing).tag_name }
        catch { throw (New-InstallerError "Nao foi possivel consultar a ultima release de $Repo ($($_.Exception.Message)). Verifique a internet/proxy, se o repositorio e publico e se existe uma release publicada. Voce tambem pode fixar -Version <tag>." 1) }
    }
    Assert-VersionString $tag
    $ver = $tag -replace '^[vV]', ''
    $asset = Get-AssetName $ver
    $base = "https://github.com/$Repo/releases/download/$tag"
    [pscustomobject]@{ Tag = $tag; Version = $ver; AssetName = $asset; ZipUrl = "$base/$asset"; SumsUrl = "$base/SHA256SUMS.txt" }
}

function Save-Download([string]$Url, [string]$Out) {
    if ($Url -notmatch '^https://') { throw (New-InstallerError "Recusado: download somente por HTTPS ($Url)." 1) }
    try {
        Invoke-WebRequest -Uri $Url -OutFile $Out -UseBasicParsing -Headers @{ 'User-Agent' = 'central-oportunidades-installer' }
    } catch {
        throw (New-InstallerError "Falha ao baixar $Url ($($_.Exception.Message)). Verifique a internet/proxy e se a release/asset existe com este nome exato." 1)
    }
}

# Prepara $Staging com os binarios verificados. Devolve @{ Version = ... }.
function Get-StagedPackage([hashtable]$Ctx, [string]$Tmp, [string]$Staging) {
    $zip = $null; $ver = 'local'
    if ($Ctx.FromLocal) {
        if (-not (Test-Path -LiteralPath $Ctx.FromLocal)) { throw (New-InstallerError "O caminho de -FromLocal nao existe: '$($Ctx.FromLocal)'. Informe o .zip da release (central-oportunidades-win-x64-<versao>.zip) ou uma pasta com $script:ExeName." 1) }
        $src = (Resolve-Path -LiteralPath $Ctx.FromLocal).Path
        if (Test-Path -LiteralPath $src -PathType Container) {
            if (-not (Test-Path -LiteralPath (Join-Path $src $script:ExeName))) { throw (New-InstallerError "A pasta '$src' nao contem $script:ExeName." 1) }
            Write-Warn 'Pasta local: nenhuma verificacao de hash aplicavel (uso para testes).'
            New-Item -ItemType Directory -Path $Staging -Force | Out-Null
            Copy-Item -Path (Join-Path $src '*') -Destination $Staging -Recurse -Force
            try { $pv = (Get-Item -LiteralPath (Join-Path $src $script:ExeName)).VersionInfo.ProductVersion; if ($pv) { $ver = ($pv -split '\+')[0] } } catch { }
            return @{ Version = $ver }
        }
        $zip = $src
        if ((Split-Path -Leaf $zip) -match '^central-oportunidades-win-x64-(.+)\.zip$') { $ver = $Matches[1] }
        $sums = Join-Path (Split-Path -Parent $zip) 'SHA256SUMS.txt'
        if (Test-Path -LiteralPath $sums) {
            $map = Read-SumsFile $sums; $name = Split-Path -Leaf $zip
            if (-not $map.ContainsKey($name)) { throw (New-InstallerError "SHA256SUMS.txt nao lista $name; recusado." 3) }
            Assert-FileSha256 $zip $map[$name] $name; Write-Ok "SHA256 conferido ($name)"
        } elseif (-not $Ctx.Sha256) { Write-Warn 'Zip local sem SHA256SUMS.txt ao lado e sem -Sha256: integridade NAO verificada.' }
    } else {
        $rel = Get-ReleaseInfo $Ctx.Repo $Ctx.Version
        $ver = $rel.Version
        Write-Step "Baixando $($rel.AssetName) ($($rel.Tag))"
        $zip = Join-Path $Tmp $rel.AssetName; $sums = Join-Path $Tmp 'SHA256SUMS.txt'
        Save-Download $rel.ZipUrl $zip
        Save-Download $rel.SumsUrl $sums
        $map = Read-SumsFile $sums
        if (-not $map.ContainsKey($rel.AssetName)) { throw (New-InstallerError "SHA256SUMS.txt da release nao lista $($rel.AssetName); recusado." 3) }
        Assert-FileSha256 $zip $map[$rel.AssetName] $rel.AssetName; Write-Ok 'SHA256 conferido com SHA256SUMS.txt da release'
    }
    if ($Ctx.Sha256) { Assert-FileSha256 $zip $Ctx.Sha256 'o zip (-Sha256 informado)'; Write-Ok 'SHA256 informado em -Sha256 conferido' }
    Write-Step 'Extraindo (com protecao contra zip-slip)'
    Expand-ZipSafe $zip $Staging
    if (-not (Test-Path -LiteralPath (Join-Path $Staging $script:ExeName))) { throw (New-InstallerError "O pacote nao contem $script:ExeName na raiz; recusado." 3) }
    if (-not (Test-Path -LiteralPath (Join-Path $Staging 'wwwroot\index.html'))) { Write-Warn 'O pacote nao contem wwwroot\index.html: a interface web nao sera servida (a API continua funcionando).' }
    return @{ Version = $ver }
}

# --------------------------------------------------- instalar / atualizar

function Invoke-Deploy([hashtable]$Ctx, [bool]$IsUpdate) {
    $paths = $Ctx.Paths; $port = $Ctx.Port
    $old = Read-Manifest $paths
    New-Item -ItemType Directory -Path $paths.InstallRoot -Force | Out-Null
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("central-oportunidades-" + [guid]::NewGuid().ToString('N'))
    $staging = Join-Path $paths.InstallRoot ('.staging-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp -Force | Out-Null
    try {
        $pkg = Get-StagedPackage $Ctx $tmp $staging
        if ($IsUpdate -and $old -and ($old.version -eq $pkg.Version) -and -not $Ctx.Force) {
            Write-Ok "Ja esta na versao $($pkg.Version). Use -Force para reinstalar."; return
        }
        Write-Step 'Parando o app (se estiver rodando)'
        Stop-App $paths

        $backup = $null; $hadOld = $false
        if (Test-Path -LiteralPath $paths.AppDir) {
            $backup = Backup-Database $paths 'pre-update'
            if ($backup) { Write-Ok "Backup do banco em $backup" }
            Remove-Safe $paths.OldDir $paths $tmp
            Move-WithRetry $paths.AppDir $paths.OldDir; $hadOld = $true
        }
        New-Item -ItemType Directory -Path $paths.DataDir -Force | Out-Null
        try { Move-WithRetry $staging $paths.AppDir }
        catch {
            if ($hadOld) { Move-WithRetry $paths.OldDir $paths.AppDir }
            throw (New-InstallerError "Falha ao colocar os novos arquivos em $($paths.AppDir): $($_.Exception.Message)" 1)
        }

        $manifest = @{ version = $pkg.Version; repo = $(if ($Ctx.Repo) { $Ctx.Repo } elseif ($old) { $old.repo } else { $null })
            port = $port; installedAt = $(if ($old -and $old.installedAt) { $old.installedAt } else { (Get-Date).ToString('o') }); updatedAt = (Get-Date).ToString('o') }
        Write-Manifest $paths $manifest

        if (-not $Ctx.SkipTask) {
            try { Register-AppTask $paths $port; Write-Ok 'Tarefa agendada registrada (inicia no logon deste usuario)' }
            catch { Write-Warn "Nao foi possivel registrar a tarefa agendada ($($_.Exception.Message)). O app NAO iniciara sozinho no logon; use 'Start' manualmente." }
        }
        if ($paths.Shortcut) {
            try { New-Item -ItemType Directory -Path (Split-Path -Parent $paths.Shortcut) -Force | Out-Null; [IO.File]::WriteAllText($paths.Shortcut, "[InternetShortcut]`r`nURL=http://127.0.0.1:$port/`r`n", [Text.Encoding]::ASCII) }
            catch { Write-Warn 'Nao foi possivel criar o atalho no Menu Iniciar.' }
        }

        if ($Ctx.NoStart) { Write-Warn 'Inicio ignorado (-NoStart); health check nao executado.' }
        else {
            Write-Step "Iniciando e aguardando http://127.0.0.1:$port/api/health (ate $($Ctx.HealthTimeoutSec)s)"
            Start-App $paths $port
            $h = Wait-Health $port $Ctx.HealthTimeoutSec
            if (-not $h) {
                if ($hadOld) {
                    Write-Warn 'A nova versao nao respondeu. Restaurando a versao anterior (rollback).'
                    Stop-App $paths
                    Remove-Safe $paths.AppDir $paths $tmp
                    Move-WithRetry $paths.OldDir $paths.AppDir
                    if ($backup) { Restore-Database $paths $backup }
                    if ($old) { $m = @{}; $old.PSObject.Properties | ForEach-Object { $m[$_.Name] = $_.Value }; Write-Manifest $paths $m }
                    Start-App $paths $port
                    $h2 = Wait-Health $port $Ctx.HealthTimeoutSec
                    $msg = if ($h2) { 'Rollback concluido: a versao anterior voltou a responder.' } else { 'Rollback concluido, mas a versao anterior tambem nao respondeu.' }
                    throw (New-InstallerError "$msg A atualizacao FALHOU. Logs: $($paths.LogsDir). Banco anterior preservado em $backup." 4)
                }
                throw (New-InstallerError "O app foi instalado mas nao respondeu em http://127.0.0.1:$port/api/health. Veja os logs em $($paths.LogsDir) e execute -Action Status. Os arquivos continuam instalados." 4)
            }
            Write-Ok "App respondendo (versao $($h.version))."
        }
        if ($hadOld -and (Test-Path -LiteralPath $paths.OldDir)) { try { Remove-Safe $paths.OldDir $paths $tmp } catch { Write-Warn "Nao foi possivel apagar a pasta antiga $($paths.OldDir): $($_.Exception.Message)" } }
        Write-Host "`nPronto. Abra: http://127.0.0.1:$port/  (atalho 'Central de Oportunidades' no Menu Iniciar)" -ForegroundColor Green
        Write-Host "Dados do usuario: $($paths.DataDir)"
    } finally {
        try { Remove-Safe $tmp $paths $tmp } catch { }
        try { Remove-Safe $staging $paths $tmp } catch { }
    }
}

# ---------------------------------------------------------------- remocao

function Invoke-Uninstall([hashtable]$Ctx, [bool]$DoRemoveData) {
    $paths = $Ctx.Paths; $tmp = $null
    Write-Step 'Parando o app'; Stop-App $paths
    if (Get-AppTask) { Unregister-ScheduledTask -TaskName $script:TaskName -Confirm:$false; Write-Ok 'Tarefa agendada removida' }
    if ($paths.Shortcut -and (Test-Path -LiteralPath $paths.Shortcut)) { Remove-Item -LiteralPath $paths.Shortcut -Force; Write-Ok 'Atalho removido' }
    if (Test-Path -LiteralPath $paths.InstallRoot) { Remove-Safe $paths.InstallRoot $paths $tmp; Write-Ok "Binarios removidos ($($paths.InstallRoot))" }
    if (-not (Test-Path -LiteralPath $paths.DataDir) -and -not (Test-Path -LiteralPath $paths.LogsDir)) { return }
    if (-not $DoRemoveData) {
        $DoRemoveData = Confirm-Choice "Apagar TAMBEM os dados do usuario em $($paths.DataRoot) (banco, backups e logs)? Isso e irreversivel."
    }
    if (-not $DoRemoveData) { Write-Ok "Dados PRESERVADOS em $($paths.DataRoot)"; return }
    if (-not (Test-SafeDataDir $paths.DataDir $paths)) { Write-Warn "Recusado por seguranca: $($paths.DataDir) nao e a pasta de dados esperada. Dados preservados."; return }
    Remove-Safe $paths.DataDir $paths $tmp
    Remove-Safe $paths.LogsDir $paths $tmp
    if ((Test-Path -LiteralPath $paths.DataRoot) -and -not (Get-ChildItem -LiteralPath $paths.DataRoot -Force)) { Remove-Item -LiteralPath $paths.DataRoot -Force }
    Write-Ok 'Dados do usuario apagados'
}

function Show-Status([hashtable]$Ctx) {
    $paths = $Ctx.Paths; $m = Read-Manifest $paths
    $installed = Test-Path -LiteralPath $paths.Exe
    Write-Host "Instalado        : $(if ($installed) { 'sim' } else { 'nao' })$(if ($m) { " (versao $($m.version))" })"
    Write-Host "Binarios         : $($paths.AppDir)"
    Write-Host "Dados            : $($paths.DataDir)"
    $t = Get-AppTask
    if ($t) { $i = Get-ScheduledTaskInfo -TaskName $script:TaskName -ErrorAction SilentlyContinue
        Write-Host "Tarefa agendada  : $($t.State) (ultima execucao: $(if ($i) { $i.LastRunTime } else { '?' }), resultado: $(if ($i) { $i.LastTaskResult } else { '?' }))" }
    else { Write-Host 'Tarefa agendada  : nao registrada' }
    $procs = @(Get-AppProcess $paths)
    Write-Host "Processo         : $(if ($procs.Count) { 'rodando (PID ' + ($procs.Id -join ',') + ')' } else { 'parado' })"
    $h = Test-Health $Ctx.Port 3
    if ($h) { Write-Host "Health check     : OK - versao $($h.version), iniciado em $($h.startedAt) -> http://127.0.0.1:$($Ctx.Port)/" -ForegroundColor Green; return $true }
    Write-Host "Health check     : sem resposta em http://127.0.0.1:$($Ctx.Port)/api/health" -ForegroundColor Yellow
    return $false
}

# ------------------------------------------------------------------- main
# (nao roda quando o arquivo e carregado por dot-source, ex.: nos testes)
if ($MyInvocation.InvocationName -ne '.') {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    $exitCode = 0
    try {
        # TLS 1.2 obrigatorio no Windows PowerShell 5.1 (que pode iniciar com TLS 1.0/SSL3).
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        $paths = Get-Paths
        $manifest = Read-Manifest $paths
        $effPort = if ($PSBoundParameters.ContainsKey('Port')) { $Port } elseif ($manifest -and $manifest.port) { [int]$manifest.port } else { $Port }
        $ctx = @{ Paths = $paths; Port = $effPort; Repo = $(if ($Repo) { $Repo } elseif ($manifest) { $manifest.repo } else { $null })
            Version = $Version; FromLocal = $FromLocal; Sha256 = $Sha256; Force = [bool]$Force; NoStart = [bool]$NoStart
            SkipTask = [bool]$SkipTask; HealthTimeoutSec = $HealthTimeoutSec }
        $installed = Test-Path -LiteralPath $paths.Exe

        switch ($Action) {
            { $_ -in 'Install', 'Update' } {
                if ($Action -eq 'Update' -and -not $installed) { throw (New-InstallerError 'A Central de Oportunidades nao esta instalada. Use -Action Install.' 1) }
                Assert-Prerequisites $paths $effPort
                $origem = if ($FromLocal) { "local: $FromLocal" } else { "GitHub: $($ctx.Repo) @ $Version" }
                Write-Step "$Action - origem $origem"
                Write-Host "    Binarios: $($paths.AppDir)`n    Dados   : $($paths.DataDir) (preservados)`n    Porta   : 127.0.0.1:$effPort"
                if ($Action -eq 'Install' -and $installed) { Write-Warn 'Ja instalado: sera reinstalado preservando os dados.' }
                if ($PSCmdlet.ShouldProcess($paths.AppDir, "$Action Central de Oportunidades")) { Invoke-Deploy $ctx ($Action -eq 'Update') }
            }
            'Stop' { if ($PSCmdlet.ShouldProcess($paths.AppDir, 'Parar o app')) { Stop-App $paths; Write-Ok 'App parado.' } }
            'Start' {
                if (-not $installed) { throw (New-InstallerError 'Nao instalado. Use -Action Install.' 1) }
                if ($PSCmdlet.ShouldProcess($paths.AppDir, 'Iniciar o app')) {
                    Start-App $paths $effPort
                    if (Wait-Health $effPort $HealthTimeoutSec) { Write-Ok "App em http://127.0.0.1:$effPort/" }
                    else { throw (New-InstallerError "Sem resposta no health check. Veja os logs em $($paths.LogsDir)." 4) }
                }
            }
            'Status' { if (-not (Show-Status $ctx)) { $exitCode = 1 } }
            'Uninstall' {
                Write-Step 'Desinstalar'
                Write-Host "    Remove: tarefa agendada, atalho e binarios ($($paths.InstallRoot))"
                Write-Host "    Dados ($($paths.DataDir)): $(if ($RemoveData) { 'SERAO APAGADOS (-RemoveData)' } else { 'preservados, salvo se voce confirmar' })"
                if ($PSCmdlet.ShouldProcess($paths.InstallRoot, 'Desinstalar Central de Oportunidades')) {
                    if ($RemoveData -and -not $PSCmdlet.ShouldProcess($paths.DataDir, 'APAGAR dados do usuario')) { $RemoveData = $false }
                    Invoke-Uninstall $ctx ([bool]$RemoveData)
                }
            }
        }
    } catch {
        $exitCode = if ($_.Exception.Data.Contains('ExitCode')) { [int]$_.Exception.Data['ExitCode'] } else { 1 }
        Write-Host "`nERRO: $($_.Exception.Message)" -ForegroundColor Red
    }
    exit $exitCode
}
