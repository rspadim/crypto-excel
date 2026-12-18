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
- **Inno Setup 6** apenas para `Test-InstallerUpgrade.ps1`/gerar instalador; **Excel** apenas para o harness COM opcional `Run-ExcelComTests.ps1`.

## Como rodar

```powershell
# Offline (padrão; sem rede/Excel; também usado no CI)
powershell -ExecutionPolicy Bypass -File .\tests\Run-HistoryTests.ps1

# Offline + testes live opcionais de rede (Binance; são marcados SKIP se offline)
powershell -ExecutionPolicy Bypass -File .\tests\Run-HistoryTests.ps1 -Live
```

O script compila o XLL em Release e o projeto `tests/CryptoRtd.Tests`, executa o console de testes e retorna exit code diferente de zero em qualquer falha (`PASS`/`FAIL`/`SKIP` e `SUMMARY PASS=... FAIL=... SKIP=...`). Os testes usam diretório temporário próprio e configuração `config.json` isolada; não leem nem alteram `%LOCALAPPDATA%\CryptoRtd\config.json` nem o Excel do usuário. A rede/relógio da UDF são injetados por seams internos (`FetchOverrideForTests`, `UtcNowForTests`) e os testes live são opcionais.

Testes ao vivo de Excel COM são executados separadamente e não fazem parte do CI obrigatório (abrem Excel próprio oculto e restauram o registro COM): `powershell -ExecutionPolicy Bypass -File .\tests\Run-ExcelComTests.ps1` — `-Scenario all` cobre lazy, adversarial (95 células, 90 inválidas, incluindo UDF/CLOCK/args extras), fanout 350/350, UDF/CalculateFull*/spill, CPU/memória, sample (visual + limites dinâmicos 1/5/10/20), multi (2 Excel) e `illiquid` (SEUR/XRPUSD_270326 sem falso ERROR); `-Scenario ops` cobre copiar/apagar/recuperar, cut/move, Undo, editar símbolo e segunda aba; `-IsolationSelfTest` valida o cleanup de registro sem abrir Excel; config/log/XLL/PIDs próprios, `registry-state.json`, chaves COM criadas em máquina limpa removidas no cleanup e existentes restauradas. O instalador tem teste isolado `powershell -ExecutionPolicy Bypass -File .\tests\Test-InstallerUpgrade.ps1` (executado no CI), que compila um setup mínimo com o `[InstallDelete]` real e valida remoção de 27 arquivos legados falsos preservando packed XLL/config/log/sample/arquivos desconhecidos.

## Estrutura

- `tests/Run-HistoryTests.ps1` — orquestrador de build + execução (higiene, instalador estático, sample estrutural via Python 3 e console C#).
- `tests/Test-InstallerUpgrade.ps1` — Teste isolado de upgrade/`[InstallDelete]` (Inno Setup).
- `tests/Test-RepoHygiene.ps1` — Verificacao de higiene do repositorio (arquivos de texto rastreados sem BOM UTF-8, somente LF, sem NUL/controles); chamada por `Run-HistoryTests.ps1` e pelo CI. `.gitattributes` fixa `eol=lf` para texto e marca binarios (`*.xlsx`, `*.snk`).
- `tests/Test-Sha256Sums.ps1` — Valida `SHA256SUMS.txt` (ASCII sem BOM, LF puro sem CR, hashes via `Get-FileHash` e `sha256sum -c` quando disponível), chamado no CI após o staging dos artefatos e também útil localmente (`-Directory dist`).
- `tests/Test-SampleStructure.py` — Valida offline/estrutural (OOXML, stdlib) `samples/CryptoRtd-Sample.xlsx`: 4 abas/ordem, fórmulas dinâmicas B10/J10, coluna “Fórmula usada” em texto (55 RTD ao vivo), formatos percentual/data/hora/ID, larguras, freeze/impressão, Protected View, ausência de `000,000,000`/`absPath`/links externos; chamado por `Run-HistoryTests.ps1`/CI.
- `tests/Test-InstallerStatic.ps1` — Valida invariantes do `.iss`: versão default = csproj, sem `MsgBox` bloqueante (`SuppressibleMsgBox`), aviso de bitness, atalho “Desinstalar CryptoRtd” e limpeza legada com `config.example.json`; chamado por `Run-HistoryTests.ps1`/CI.
- `tests/Run-ExcelComTests.ps1` — harness opcional de Excel COM (não roda no CI).
- `tests/CryptoRtd.Tests/` — console de testes (`Program.cs`, `Tests.Config.cs`, `Tests.Udf.cs`, `Tests.Regressions.cs`, `Tests.Lifecycle.cs`, `Tests.Live.cs`, `Tests.Round4.cs`, `Tests.LoadFixes.cs`, `Tests.Round7.cs`, `Tests.Round9.cs`, `WsTestServer.cs`, `HttpTestServer.cs`, `TestHelpers.cs`).
