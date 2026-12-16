# Changelog

## v1.1.1

- **NLog configurável:** `CRYPTORTD_LOG_LEVEL` (global, com aliases e 0–6), `CRYPTORTD_LOG_LEVELS` (overrides por logger, ex. `Rtd=Debug;WebSocket=Trace;BinanceNet=Warn`, com suporte a `*` e `Off`) e `CRYPTORTD_NLOG_CONFIG`/`%LOCALAPPDATA%\CryptoRtd\NLog.config` (XML padrão do NLog sobrescreve a configuração embutida). Valores inválidos geram aviso e fallback para `Info`.
- **Log seguro sob concorrência:** `concurrentWrites` entre processos, `pid=`/`t=` no layout, rotação diária/10 MB mantendo 10 dias/10 arquivos (~110 MB máximo). Dados de mercado contínuos não são gravados em `Info` (somente `ConnectData`/`First value` uma vez por assinatura e avisos/erros). `ConnectData` com `ERROR` vai para `WARN`.
- **Múltiplos Excel/XLL:** `AutoClose` não desregistra mais o ProgId/CLSID `crypto` (o desinstalador faz a limpeza), evitando que fechar uma janela remova o registro usado por outras instâncias. Servidor COM com `[Guid("0C4B8374-4DDF-3328-BE1B-77A613C4464A")]` fixo; desinstalador também remove o CLSID legado `{6CB82B03-9067-350B-B12E-AC69C8499FD7}`.
- **Fechamento rápido do Excel:** `BinanceAdapter` fecha os sockets com `Dispose()` em vez de `UnsubscribeAllStreams()` (que bloqueava ~12 s em `Close().Wait()`); `WebSocketClientBase.Disconnect` cancela, aborta o socket e usa `Join(1500)`, evitando travar o Excel em threads de recebimento presas. Retentativas de subscribe da Coinbase ficam em `Debug` até a falha final.

## v1.1.0

- Suporte a **Coinbase** (`COINBASE`, alias `GDAX`) via `wss://ws-feed.exchange.coinbase.com`.
- Suporte a **Binance Futures** USDⓈ-M (`BINANCE_FUTURES`, `_DEPTH`, `_CANDLE`, `_TRADE`; aliases `_USDM`) e COIN-M (`BINANCE_FUTURES_COIN*`, alias `_COINM`): ticker, mark price/funding, depth, candles e aggTrade via WebSocket.
- Logging de diagnóstico com NLog em `%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log` (rotação diária e a cada 10 MB, retenção de 10 dias / 10 arquivos), com `CRYPTORTD_LOG_DIR` e `CRYPTORTD_LOG_LEVEL` opcionais.
- Eventos registrados: `AutoOpen`/`AutoClose`, `ServerStart`/`ServerTerminate`, `ConnectData`/`DisconnectData`, erros/reconexões de WebSocket, falhas de subscribe, exceções e primeiro valor recebido por assinatura (`First value path=...`).
- Binance.Net/CryptoExchange.Net passam a enviar logs de warning/error para o mesmo arquivo (em vez de `Console.Out`).
- Corrigido o parse de `BINANCE_FUTURES_CANDLE`/`BINANCE_FUTURES_COIN_CANDLE` no adaptador de futuros (argumentos `interval`/valor estavam trocados).

## v1.0.0

- Empacotado como XLL único com Excel-DNA (`CryptoRtdXll64-packed.xll` e `CryptoRtdXll-packed.xll`), sem necessidade de registro COM manual.
- Projeto .NET Framework 4.8 com `Binance.Net` e `CryptoExchange.Net` vendorizados e `Newtonsoft.Json` 13.0.3.
- Correções no servidor RTD:
  - credenciais da Binance opcionais para dados públicos;
  - sintaxe `BINANCE_CANDLE` aceita `(origin, instrument, interval, field)` e também `(origin, instrument, field, interval)`;
  - parse do argumento numérico (`depth`/`interval`) corrigido.
- Instalador Inno Setup por usuário (sem admin), com auto-load no Excel e desinstalação limpando registro.
- Planilha de exemplo com fórmulas RTD.
- CI/CD com build, verificação do empacotamento, instalador, GitHub Releases em tags `v*` e página do projeto no GitHub Pages.
