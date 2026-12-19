# Testes automatizados (CryptoRtd)

Testes persistentes em .NET Framework 4.8, determinísticos/offline por padrão, para:

- `config.json` (ausente, JSON inválido, tipos errados, chaves desconhecidas, chaves duplicadas inclusive só diferindo por caixa em qualquer nível → aviso + defaults, `log.level`, `log.levels` com curingas/case-insensitive/especificidade/loggers de produção incluindo `HistoryUdf` sem aviso falso, `log.directory`, `log.nlogConfig` inválido/ausente/sem `FileTarget`/válido, `binance.apiKey`/`secret`, `historyRefreshSec`, configuração exclusivamente por `config.json` sem leitura de variáveis de ambiente pelo código);
- `RtdLog` (overrides, avisos mesmo com `Off`, `LogFile` refletindo `FileTarget` externo, `Shutdown()` + reinit no mesmo processo sem perder logs);
- UDFs `CRYPTORTD_HISTORY` (não volátil) e `CRYPTORTD_HISTORY_VOLATILE` (volátil): metadados `Name`/`IsVolatile`, validação de argumentos/limites/erros `ExcelError`, matriz `object[,]` com header/colunas/tipos em pt-BR, matriz >255 chars, cache/cooldown por `historyRefreshSec`, single-flight concorrente, múltiplas chaves, erro cacheado curto, backoff de rate limit e refresh explícito do não volátil;
- regressões principais: cultura Coinbase/decimal em pt-BR, futuros (`@bookTicker` legado + top-of-book `depth5@500ms`, `SETTLE_PRICE=P`, campos ausentes/inválidos, depth/candle, frames de erro/close/desconhecido → `ERROR: subscribe failed`, coalescência de rajadas no `RawWebSocketClient`), payloads parciais spot e `BINANCE_24H`, validação de servidor/aliases/símbolos Unicode, reutilização de `TopicId`, deduplicação spot (F1), símbolo inexistente spot/futuros, histórico RTD escalar, `DRIFT` periódico/erro não permanente (servidor HTTP local), `RtdLog.AutoClose`/Shutdown+reinit, `BaseSocket.Dispose` não bloqueante com `Connect` em voo, WebSocket start/restart/disconnect/close remoto/timeout de conexão, vendor `Dispose` sem reconexão, reconexão spot com backoff/limite/falha terminal/shutdown/C-01 (fake + servidor WebSocket local, inclusive close durante Connect), stream silencioso válido spot/futuros permanece `<?>` sem falso ERROR, frames de erro/deserialização, `SymbolValidation` timeout/retry/cache LRU/clear, UDF BuildTable invariante/malformado/limites fracionários/HTTP loopback(status/Retry-After/timeout), NLog wrappers/relativos/fallback/aliases/writer/throttle, config edges/locked/diretório, sample estrutural/visual e instalador estático, Coinbase lazy/idle-disconnect+reconnect repetido e corrida determinística de subscribe durante o disconnect ocioso (WebSocket local RFC6455 em loopback, sem rede externa);
- carga/limites: `CLOCK` isolado (~1 Hz, throttle/stop/args), `SymbolValidation` assíncrono com single-flight/cache/TTL/12 conexões HTTP locais simultâneas, cache UDF compacto com TTL/LRU/limite de bytes, limite global de concorrência/fila e backpressure `#N/A`, orçamento de bloqueio por lote de chaves distintas, limpeza do cache em `RtdLog.Shutdown`/`ServerTerminate`, limite de 64 streams spot/futuros, circuit breaker de conexão, shutdown spot com conexão pendente limitado, rotação NLog externa (arquivo atual + archives), top-of-book `depth5@500ms` + coalescência de rajadas, logs de `First value` ignorando `ERROR:` e timeouts/fechamento limitado de WebSocket com conexão pendente.

## Requisitos

- **PowerShell** (5.1+/pwsh) e **.NET SDK** com os projetos restauráveis em `--locked-mode` (o CI usa 8.0.404; o build local pode usar outro SDK compatível com `net48`).
- **Python 3** no PATH (`python` ou `py -3`) para `Test-SampleStructure.py` — o script usa apenas a biblioteca padrão (`zipfile`/`xml.etree`), **não requer `openpyxl`**. `Run-HistoryTests.ps1` testa `python --version`/`py -3 --version` e falha com mensagem explícita se não houver Python 3; para rodar só o console C# sem Python use `tests/CryptoRtd.Tests/bin/Release/net48/CryptoRtd.Tests.exe --offline`.
- **Inno Setup 6** para `Test-InstallerUpgrade.ps1`, `Test-InstallerE2E.ps1` e gerar o instalador; **Excel** (opcional) apenas para o harness COM `Run-ExcelComTests.ps1` e para a parte COM do `Test-ProtectedView.ps1` (que aceita `-SkipExcel` para validar só MOTW/OOXML). O E2E do instalador altera temporariamente chaves `HKCU`/`HKU` rastreadas e as restaura; rode com o Excel fechado e sem instalação em andamento.

## Como rodar

```powershell
# Offline (padrão; sem rede/Excel; também usado no CI)
powershell -ExecutionPolicy Bypass -File .\tests\Run-HistoryTests.ps1

# Offline + testes live opcionais de rede (Binance; são marcados SKIP se offline)
powershell -ExecutionPolicy Bypass -File .\tests\Run-HistoryTests.ps1 -Live

# Stress de rotação multi-processo (rotação 10 MB/10 arquivos, retenção cap e integridade)
powershell -ExecutionPolicy Bypass -File .\tests\Test-LogRotationStress.ps1

# Soak opcional de 60-120 s (memória/handles/erros na mesma pasta/config)
powershell -ExecutionPolicy Bypass -File .\tests\Test-LogRotationStress.ps1 -SoakSeconds 60

# E2E real de instalação/desinstalação silenciosa (snapshot/restauração exata de registro)
powershell -ExecutionPolicy Bypass -File .\tests\Test-InstallerE2E.ps1

# Protected View/MOTW opcional com Excel próprio (feche o Excel antes)
powershell -ExecutionPolicy Bypass -File .\tests\Test-ProtectedView.ps1

# Só checagens estáticas MOTW/OOXML (sem abrir Excel)
powershell -ExecutionPolicy Bypass -File .\tests\Test-ProtectedView.ps1 -SkipExcel
```

O script compila o XLL em Release e o projeto `tests/CryptoRtd.Tests`, executa o console de testes e retorna exit code diferente de zero em qualquer falha (`PASS`/`FAIL`/`SKIP` e `SUMMARY PASS=... FAIL=... SKIP=...`). Os testes usam diretório temporário próprio e configuração `config.json` isolada; não leem nem alteram `%LOCALAPPDATA%\CryptoRtd\config.json` nem o Excel do usuário. A rede/relógio da UDF são injetados por seams internos (`FetchOverrideForTests`, `UtcNowForTests`) e os testes live são opcionais.

### E2E do instalador (`Test-InstallerE2E.ps1`)

Requer build Release (`src\CryptoRtdXll\bin\Release\net48\publish\*`) e `installer\output\CryptoRtdSetup-<versao>.exe`. O script usa um diretório temporário com espaços/acentos, instala com `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /NOCLOSEAPPLICATIONS /TASKS="" /DIR=...` (não abre o sample e não registra auto-load) e desinstala com `unins000.exe /VERYSILENT ... /NOCLOSEAPPLICATIONS`. Antes de qualquer alteração faz snapshot + `reg export` de `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\{9E6B...}_is1`, `HKCU\Software\CryptoRtd`, `HKCU\Software\Classes\crypto`, CLSIDs do CryptoRtd, `NATSExcel`/`RedisExcel`/`CcxtExcel` e `Office\<versao>\Excel\Options`; no `finally` restaura por delete+import e remove apenas chaves que não existiam, e compara o snapshot completo antes/depois. Valida exit codes, hashes dos arquivos instalados, PE machine do XLL (64 bits `0x8664` ou 32 bits `0x14c` conforme o Office desta máquina), ausência de DLL/PDB/XML soltos, preservação de `config.json`/log/arquivo desconhecido e de ProgIds/`OPEN` de terceiros, remoção do ProgId/CLSIDs/`OPEN` do CryptoRtd, chave Uninstall e pasta vazia; também garante que `C:\CryptoRtd` legado permaneceu inalterado (recusa rodar se a pasta legada tiver arquivos-alvo reais). É executado no CI após o build do instalador.

### Rotação de logs multi-processo (`Test-LogRotationStress.ps1`)

Usa o worker `CryptoRtd.Tests.exe --log-stress-worker` (modo em `Tests.LogStress.cs`), que configura `RtdLog` via `SetConfigPathForTests` com um `config.json` isolado e grava linhas `STRESS|w=...|seq=...|pad=...` pelo `FileTarget` real do NLog. O built-in usa `KeepFileOpen=true` + `ConcurrentWrites=true` (append atômico no NLog 5.4); o soak inicial com `KeepFileOpen=false` (`RetryingMultiProcessFileAppender`) perdeu raramente 1 linha e motivou esse ajuste no `RtdLog`. Por padrão roda duas fases: (1) built-in 10 MB/10 arquivos com 3 processos × 12.000 linhas × ~1 KB (~38 MB no total), conferindo layout `${longdate}|LEVEL|pid=...|t=...|CryptoRtd.Logger|message`, PID por worker, todas as sequências 1..12000 sem duplicatas/faltas/truncamentos/linhas malformadas, archives ≤10 e tamanho ~10 MB (limite 10.485.760 B + tolerância de poucas linhas na rotação concorrente); (2) retenção com NLog externo 64 KB/3 archives (`KeepFileOpen=true`), confirmando o cap, descarte das linhas antigas e que a linha mais nova retida é a final de um worker. Observação: o mutex do NLog entre processos não é justo, então um worker pode terminar seu lote antes dos demais e ter todas as linhas descartadas pela retenção — o teste valida a linha final global e a integridade, não a presença de cada worker na fase de retenção. `-SoakSeconds 60` (ou 120) grava continuamente por esse tempo, amostra working set/handles/erros e valida integridade/retenção ao final; `-SkipRetentionPhase`/`-SkipBuild`/`-KeepWorkDir` ajustam a execução. O CI roda a fase rápida padrão como etapa separada.

### Protected View/MOTW (`Test-ProtectedView.ps1`)

Copia o sample para um temporário NTFS e cria o ADS `Zone.Identifier` (`ZoneTransfer`/`ZoneId=3`), simulando download. Valida estaticamente `fullCalcOnLoad=1`, orientação “Habilitar Edição” nas 4 abas, 60 fórmulas sem valores em cache/erros e ausência de links externos. A menos que `-SkipExcel` seja usado, abre o arquivo em um Excel próprio via `ProtectedViewWindows.Open` (nunca com `Workbooks.Open` normal), confirma `ProtectedViewWindows.Count=1`, `Workbooks.Count=0`, `ReadOnly=True`, `Saved=True`, a nota A5/A4 visível/com wrap, a coluna “Fórmula usada” estática e as fórmulas RTD/UDF presentes mas sem valor calculado antes de Habilitar Edição; fecha a janela sem salvar/editar, verifica hash inalterado do sample/cópia e encerra apenas o PID de Excel criado por ele (fallback kill só do próprio PID). Segurança: se já existir qualquer `EXCEL.EXE` em execução, se o COM falhar ou a política bloquear/desabilitar Protected View (abrindo normal), o script fecha imediatamente o que abriu e imprime `SKIP` + o roteiro manual (abrir cópia com MOTW, confirmar “Habilitar Edição”/ausência de valores, clicar e validar recálculo); nunca toca no Excel do usuário. Para o fluxo completo, feche o Excel antes de rodar.

Testes ao vivo de Excel COM são executados separadamente e não fazem parte do CI obrigatório (abrem Excel próprio oculto e restauram o registro COM): `powershell -ExecutionPolicy Bypass -File .\tests\Run-ExcelComTests.ps1` — `-Scenario all` cobre lazy, adversarial (95 células, 90 inválidas, incluindo UDF/CLOCK/args extras), fanout 350/350, UDF/CalculateFull*/spill, CPU/memória, sample (visual + limites dinâmicos 1/5/10/20), multi (2 Excel) e `illiquid` (SEUR/XRPUSD_270326 sem falso ERROR); `-Scenario ops` cobre copiar/apagar/recuperar, cut/move, Undo, editar símbolo e segunda aba; `-IsolationSelfTest` valida o cleanup de registro sem abrir Excel; config/log/XLL/PIDs próprios, `registry-state.json`, chaves COM criadas em máquina limpa removidas no cleanup e existentes restauradas. O instalador tem teste isolado `powershell -ExecutionPolicy Bypass -File .\tests\Test-InstallerUpgrade.ps1` (executado no CI), que compila um setup mínimo com o `[InstallDelete]` real e valida remoção de 27 arquivos legados falsos preservando packed XLL/config/log/sample/arquivos desconhecidos.

## Estrutura

- `tests/Run-HistoryTests.ps1` — orquestrador de build + execução (higiene, instalador estático, sample estrutural via Python 3 e console C#).
- `tests/Test-InstallerUpgrade.ps1` — Teste isolado de upgrade/`[InstallDelete]` (Inno Setup).
- `tests/Test-InstallerE2E.ps1` — E2E real de instalação/desinstalação silenciosa em temp com snapshot/restauração exata de `HKCU`/`HKU`, validação de XLL 64/32 bits, arquivos, COM/auto-load, preservação de usuário/terceiros e pasta vazia.
- `tests/Test-LogRotationStress.ps1` — Stress multi-processo de rotação/retenção NLog com config/logs isolados (worker `--log-stress-worker` em `Tests.LogStress.cs`), estatísticas e soak opcional.
- `tests/Test-ProtectedView.ps1` — Verificação opcional MOTW/Protected View com Excel próprio e fallback manual (`-SkipExcel` só estáticas).
- `tests/Test-RepoHygiene.ps1` — Verificacao de higiene do repositorio (arquivos de texto rastreados sem BOM UTF-8, somente LF, sem NUL/controles); chamada por `Run-HistoryTests.ps1` e pelo CI. `.gitattributes` fixa `eol=lf` para texto e marca binarios (`*.xlsx`, `*.snk`).
- `tests/Test-Sha256Sums.ps1` — Valida `SHA256SUMS.txt` (ASCII sem BOM, LF puro sem CR, hashes via `Get-FileHash` e `sha256sum -c` quando disponível), chamado no CI após o staging dos artefatos e também útil localmente (`-Directory dist`).
- `tests/Test-SampleStructure.py` — Valida offline/estrutural (OOXML, stdlib) `samples/CryptoRtd-Sample.xlsx`: 4 abas/ordem, seleção apenas na primeira/`activeTab`, fórmulas dinâmicas B10/J10, coluna “Fórmula usada” em texto (55 RTD ao vivo), formatos percentual/data/hora/ID/trade/funding, larguras/wrap, freeze/impressão, Protected View, ausência de cache em fórmulas, `000,000,000`/`absPath`/links externos/erros/`###` (39 checagens); chamado por `Run-HistoryTests.ps1`/CI.
- `tests/Test-InstallerStatic.ps1` — Valida invariantes do `.iss`: versão default = csproj, sem `MsgBox` bloqueante (`SuppressibleMsgBox`), aviso de bitness, atalho “Desinstalar CryptoRtd” e limpeza legada com `config.example.json`; chamado por `Run-HistoryTests.ps1`/CI.
- `tests/Run-ExcelComTests.ps1` — harness opcional de Excel COM (não roda no CI).
- `tests/CryptoRtd.Tests/` — console de testes (`Program.cs`, `Tests.Config.cs`, `Tests.Udf.cs`, `Tests.Regressions.cs`, `Tests.Lifecycle.cs`, `Tests.Live.cs`, `Tests.Round4.cs`, `Tests.LoadFixes.cs`, `Tests.Round7.cs`, `Tests.Round9.cs`, `Tests.CoinbaseIdle.cs`, `Tests.LogStress.cs`, `WsTestServer.cs`, `HttpTestServer.cs`, `TestHelpers.cs`).
