# Changelog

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
