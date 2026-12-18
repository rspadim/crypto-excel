# Testes automatizados (CryptoRtd)

Testes persistentes em .NET Framework 4.8, determinísticos/offline por padrão, para:

- `config.json` (ausente, JSON inválido, tipos errados, chaves desconhecidas, chaves duplicadas inclusive só diferindo por caixa em qualquer nível → aviso + defaults, `log.level`, `log.levels` com curingas/case-insensitive/especificidade/loggers de produção incluindo `HistoryUdf` sem aviso falso, `log.directory`, `log.nlogConfig` inválido/ausente/sem `FileTarget`/válido, `binance.apiKey`/`secret`, `historyRefreshSec`, configuração exclusivamente por `config.json` sem leitura de variáveis de ambiente pelo código);
- `RtdLog` (overrides, avisos mesmo com `Off`, `LogFile` refletindo `FileTarget` externo, `Shutdown()` + reinit no mesmo processo sem perder logs);
- UDFs `CRYPTORTD_HISTORY` (não volátil) e `CRYPTORTD_HISTORY_VOLATILE` (volátil): metadados `Name`/`IsVolatile`, validação de argumentos/limites/erros `ExcelError`, matriz `object[,]` com header/colunas/tipos em pt-BR, matriz >255 chars, cache/cooldown por `historyRefreshSec`, single-flight concorrente, múltiplas chaves, erro cacheado curto, backoff de rate limit e refresh explícito do não volátil;
- regressões principais: cultura Coinbase/decimal em pt-BR, futuros (`@bookTicker` legado + top-of-book `depth5@500ms`, `SETTLE_PRICE=P`, campos ausentes/inválidos, depth/candle, frames de erro/close/desconhecido → `ERROR: subscribe failed`, coalescência de rajadas no `RawWebSocketClient`), payloads parciais spot e `BINANCE_24H`, validação de servidor/aliases/símbolos Unicode, reutilização de `TopicId`, deduplicação spot (F1), símbolo inexistente spot/futuros, histórico RTD escalar, `DRIFT` periódico/erro não permanente (servidor HTTP local), `RtdLog.AutoClose`/Shutdown+reinit, `BaseSocket.Dispose` não bloqueante com `Connect` em voo, WebSocket start/restart/disconnect/close remoto/timeout de conexão, vendor `Dispose` sem reconexão, reconexão spot com backoff/limite/falha terminal/shutdown/C-01 (fake + servidor WebSocket local, inclusive close durante Connect), stream silencioso válido spot/futuros permanece `<?>` sem falso ERROR, frames de erro/deserialização, `SymbolValidation` timeout/retry/cache LRU/clear, Coinbase lazy/idle-disconnect+reconnect repetido e corrida determinística de subscribe durante o disconnect ocioso (WebSocket local RFC6455 em loopback, sem rede externa);
- carga/limites: `CLOCK` isolado (~1 Hz, throttle/stop/args), `SymbolValidation` assíncrono com single-flight/cache/TTL/12 conexões HTTP locais simultâneas, cache UDF compacto com TTL/LRU/limite de bytes, limite global de concorrência/fila e backpressure `#N/A`, orçamento de bloqueio por lote de chaves distintas, limpeza do cache em `RtdLog.Shutdown`/`ServerTerminate`, limite de 64 streams spot/futuros, circuit breaker de conexão, shutdown spot com conexão pendente limitado, rotação NLog externa (arquivo atual + archives), top-of-book `depth5@500ms` + coalescência de rajadas, logs de `First value` ignorando `ERROR:` e timeouts/fechamento limitado de WebSocket com conexão pendente.

## Como rodar

```powershell
# Offline (padrão; sem rede/Excel; também usado no CI)
powershell -ExecutionPolicy Bypass -File .\tests\Run-HistoryTests.ps1

# Offline + testes live opcionais de rede (Binance; são marcados SKIP se offline)
powershell -ExecutionPolicy Bypass -File .\tests\Run-HistoryTests.ps1 -Live
```

O script compila o XLL em Release e o projeto `tests/CryptoRtd.Tests`, executa o console de testes e retorna exit code diferente de zero em qualquer falha (`PASS`/`FAIL`/`SKIP` e `SUMMARY PASS=... FAIL=... SKIP=...`). Os testes usam diretório temporário próprio e configuração `config.json` isolada; não leem nem alteram `%LOCALAPPDATA%\CryptoRtd\config.json` nem o Excel do usuário. A rede/relógio da UDF são injetados por seams internos (`FetchOverrideForTests`, `UtcNowForTests`) e os testes live são opcionais.

Testes ao vivo de Excel COM são executados separadamente e não fazem parte do CI obrigatório (abrem Excel próprio oculto e restauram o registro COM): `powershell -ExecutionPolicy Bypass -File .\tests\Run-ExcelComTests.ps1` (fanout, UDF/CalculateFull*/spill, adversarial, CPU/memória, sample, concorrência/fechamento), sempre com `config.json`/logs em pasta temporária própria. O instalador tem teste isolado `powershell -ExecutionPolicy Bypass -File .\tests\Test-InstallerUpgrade.ps1` (executado no CI), que compila um setup mínimo com o `[InstallDelete]` real e valida remoção de 27 arquivos legados falsos preservando packed XLL/config/log/sample/arquivos desconhecidos.

## Estrutura

- `tests/Run-HistoryTests.ps1` — orquestrador de build + execução.
- `tests/Test-InstallerUpgrade.ps1` — Teste isolado de upgrade/`[InstallDelete]` (Inno Setup).
- `tests/Test-RepoHygiene.ps1` — Verificacao de higiene do repositorio (arquivos de texto rastreados sem BOM UTF-8, somente LF, sem NUL/controles); chamada por `Run-HistoryTests.ps1` e pelo CI. `.gitattributes` fixa `eol=lf` para texto e marca binarios (`*.xlsx`, `*.snk`).
- `tests/Test-Sha256Sums.ps1` — Valida `SHA256SUMS.txt` (ASCII sem BOM, LF puro sem CR, hashes via `Get-FileHash` e `sha256sum -c` quando disponível), chamado no CI após o staging dos artefatos e também útil localmente (`-Directory dist`).
- `tests/Run-ExcelComTests.ps1` — harness opcional de Excel COM (não roda no CI).
- `tests/CryptoRtd.Tests/` — console de testes (`Program.cs`, `Tests.Config.cs`, `Tests.Udf.cs`, `Tests.Regressions.cs`, `Tests.Lifecycle.cs`, `Tests.Live.cs`, `Tests.Round4.cs`, `Tests.LoadFixes.cs`, `WsTestServer.cs`, `HttpTestServer.cs`, `TestHelpers.cs`).
