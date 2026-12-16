# CryptoRtd XLL

**Cotações da Binance (spot e futuros) e Coinbase em tempo real no Excel, em um único arquivo `.xll`.**

**Versão atual: [v1.1.1](https://github.com/rspadim/crypto-excel/releases/tag/v1.1.1)** — logs de diagnóstico, Coinbase e Binance Futures.

[Baixar instalador v1.1.1](https://github.com/rspadim/crypto-excel/releases/download/v1.1.1/CryptoRtdSetup-1.1.1.exe){ .md-button .md-button--primary }
[Baixar XLL 64 bits](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll64-packed.xll){ .md-button }
[Baixar XLL 32 bits](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll-packed.xll){ .md-button }
[Baixar planilha de exemplo](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtd-Sample.xlsx){ .md-button }
[Ver no GitHub](https://github.com/rspadim/crypto-excel){ .md-button }

---

## Por que usar

- **Um arquivo só:** o `.xll` (Excel-DNA) carrega dentro dele `Binance.Net`, `CryptoExchange.Net`, `Newtonsoft.Json`, `WebSocket4Net`, `SuperSocket.ClientEngine` e `NLog`.
- **Sem servidor intermediário:** conexão direta via WebSocket com a Binance usando a função `RTD()` nativa do Excel.
- **Sem admin:** o instalador é por usuário e o add-in registra o necessário em `HKCU`.
- **Atualização automática:** os valores mudam sozinhos conforme os dados chegam da Binance.
- **Instalador Inno Setup:** detecta Office 64/32 bits, registra o auto-load no Excel, inclui planilha de exemplo e desinstalador limpo.

!!! info "Baseado no crypto-rtd"
    Este projeto deriva do [`itsff/crypto-rtd`](https://github.com/itsff/crypto-rtd), com correções no servidor RTD, migração para .NET Framework 4.8 e empacotamento como XLL único no estilo do [`RedisExcel`](https://github.com/rspadim/RedisExcel).

## Download (v1.1.1)

| Arquivo | Link direto | Link estável (sempre a última release) |
| --- | --- | --- |
| Instalador (detecta Office 64/32 bits) | [`CryptoRtdSetup-1.1.1.exe`](https://github.com/rspadim/crypto-excel/releases/download/v1.1.1/CryptoRtdSetup-1.1.1.exe) | [`CryptoRtdSetup.exe`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdSetup.exe) |
| XLL Excel 64 bits | [`CryptoRtdXll64-packed.xll`](https://github.com/rspadim/crypto-excel/releases/download/v1.1.1/CryptoRtdXll64-packed.xll) | [`CryptoRtdXll64-packed.xll`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll64-packed.xll) |
| XLL Excel 32 bits | [`CryptoRtdXll-packed.xll`](https://github.com/rspadim/crypto-excel/releases/download/v1.1.1/CryptoRtdXll-packed.xll) | [`CryptoRtdXll-packed.xll`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll-packed.xll) |
| Planilha de exemplo | [`CryptoRtd-Sample.xlsx`](https://github.com/rspadim/crypto-excel/releases/download/v1.1.1/CryptoRtd-Sample.xlsx) | [`CryptoRtd-Sample.xlsx`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtd-Sample.xlsx) |

Notas da versão: [CHANGELOG](https://github.com/rspadim/crypto-excel/blob/main/CHANGELOG.md) · [release v1.1.1](https://github.com/rspadim/crypto-excel/releases/tag/v1.1.1).

## Instalação

### Instalador (recomendado)

1. Baixe o [`CryptoRtdSetup.exe`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdSetup.exe).
2. Execute o instalador e escolha a pasta (padrão `C:\CryptoRtd`).
3. Ao final, marque para abrir a planilha de exemplo e veja os valores ao vivo.

Requisitos: Windows + Excel 64 ou 32 bits + .NET Framework 4.8.

Instalação silenciosa:

```powershell
CryptoRtdSetup-1.1.1.exe /VERYSILENT /SUPPRESSMSGBOXES /DIR="C:\CryptoRtd"
```

### Manual

1. Baixe o XLL certo para o seu Excel:
   - 64 bits: [`CryptoRtdXll64-packed.xll`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll64-packed.xll)
   - 32 bits: [`CryptoRtdXll-packed.xll`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll-packed.xll)
2. No Excel: **Arquivo → Opções → Suplementos → Gerenciar: Suplementos do Excel → Ir → Procurar...** e selecione o `.xll`.

## Fórmulas

```excel
=RTD("crypto",,"BINANCE","BTCUSDT","BID")
=RTD("crypto",,"BINANCE","BTCUSDT","ASK")
=RTD("crypto",,"BINANCE","BTCUSDT","SPREAD")
=RTD("crypto",,"BINANCE_DEPTH","BTCUSDT","BID_DEPTH",0)
=RTD("crypto",,"BINANCE_CANDLE","BTCUSDT",0,"CLOSE")
=RTD("crypto",,"BINANCE_TRADE","BTCUSDT","PRICE")
=RTD("crypto",,"CLOCK")
```

### Origens e campos

| Origem | Sintaxe | Campos testados |
| --- | --- | --- |
| `BINANCE` | `=RTD("crypto",,"BINANCE",simbolo,campo)` | `BID`, `ASK`, `SPREAD`, `HIGH`, `LOW`, `VOL`, `QUOTE_VOL`, `BID_SIZE`, `ASK_SIZE`, `FIRST_ID`, `LAST_ID`, `VWAP`, `PRICE_CHANGE`, `PRICE%`, `TRADES` |
| `BINANCE_DEPTH` | `=RTD("crypto",,"BINANCE_DEPTH",simbolo,campo,depth)` | `BID_DEPTH`, `ASK_DEPTH`, `BID_DEPTH_SIZE`, `ASK_DEPTH_SIZE` (`depth` 0–9) |
| `BINANCE_CANDLE` | `=RTD("crypto",,"BINANCE_CANDLE",simbolo,intervalo,campo)` | `OPEN`, `HIGH`, `LOW`, `CLOSE`, `OPEN_TIME`, `CLOSE_TIME`, `FINAL`, `VOL`, `QUOTE_VOL`, `TRADES`, `TAKE_BUY_VOL`, `TAKE_BUY_QUOTE_VOL`, `INTERVAL`, `EVENT`, `EVENT_TIME` |
| `BINANCE_TRADE` | `=RTD("crypto",,"BINANCE_TRADE",simbolo,campo)` | `PRICE`, `QUANTITY`, `TRADE_TIME`, `FIRST_ID`, `LAST_ID`, `BUYER_IS_MAKER`, `IGNORE`, `SYMBOL` |
| `COINBASE` | `=RTD("crypto",,"COINBASE",simbolo,campo)` | `BID`, `ASK`, `BID_SIZE`, `ASK_SIZE`, `LAST`, `LAST_SIZE`, `SIDE`, `OPEN`, `HIGH`, `LOW`, `VOL`, `VOL_30D`, `TRADE_ID`, `TIME`, `SYMBOL` (`BTC-USD`) |
| `BINANCE_FUTURES` | `=RTD("crypto",,"BINANCE_FUTURES",simbolo,campo)` | `BID`, `ASK`, `LAST`, `HIGH`, `LOW`, `VOL`, `QUOTE_VOL`, `PRICE_CHANGE`, `PRICE%`, `SPREAD`, `MARK_PRICE`, `INDEX_PRICE`, `FUNDING_RATE`, `NEXT_FUNDING_TIME`, `SETTLE_PRICE` |
| `BINANCE_FUTURES_DEPTH` | `=RTD("crypto",,"BINANCE_FUTURES_DEPTH",simbolo,campo,depth)` | `BID_DEPTH`, `ASK_DEPTH`, `BID_DEPTH_SIZE`, `ASK_DEPTH_SIZE` (`depth` 0–9) |
| `BINANCE_FUTURES_CANDLE` | `=RTD("crypto",,"BINANCE_FUTURES_CANDLE",simbolo,intervalo,campo)` | `OPEN`, `HIGH`, `LOW`, `CLOSE`, `OPEN_TIME`, `CLOSE_TIME`, `FINAL`, `VOL`, `QUOTE_VOL`, `TRADES`, `TAKE_BUY_VOL`, `TAKE_BUY_QUOTE_VOL`, `INTERVAL`, `EVENT`, `EVENT_TIME` |
| `BINANCE_FUTURES_TRADE` | `=RTD("crypto",,"BINANCE_FUTURES_TRADE",simbolo,campo)` | `PRICE`, `QUANTITY`, `TRADE_TIME`, `FIRST_ID`, `LAST_ID`, `BUYER_IS_MAKER`, `TRADE_ID`, `SYMBOL` |
| `CLOCK` | `=RTD("crypto",,"CLOCK")` | relógio interno atualizado junto com os dados |

`intervalo` em `BINANCE_CANDLE`: `0`=1m, `1`=3m, `2`=5m, `3`=15m, `4`=30m, `5`=1h, `6`=2h, `7`=4h, `8`=6h, `9`=8h, `10`=12h, `11`=1d.

!!! warning "Limitações"
    - `COINBASE` usa o feed público `wss://ws-feed.exchange.coinbase.com` (`GDAX` é alias legado). `BINANCE_FUTURES*` cobre USDⓈ-M; `BINANCE_FUTURES_COIN*` cobre COIN-M.
    - Campos não implementados retornam `<?>` ou `<!>`.
    - `BINANCE_24H` e `BINANCE_HISTORY` existem no código legado, mas não foram validados.

## Logs e diagnóstico

O XLL grava um log de diagnóstico com NLog em `%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log`.

- **Rotação e disco:** diária e a cada **10 MB**; arquivos anteriores em `%LOCALAPPDATA%\CryptoRtd\logs\archive\cryptortd.N.log`, mantendo **10 dias / 10 arquivos** (limite ~110 MB). Dados de mercado contínuos não são gravados em `Info` (apenas assinatura, primeiro valor e avisos/erros).
- **`CRYPTORTD_LOG_LEVEL`:** nível global (`Info` padrão; `Trace`, `Debug`, `Warn`, `Error`, `Fatal`, `Off`; aliases `Verbose`, `Warning`, `Critical`, `None` e `0`–`6`).
- **`CRYPTORTD_LOG_LEVELS`:** overrides por logger, ex.: `Rtd=Debug;WebSocket=Trace;BinanceNet=Warn;Startup=Off` (nomes relativos a `CryptoRtd.`, aceita `*`; `Off` silencia).
- **`CRYPTORTD_LOG_DIR`:** diretório alternativo.
- **`CRYPTORTD_NLOG_CONFIG`:** caminho de um `NLog.config` XML padrão (ou `%LOCALAPPDATA%\CryptoRtd\NLog.config`), que substitui a configuração embutida; `${var:logDir}` aponta para o diretório de log.
- Registra `AutoOpen`/`AutoClose`, `ServerStart`/`ServerTerminate`, `ConnectData`/`DisconnectData`, eventos/erros de WebSocket, falhas de subscribe, exceções e `First value path=...` no primeiro valor de cada assinatura. Múltiplos Excel abertos compartilham o log (`pid=` em cada linha).
- Se a célula mostrar `#N/A`/`N/A`/`<?>`, reproduza, feche o Excel e envie o `cryptortd.log`. Sem log significa que o XLL não foi carregado pelo Excel.

## O que mudou em relação ao original

- Empacotamento XLL Excel-DNA com todas as DLLs dentro do `.xll`.
- Credenciais `BINANCE_API_KEY` / `BINANCE_SECRET` deixam de ser obrigatórias para dados públicos.
- Correção da sintaxe/parse de `BINANCE_CANDLE` (`origin, instrument, interval, field` e também a ordem antiga).
- Correção do parse numérico de `depth`/`interval`.
- .NET Framework 4.8, dependências vendorizadas, `Newtonsoft.Json` 13.0.3 e NLog 5.4.0.
- Adaptadores Coinbase (`COINBASE`/`GDAX`) e Binance Futures USDⓈ-M/COIN-M (`BINANCE_FUTURES*`/`BINANCE_FUTURES_COIN*`).
- Log de diagnóstico em `%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log` (rotação diária/10 MB, retenção de 10 dias).
- Instalador Inno Setup, planilha de exemplo, CI/CD e esta página.

## Build e CI/CD

```powershell
dotnet build src/CryptoRtdXll/CryptoRtdXll.csproj -c Release
iscc "/DAppVersion=1.1.1" "installer\CryptoRtd.iss"
```

O GitHub Actions compila e empacota em todo push/PR, gera o instalador, publica artefatos e cria a release automaticamente em tags `v*`. A página é publicada no GitHub Pages a cada alteração em `docs/` ou `mkdocs.yml`.

## Créditos

- [`itsff/crypto-rtd`](https://github.com/itsff/crypto-rtd) — Filip Frącz / Marc Deveaux (MIT)
- [`mdvx/Binance.Net`](https://github.com/mdvx/Binance.Net) e [`mdvx/CryptoExchange.Net`](https://github.com/mdvx/CryptoExchange.Net) — forks de JKorf (MIT)
- [Excel-DNA](https://excel-dna.net/) — Govert van Drimmelen (zlib)
- [`rspadim/RedisExcel`](https://github.com/rspadim/RedisExcel) — referência de instalador/CI/CD (MIT)
