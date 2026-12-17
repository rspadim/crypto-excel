# Testes automatizados (CryptoRtd)

Testes persistentes em .NET Framework 4.8, determinísticos/offline por padrão, para:

- `config.json` (ausente, JSON inválido, tipos errados, chaves desconhecidas, chaves duplicadas inclusive só diferindo por caixa em qualquer nível → aviso + defaults, `log.level`, `log.levels` com curingas/case-insensitive/especificidade/loggers de produção incluindo `HistoryUdf` sem aviso falso, `log.directory`, `log.nlogConfig` inválido/ausente/sem `FileTarget`/válido, `binance.apiKey`/`secret`, `historyRefreshSec`, configuração exclusivamente por `config.json` sem leitura de variáveis de ambiente pelo código);
- `RtdLog` (overrides, avisos mesmo com `Off`, `LogFile` refletindo `FileTarget` externo, `Shutdown()` + reinit no mesmo processo sem perder logs);
- UDFs `CRYPTORTD_HISTORY` (não volátil) e `CRYPTORTD_HISTORY_VOLATILE` (volátil): metadados `Name`/`IsVolatile`, validação de argumentos/limites/erros `ExcelError`, matriz `object[,]` com header/colunas/tipos em pt-BR, matriz >255 chars, cache/cooldown por `historyRefreshSec`, single-flight concorrente, múltiplas chaves, erro cacheado curto, backoff de rate limit e refresh explícito do não volátil;
- regressões principais: cultura Coinbase/decimal em pt-BR, futuros (`@bookTicker`, `SETTLE_PRICE=P`, campos ausentes/inválidos, depth/candle), payloads parciais spot, validação de servidor/aliases/símbolos Unicode, reutilização de `TopicId`, deduplicação spot (F1), símbolo inexistente spot/futuros, histórico RTD escalar, `DRIFT` periódico/erro não permanente (servidor HTTP local), `RtdLog.AutoClose`/Shutdown+reinit, `BaseSocket.Dispose` não bloqueante com `Connect` em voo, WebSocket start/restart/disconnect, vendor `Dispose` sem reconexão, Coinbase idle-disconnect+reconnect repetido e corrida determinística de subscribe durante o disconnect ocioso (WebSocket local RFC6455 em loopback, sem rede externa).

## Como rodar

```powershell
# Offline (padrão; sem rede/Excel; também usado no CI)
powershell -ExecutionPolicy Bypass -File .\tests\Run-HistoryTests.ps1

# Offline + testes live opcionais de rede (Binance; são marcados SKIP se offline)
powershell -ExecutionPolicy Bypass -File .\tests\Run-HistoryTests.ps1 -Live
```

O script compila o XLL em Release e o projeto `tests/CryptoRtd.Tests`, executa o console de testes e retorna exit code diferente de zero em qualquer falha (`PASS`/`FAIL`/`SKIP` e `SUMMARY PASS=... FAIL=... SKIP=...`). Os testes usam diretório temporário próprio e configuração `config.json` isolada; não leem nem alteram `%LOCALAPPDATA%\CryptoRtd\config.json` nem o Excel do usuário. A rede/relógio da UDF são injetados por seams internos (`FetchOverrideForTests`, `UtcNowForTests`) e os testes live são opcionais.

Testes ao vivo de Excel COM (workbook/sample, fórmulas RTD/UDF, fechamento rápido, concorrência) são executados separadamente conforme o README principal e não fazem parte do CI obrigatório (não abrem Excel interativo).

## Estrutura

- `tests/Run-HistoryTests.ps1` — orquestrador de build + execução.
- `tests/CryptoRtd.Tests/` — console de testes (`Program.cs`, `Tests.Config.cs`, `Tests.Udf.cs`, `Tests.Regressions.cs`, `Tests.Lifecycle.cs`, `Tests.Live.cs`, `TestHelpers.cs`).
