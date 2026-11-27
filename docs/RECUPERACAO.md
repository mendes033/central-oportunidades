# Recuperação de falhas

> **Não testado.** Os procedimentos abaixo seguem o que o instalador (`install/install.ps1`) faz e o que o plano/contrato prevê, mas **nenhum foi exercitado em máquina real** (ver [INSTALACAO.md](INSTALACAO.md#o-que-ainda-não-foi-testado)). Faça uma cópia da pasta de dados antes de qualquer restauração manual.

Caminhos usados abaixo (PowerShell):

```powershell
$app  = "$env:LOCALAPPDATA\Programs\CentralOportunidades"
$data = "$env:LOCALAPPDATA\CentralOportunidades\data"
```

## 1. Diagnóstico rápido

```powershell
./install.ps1 -Action Status
```

Mostra: instalado e versão, estado da Tarefa Agendada (última execução e resultado), processo `Opportunity.Api` e resposta de `http://127.0.0.1:47831/api/health`. Sem o script: `Invoke-RestMethod http://127.0.0.1:47831/api/health`.

## 2. O app não abre / não respondeu

1. Veja o estado: `Get-ScheduledTask CentralOportunidades | Get-ScheduledTaskInfo`.
2. Reinicie pelo instalador: `./install.ps1 -Action Stop` e depois `-Action Start` (o `Start` aguarda o health check e informa a pasta de logs se falhar).
3. Ou direto na tarefa: `Stop-ScheduledTask CentralOportunidades; Start-ScheduledTask CentralOportunidades`.
4. Leia os logs: `Get-ChildItem "$env:LOCALAPPDATA\CentralOportunidades\logs" | Sort LastWriteTime -Desc | Select -First 3` e `Get-Content <arquivo> -Tail 100`. Os logs não devem conter chaves de API (requisito); se encontrar uma, trate-a como vazada e troque-a no provedor.
5. Porta ocupada por outro programa: `netstat -ano | findstr :47831`; feche o programa ou reinstale com `-Port <outra>`.
6. Tarefa inexistente (por exemplo, política da empresa impediu o registro): rode `./install.ps1 -Action Install -Force` (reinstala preservando dados); se o registro falhar de novo o instalador avisa e o app só inicia manualmente por `-Action Start`.

A tarefa foi configurada para reiniciar o app até 3 vezes (1 min de intervalo) se ele falhar; falhas persistentes exigem olhar os logs. O app inicia **no logon** do usuário; com o PC ligado e ninguém logado, as buscas agendadas não rodam.

## 3. Reiniciou ou desligou durante uma busca

Por desenho (plano, etapa 2, e contrato): o agendador persiste no SQLite, mantém **no máximo uma execução pendente por perfil** e impede execução duplicada do mesmo perfil; ao subir, recupera pendências sem repetir todas as buscas perdidas nem duplicar resultados (deduplicação por identificador da fonte). `POST /api/profiles/{id}/run` devolve a execução ativa (`alreadyActive: true`) em vez de criar outra. Verifique na interface a última execução/status do perfil; use "buscar agora" se desejar. **Esse comportamento é requisito do servidor e não foi verificado por quem escreveu este documento.**

Observação: o instalador encerra o app à força (`Stop-Process`), sem desligamento limpo; uma execução em andamento é interrompida e deve ser retomada pelo mecanismo acima.

## 4. Backups do banco

- **Automático na atualização:** antes de trocar binários, o instalador copia `central.db` (e `-wal`/`-shm`, se existirem) para `$data\backups\<aaaammdd-hhmmss>-pre-update\`. Esses backups **não são apagados automaticamente**.
- **Sob demanda:** `POST /api/maintenance/backup` devolve o caminho do backup (formato e local definidos pela API; confirme no retorno). Exemplo: `Invoke-RestMethod -Method Post -Uri http://127.0.0.1:47831/api/maintenance/backup -Headers @{ 'X-Central' = '1' }`.
- **Manual:** pare o app (`-Action Stop`) e copie `central.db*` de `$data`. Com o app rodando, copiar só `central.db` pode perder dados que ainda estão no `-wal`; prefira parar antes ou usar o endpoint.

## 5. Restaurar o banco

```powershell
./install.ps1 -Action Stop
$backup = "$data\backups\<pasta-do-backup>"          # a pasta escolhida
Move-Item "$data\central.db" "$data\central.db.antes-restauracao" -Force   # guarda o atual
Remove-Item "$data\central.db-wal","$data\central.db-shm" -ErrorAction SilentlyContinue
Copy-Item "$backup\central.db*" $data
./install.ps1 -Action Start
```

Depois de restaurar, confira perfis e anúncios na interface. Se o backup for de uma versão **mais antiga** do app que o atual, o app deve migrar o banco ao subir (requisito); se for de uma versão **mais nova**, não restaure sem antes instalar essa versão.

Segredos: chaves em DPAPI só abrem no mesmo usuário Windows e na mesma máquina. Restaurando em outro PC/usuário, **reinforme as chaves** em Configurações.

## 6. Atualização falhou

O `Update` faz sozinho: backup do banco, troca de binários, health check; se o health check reprovar, volta os binários anteriores, **restaura o banco do backup** (o banco falho fica como `central.db.failed-<data>`) e sai com código 4. Mensagem final diz se a versão anterior voltou a responder. Se precisar fazer à mão: `$app\app.old` pode conter a versão anterior (removida após sucesso); restaure o banco como na seção 5.

Se `Update` abortou por integridade (código 3), nada foi instalado; baixe de novo ou revise a release (ver [SEGURANCA.md](SEGURANCA.md)).

## 7. Reinstalar sem perder dados

`./install.ps1 -Action Install -Repo <OWNER>/<REPO> -Version <TAG>` sobre uma instalação existente reinstala os binários e **mantém** `%LOCALAPPDATA%\CentralOportunidades\data`.

## 8. Remover tudo

```powershell
./install.ps1 -Action Uninstall                # preserva dados
./install.ps1 -Action Uninstall -RemoveData    # apaga também dados, logs e backups (irreversível)
```

Se o instalador não estiver mais disponível: `Unregister-ScheduledTask CentralOportunidades -Confirm:$false`, apague `$app` e o atalho `Central de Oportunidades.url` do Menu Iniciar; a pasta `$data` só deve ser apagada se você quiser perder os dados.

## 9. Falhas parciais esperadas (não são defeito)

Pelo contrato/plano, fonte, pesquisa de preços, IA ou rota podem falhar isoladamente: a execução termina como `partial`, o status por fonte mostra `unavailable`/`error` com mensagem, resultados existentes **não são apagados**, e custos desconhecidos aparecem como "desconhecido" (nunca zero). Falhas de provedor de IA (modelo indisponível, chave inválida, cota) aparecem com provedor e modelo; corrija em Configurações e use "reanalisar".
