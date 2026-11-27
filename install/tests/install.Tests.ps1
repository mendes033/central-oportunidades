#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
# Testes do instalador (Pester 5). Rodar: Invoke-Pester install/tests
# Os testes de integracao executam install.ps1 em um processo filho, com LOCALAPPDATA/APPDATA
# apontando para uma pasta temporaria, -SkipTask (nao tocam na tarefa agendada real) e um
# "Opportunity.Api.exe" falso (copia do ping.exe). Nada e escrito fora da pasta temporaria.

BeforeAll {
    $script:Installer = Join-Path $PSScriptRoot '..\install.ps1'
    . $script:Installer   # dot-source: define as funcoes sem executar o main
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    function New-TestZip([string]$Dir, [string]$Version, [switch]$Tamper, [switch]$Slip) {
        # Cria <Dir>\central-oportunidades-win-x64-<Version>.zip + SHA256SUMS.txt
        $pkg = Join-Path $Dir "pkg-$Version"
        New-Item -ItemType Directory -Path $pkg -Force | Out-Null
        Copy-Item (Join-Path $env:SystemRoot 'System32\PING.EXE') (Join-Path $pkg 'Opportunity.Api.exe')
        Set-Content (Join-Path $pkg 'VERSION.txt') $Version
        New-Item -ItemType Directory (Join-Path $pkg 'wwwroot') -Force | Out-Null
        Set-Content (Join-Path $pkg 'wwwroot\index.html') '<html></html>'
        $name = "central-oportunidades-win-x64-$Version.zip"
        $zip = Join-Path $Dir $name
        [IO.Compression.ZipFile]::CreateFromDirectory($pkg, $zip)
        if ($Slip) {
            $a = [IO.Compression.ZipFile]::Open($zip, 'Update')
            $w = New-Object IO.StreamWriter($a.CreateEntry('../evil.txt').Open()); $w.Write('x'); $w.Dispose(); $a.Dispose()
        }
        $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
        if ($Tamper) { $hash = ('0' * 64) }
        Set-Content (Join-Path $Dir 'SHA256SUMS.txt') "$hash  $name" -Encoding ASCII
        return $zip
    }

    function Invoke-Installer {
        # Roda install.ps1 em processo filho; devolve o exit code.
        $hostExe = (Get-Process -Id $PID).Path
        # porta propria dos testes, para nao colidir com um app real rodando em 47831
        $out = & $hostExe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $script:Installer -Port 47851 @args 2>&1
        $code = $LASTEXITCODE
        # diagnostico opcional: CO_TEST_LOG=<arquivo> anexa a saida de cada execucao
        if ($env:CO_TEST_LOG) { Add-Content -LiteralPath $env:CO_TEST_LOG -Value (("--- exit=$code args=$($args -join ' ')"), ($out | Out-String)) }
        return $code
    }
}

Describe 'Validacao de entradas' {
    It 'recusa o placeholder OWNER/REPO entre sinais de menor/maior' { { Assert-RepoName '<OWNER>/<REPO>' } | Should -Throw }
    It 'recusa repo vazio ou malformado' {
        { Assert-RepoName '' } | Should -Throw
        { Assert-RepoName 'sem-barra' } | Should -Throw
        { Assert-RepoName 'a/b/c' } | Should -Throw
        { Assert-RepoName 'a/b;rm' } | Should -Throw
    }
    It 'aceita dono/repo valido' { { Assert-RepoName 'fulano/central-oportunidades' } | Should -Not -Throw }
    It 'valida tags' {
        { Assert-VersionString 'v1.2.3' } | Should -Not -Throw
        { Assert-VersionString '1.2.3-rc.1' } | Should -Not -Throw
        { Assert-VersionString '../x' } | Should -Throw
        { Assert-VersionString 'v1/2' } | Should -Throw
    }
    It 'monta o nome do asset esperado' { Get-AssetName '0.1.0' | Should -Be 'central-oportunidades-win-x64-0.1.0.zip' }
    It 'detecta porta ocupada' {
        $l = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0); $l.Start()
        try { Test-PortInUse ($l.LocalEndpoint.Port) | Should -BeTrue } finally { $l.Stop() }
    }
}

Describe 'SHA256SUMS e integridade' {
    BeforeAll { $script:T = Join-Path ([IO.Path]::GetTempPath()) ("co-unit-" + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory $script:T | Out-Null }
    AfterAll { Remove-Item $script:T -Recurse -Force -ErrorAction SilentlyContinue }
    It 'le formato sha256sum (com e sem asterisco)' {
        $h1 = 'a' * 64; $h2 = 'B' * 64
        Set-Content (Join-Path $script:T 'S.txt') @("$h1  um.zip", "$h2 *dois.zip", 'lixo') -Encoding ASCII
        $m = Read-SumsFile (Join-Path $script:T 'S.txt')
        $m['um.zip'] | Should -Be $h1
        $m['dois.zip'] | Should -Be ('b' * 64)
        $m.Count | Should -Be 2
    }
    It 'falha com codigo 3 quando o hash difere' {
        $f = Join-Path $script:T 'f.bin'; Set-Content $f 'conteudo'
        $err = $null
        try { Assert-FileSha256 $f ('0' * 64) 'f.bin' } catch { $err = $_ }
        $err | Should -Not -BeNullOrEmpty
        $err.Exception.Data['ExitCode'] | Should -Be 3
    }
    It 'passa quando o hash confere (case-insensitive)' {
        $f = Join-Path $script:T 'g.bin'; Set-Content $f 'conteudo'
        $h = (Get-FileHash $f -Algorithm SHA256).Hash
        { Assert-FileSha256 $f $h 'g.bin' } | Should -Not -Throw
        { Assert-FileSha256 $f $h.ToLower() 'g.bin' } | Should -Not -Throw
    }
}

Describe 'Expand-ZipSafe' {
    BeforeAll { $script:T = Join-Path ([IO.Path]::GetTempPath()) ("co-zip-" + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory $script:T | Out-Null }
    AfterAll { Remove-Item $script:T -Recurse -Force -ErrorAction SilentlyContinue }
    It 'extrai um zip normal' {
        $zip = New-TestZip $script:T '1.0.0'
        Expand-ZipSafe $zip (Join-Path $script:T 'out-ok')
        Test-Path (Join-Path $script:T 'out-ok\Opportunity.Api.exe') | Should -BeTrue
    }
    It 'bloqueia zip-slip e nao escreve fora do destino' {
        $d = Join-Path $script:T 'slip'; New-Item -ItemType Directory $d | Out-Null
        $zip = New-TestZip $d '9.9.9' -Slip
        { Expand-ZipSafe $zip (Join-Path $d 'out') } | Should -Throw
        Test-Path (Join-Path $d 'evil.txt') | Should -BeFalse
    }
}

Describe 'Test-SafeDataDir' {
    It 'aceita somente a pasta de dados esperada' {
        $p = Get-Paths
        Test-SafeDataDir $p.DataDir $p | Should -BeTrue
        Test-SafeDataDir $env:USERPROFILE $p | Should -BeFalse
        Test-SafeDataDir 'C:\' $p | Should -BeFalse
        Test-SafeDataDir $env:LOCALAPPDATA $p | Should -BeFalse
        Test-SafeDataDir (Join-Path $env:USERPROFILE 'Documents') $p | Should -BeFalse
    }
}

Describe 'Remove-Safe' {
    BeforeAll { $script:T = Join-Path ([IO.Path]::GetTempPath()) ("co-rs-" + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory $script:T | Out-Null }
    AfterAll { Remove-Item $script:T -Recurse -Force -ErrorAction SilentlyContinue }
    It 'apaga dentro da raiz do app e recusa fora dela' {
        $p = @{ InstallRoot = (Join-Path $script:T 'Programs\CentralOportunidades'); DataRoot = (Join-Path $script:T 'CentralOportunidades') }
        $in = Join-Path $p.InstallRoot 'app'; New-Item -ItemType Directory $in -Force | Out-Null
        $out = Join-Path $script:T 'fora'; New-Item -ItemType Directory $out -Force | Out-Null
        { Remove-Safe $out $p $null } | Should -Throw
        Test-Path $out | Should -BeTrue
        { Remove-Safe (Join-Path $in '..\..\..\fora') $p $null } | Should -Throw
        Test-Path $out | Should -BeTrue
        Remove-Safe $in $p $null
        Test-Path $in | Should -BeFalse
    }
    It 'recusa pasta irma com o mesmo prefixo (CentralOportunidadesX)' {
        $p = @{ InstallRoot = (Join-Path $script:T 'P2\CentralOportunidades'); DataRoot = (Join-Path $script:T 'D2\CentralOportunidades') }
        $irma = Join-Path $script:T 'P2\CentralOportunidadesX'; New-Item -ItemType Directory $irma, $p.InstallRoot -Force | Out-Null
        { Remove-Safe $irma $p $null } | Should -Throw
        Test-Path $irma | Should -BeTrue
    }
    It 'recusa raiz cujo nome nao e CentralOportunidades' {
        $p = @{ InstallRoot = (Join-Path $script:T 'Outra'); DataRoot = (Join-Path $script:T 'Outra2') }
        New-Item -ItemType Directory $p.InstallRoot -Force | Out-Null
        { Remove-Safe $p.InstallRoot $p $null } | Should -Throw
        Test-Path $p.InstallRoot | Should -BeTrue
    }
}

Describe 'Save-Download' {
    It 'recusa http:// (somente HTTPS)' {
        $err = $null; try { Save-Download 'http://exemplo.invalido/x.zip' (Join-Path ([IO.Path]::GetTempPath()) 'nao-deve-existir.zip') } catch { $err = $_ }
        $err | Should -Not -BeNullOrEmpty
        $err.Exception.Message | Should -BeLike '*HTTPS*'
    }
}

Describe 'Tarefa agendada (definicao, sem registrar)' {
    BeforeAll {
        $script:TD = Join-Path ([IO.Path]::GetTempPath()) ("co-task-" + [guid]::NewGuid().ToString('N'))
        $script:Odd = Join-Path $script:TD "Usu$([char]0xE1)rio A$([char]0xE7)a$([char]0xED) O'Brien\Local"
        $script:Pt = @{ Exe = (Join-Path $script:Odd 'Programs\CentralOportunidades\app\Opportunity.Api.exe')
            AppDir = (Join-Path $script:Odd 'Programs\CentralOportunidades\app'); DataDir = (Join-Path $script:Odd 'CentralOportunidades\data') }
        $script:Def = New-AppTaskDefinition $script:Pt 47831
    }
    It 'dispara no logon do usuario atual' {
        $script:Def.Trigger.CimClass.CimClassName | Should -Be 'MSFT_TaskLogonTrigger'
        $script:Def.Trigger.UserId | Should -Be "$env:USERDOMAIN\$env:USERNAME"
    }
    It 'roda sem privilegios elevados, como o usuario interativo' {
        $script:Def.Principal.RunLevel | Should -Be 'Limited'
        $script:Def.Principal.LogonType | Should -Be 'Interactive'
        $script:Def.Principal.UserId | Should -Be "$env:USERDOMAIN\$env:USERNAME"
    }
    It 'reinicia em falha (3x/1 min), uma instancia, sem limite de duracao' {
        $s = $script:Def.Settings
        $s.RestartCount | Should -Be 3
        $s.RestartInterval | Should -Be 'PT1M'
        $s.ExecutionTimeLimit | Should -Be 'PT0S'
        $s.MultipleInstances | Should -Be 'IgnoreNew'
        $s.DisallowStartIfOnBatteries | Should -BeFalse
        $s.StopIfGoingOnBatteries | Should -BeFalse
    }
    It 'acao: powershell oculto, diretorio de trabalho = pasta do app, aspas escapadas' {
        $a = $script:Def.Action
        $a.Execute | Should -Match 'WindowsPowerShell\\v1\.0\\powershell\.exe$'
        $a.WorkingDirectory | Should -Be $script:Pt.AppDir
        $a.Arguments | Should -Match '-WindowStyle Hidden'
        # o apostrofo do caminho e duplicado dentro do literal entre aspas simples do PowerShell
        $a.Arguments | Should -BeLike "*O''Brien*"
        $a.Arguments | Should -BeLike "*'--port' '47831'*"
    }
}

Describe 'Obtencao remota (Save-Download simulado)' {
    BeforeAll {
        $script:T = Join-Path ([IO.Path]::GetTempPath()) ("co-rem-" + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory $script:T | Out-Null
        $script:Pkg = New-TestZip $script:T '0.3.0'
        $script:Ctx = @{ Repo = 'fulano/central-oportunidades'; Version = 'v0.3.0'; FromLocal = $null; Sha256 = $null }
    }
    AfterAll { Remove-Item $script:T -Recurse -Force -ErrorAction SilentlyContinue }
    It 'baixa, confere o SHA256 e extrai' {
        Mock Save-Download { if ($Url -like '*SHA256SUMS.txt') { Copy-Item (Join-Path $script:T 'SHA256SUMS.txt') $Out } else { Copy-Item $script:Pkg $Out } }
        $tmp = Join-Path $script:T 't1'; New-Item -ItemType Directory $tmp | Out-Null
        $r = Get-StagedPackage $script:Ctx $tmp (Join-Path $script:T 's1')
        $r.Version | Should -Be '0.3.0'
        Test-Path (Join-Path $script:T 's1\Opportunity.Api.exe') | Should -BeTrue
        Should -Invoke Save-Download -Times 2 -Exactly
    }
    It 'recusa (codigo 3) quando o zip baixado nao confere com o SHA256SUMS e nao extrai' {
        Mock Save-Download { if ($Url -like '*SHA256SUMS.txt') { Copy-Item (Join-Path $script:T 'SHA256SUMS.txt') $Out } else { Set-Content $Out 'zip adulterado' } }
        $tmp = Join-Path $script:T 't2'; New-Item -ItemType Directory $tmp | Out-Null
        $err = $null; try { Get-StagedPackage $script:Ctx $tmp (Join-Path $script:T 's2') } catch { $err = $_ }
        $err.Exception.Data['ExitCode'] | Should -Be 3
        Test-Path (Join-Path $script:T 's2') | Should -BeFalse
    }
    It 'recusa (codigo 3) quando o SHA256SUMS nao lista o asset' {
        Mock Save-Download { if ($Url -like '*SHA256SUMS.txt') { Set-Content $Out (('a' * 64) + '  outro.zip') } else { Copy-Item $script:Pkg $Out } }
        $tmp = Join-Path $script:T 't3'; New-Item -ItemType Directory $tmp | Out-Null
        $err = $null; try { Get-StagedPackage $script:Ctx $tmp (Join-Path $script:T 's3') } catch { $err = $_ }
        $err.Exception.Data['ExitCode'] | Should -Be 3
    }
    It 'monta as URLs do release a partir de repo e tag' {
        $r = Get-ReleaseInfo 'fulano/central-oportunidades' 'v0.3.0'
        $r.ZipUrl | Should -Be 'https://github.com/fulano/central-oportunidades/releases/download/v0.3.0/central-oportunidades-win-x64-0.3.0.zip'
        $r.SumsUrl | Should -Be 'https://github.com/fulano/central-oportunidades/releases/download/v0.3.0/SHA256SUMS.txt'
    }
}

Describe 'Arquivo do instalador' {
    It 'nao contem caracteres fora de ASCII (seguro para o PowerShell 5.1 sem BOM)' {
        $bytes = [IO.File]::ReadAllBytes($script:Installer)
        ($bytes | Where-Object { $_ -gt 127 }).Count | Should -Be 0
    }
}

Describe 'Instalador (integracao, processo filho)' -Tag 'Integration' {
    BeforeAll {
        $script:Env0 = @{ L = $env:LOCALAPPDATA; A = $env:APPDATA }
        $script:Root = Join-Path ([IO.Path]::GetTempPath()) ("co-int-" + [guid]::NewGuid().ToString('N'))
        $script:Src = Join-Path $script:Root 'src'
    }
    BeforeEach {
        Remove-Item $script:Root -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory (Join-Path $script:Root 'local'), (Join-Path $script:Root 'roaming'), $script:Src -Force | Out-Null
        $env:LOCALAPPDATA = Join-Path $script:Root 'local'
        $env:APPDATA = Join-Path $script:Root 'roaming'
        $script:App = Join-Path $env:LOCALAPPDATA 'Programs\CentralOportunidades'
        $script:Data = Join-Path $env:LOCALAPPDATA 'CentralOportunidades\data'
    }
    AfterAll {
        $env:LOCALAPPDATA = $script:Env0.L; $env:APPDATA = $script:Env0.A
        Remove-Item $script:Root -Recurse -Force -ErrorAction SilentlyContinue
    }

    It '-WhatIf nao cria nada' {
        $zip = New-TestZip $script:Src '1.0.0'
        Invoke-Installer -FromLocal $zip -SkipTask -NoStart -WhatIf | Should -Be 0
        Test-Path $script:App | Should -BeFalse
        Test-Path $script:Data | Should -BeFalse
    }
    It 'instala de zip local com SHA256 valido' {
        $zip = New-TestZip $script:Src '1.0.0'
        Invoke-Installer -FromLocal $zip -SkipTask -NoStart | Should -Be 0
        Test-Path (Join-Path $script:App 'app\Opportunity.Api.exe') | Should -BeTrue
        (Get-Content (Join-Path $script:App 'install.json') -Raw | ConvertFrom-Json).version | Should -Be '1.0.0'
        Test-Path $script:Data | Should -BeTrue
    }
    It 'recusa zip com SHA256 diferente (exit 3) e nao instala' {
        $zip = New-TestZip $script:Src '1.0.0' -Tamper
        Invoke-Installer -FromLocal $zip -SkipTask -NoStart | Should -Be 3
        Test-Path (Join-Path $script:App 'app') | Should -BeFalse
    }
    It 'recusa -Sha256 divergente (exit 3)' {
        $zip = New-TestZip $script:Src '1.0.0'
        Invoke-Installer -FromLocal $zip -SkipTask -NoStart -Sha256 ('1' * 64) | Should -Be 3
        Test-Path (Join-Path $script:App 'app') | Should -BeFalse
    }
    It 'recusa zip com entrada zip-slip (exit 3)' {
        $zip = New-TestZip $script:Src '1.0.0' -Slip
        Invoke-Installer -FromLocal $zip -SkipTask -NoStart | Should -Be 3
        Test-Path (Join-Path $script:App 'app') | Should -BeFalse
    }
    It 'sem -Repo e sem -FromLocal falha com mensagem (exit 1)' {
        Invoke-Installer -SkipTask -NoStart | Should -Be 1
    }
    It 'reinstalar preserva os dados do usuario' {
        $zip = New-TestZip $script:Src '1.0.0'
        Invoke-Installer -FromLocal $zip -SkipTask -NoStart | Should -Be 0
        Set-Content (Join-Path $script:Data 'central.db') 'dados-do-usuario'
        Invoke-Installer -FromLocal $zip -SkipTask -NoStart | Should -Be 0
        Get-Content (Join-Path $script:Data 'central.db') | Should -Be 'dados-do-usuario'
    }
    It 'Update sem instalacao previa falha (exit 1)' {
        $zip = New-TestZip $script:Src '1.0.0'
        Invoke-Installer -Action Update -FromLocal $zip -SkipTask -NoStart | Should -Be 1
    }
    It 'Update preserva dados, faz backup do banco e troca a versao' {
        $d1 = Join-Path $script:Src 'v1'; $d2 = Join-Path $script:Src 'v2'
        New-Item -ItemType Directory $d1, $d2 | Out-Null
        $z1 = New-TestZip $d1 '1.0.0'; $z2 = New-TestZip $d2 '2.0.0'
        Invoke-Installer -FromLocal $z1 -SkipTask -NoStart | Should -Be 0
        Set-Content (Join-Path $script:Data 'central.db') 'v1-dados'
        Invoke-Installer -Action Update -FromLocal $z2 -SkipTask -NoStart | Should -Be 0
        (Get-Content (Join-Path $script:App 'app\VERSION.txt')) | Should -Be '2.0.0'
        Get-Content (Join-Path $script:Data 'central.db') | Should -Be 'v1-dados'
        $b = Get-ChildItem (Join-Path $script:Data 'backups') -Recurse -Filter central.db
        $b.Count | Should -Be 1
        Get-Content $b[0].FullName | Should -Be 'v1-dados'
    }
    It 'rollback: se a nova versao nao responde no health check, volta a anterior (exit 4)' {
        $d1 = Join-Path $script:Src 'v1'; $d2 = Join-Path $script:Src 'v2'
        New-Item -ItemType Directory $d1, $d2 | Out-Null
        $z1 = New-TestZip $d1 '1.0.0'; $z2 = New-TestZip $d2 '2.0.0'
        Invoke-Installer -FromLocal $z1 -SkipTask -NoStart | Should -Be 0
        Set-Content (Join-Path $script:Data 'central.db') 'v1-dados'
        # o exe falso (ping.exe) encerra na hora e nunca atende /api/health
        Invoke-Installer -Action Update -FromLocal $z2 -SkipTask -HealthTimeoutSec 2 | Should -Be 4
        (Get-Content (Join-Path $script:App 'app\VERSION.txt')) | Should -Be '1.0.0'
        (Get-Content (Join-Path $script:App 'install.json') -Raw | ConvertFrom-Json).version | Should -Be '1.0.0'
        Get-Content (Join-Path $script:Data 'central.db') | Should -Be 'v1-dados'
    }
    It 'Uninstall sem -RemoveData (nao interativo) preserva os dados' {
        $zip = New-TestZip $script:Src '1.0.0'
        Invoke-Installer -FromLocal $zip -SkipTask -NoStart | Should -Be 0
        Set-Content (Join-Path $script:Data 'central.db') 'meus-dados'
        Invoke-Installer -Action Uninstall -SkipTask | Should -Be 0
        Test-Path $script:App | Should -BeFalse
        Get-Content (Join-Path $script:Data 'central.db') | Should -Be 'meus-dados'
    }
    It 'Uninstall -WhatIf -RemoveData nao apaga nada' {
        $zip = New-TestZip $script:Src '1.0.0'
        Invoke-Installer -FromLocal $zip -SkipTask -NoStart | Should -Be 0
        Set-Content (Join-Path $script:Data 'central.db') 'meus-dados'
        Invoke-Installer -Action Uninstall -RemoveData -SkipTask -WhatIf | Should -Be 0
        Test-Path (Join-Path $script:App 'app') | Should -BeTrue
        Test-Path (Join-Path $script:Data 'central.db') | Should -BeTrue
    }
    It 'Uninstall -RemoveData apaga binarios e dados' {
        $zip = New-TestZip $script:Src '1.0.0'
        Invoke-Installer -FromLocal $zip -SkipTask -NoStart | Should -Be 0
        Set-Content (Join-Path $script:Data 'central.db') 'meus-dados'
        Invoke-Installer -Action Uninstall -RemoveData -SkipTask | Should -Be 0
        Test-Path $script:App | Should -BeFalse
        Test-Path $script:Data | Should -BeFalse
    }
    It 'Status sem instalacao e sem app respondendo devolve exit 1' {
        Invoke-Installer -Action Status -SkipTask | Should -Be 1
    }
}
