# CryptoRtd XLL

[![Build & Release](https://github.com/rspadim/crypto-excel/actions/workflows/build.yml/badge.svg)](https://github.com/rspadim/crypto-excel/actions/workflows/build.yml)
[![Deploy Pages](https://github.com/rspadim/crypto-excel/actions/workflows/pages.yml/badge.svg)](https://github.com/rspadim/crypto-excel/actions/workflows/pages.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

Add-in Excel em **um único `.xll`** (Excel-DNA) que expõe cotações da **Binance** (spot e futuros) e **Coinbase** em tempo real via WebSocket usando a função `RTD()` do Excel — sem instalar servidor, sem registrar COM manualmente e sem DLLs soltas.

Baseado no [`itsff/crypto-rtd`](https://github.com/itsff/crypto-rtd), com correções e empacotamento XLL.

**Página do projeto:** https://rspadim.github.io/crypto-excel/

## Download

**Versão atual:** [v1.1.1](https://github.com/rspadim/crypto-excel/releases/tag/v1.1.1)

- **Instalador (recomendado):** https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdSetup.exe ([v1.1.1](https://github.com/rspadim/crypto-excel/releases/download/v1.1.1/CryptoRtdSetup-1.1.1.exe))
- **XLL 64 bits avulso:** https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll64-packed.xll
- **XLL 32 bits avulso:** https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll-packed.xll
- **Planilha de exemplo:** https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtd-Sample.xlsx

Requisitos: Windows, Excel 64 ou 32 bits e .NET Framework 4.8.

## Instalação

### Instalador (Inno Setup)

1. Baixe e execute `CryptoRtdSetup.exe`.
2. O instalador é **por usuário** (não pede admin), copia o XLL compatível com o seu Office e registra o add-in para carregar automaticamente no Excel.
3. Ao final, marque a opção para abrir `CryptoRtd-Sample.xlsx` e ver os valores ao vivo.

Instalação silenciosa:

```powershell
CryptoRtdSetup-1.1.1.exe /VERYSILENT /SUPPRESSMSGBOXES /DIR="C:\CryptoRtd"
```

Para remover: Painel de Controle → Aplicativos → CryptoRtd → Desinstalar, ou o atalho *Uninstall CryptoRtd* no Menu Iniciar.

### Manual (XLL avulso)

1. Baixe `CryptoRtdXll64-packed.xll` (Excel 64 bits) ou `CryptoRtdXll-packed.xll` (Excel 32 bits).
2. No Excel: **Arquivo → Opções → Suplementos → Gerenciar: Suplementos do Excel → Ir → Procurar...** e selecione o `.xll` (ou abra o `.xll` com duplo clique).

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
| `BINANCE_DEPTH` | `=RTD("crypto",,"BINANCE_DEPTH",simbolo,campo,depth)` | `BID_DEPTH`, `ASK_DEPTH`, `BID_DEPTH_SIZE`, `ASK_DEPTH_SIZE` (`depth` de 0 a 9) |
| `BINANCE_CANDLE` | `=RTD("crypto",,"BINANCE_CANDLE",simbolo,intervalo,campo)` | `OPEN`, `HIGH`, `LOW`, `CLOSE`, `OPEN_TIME`, `CLOSE_TIME`, `FINAL`, `VOL`, `QUOTE_VOL`, `TRADES`, `TAKE_BUY_VOL`, `TAKE_BUY_QUOTE_VOL`, `INTERVAL`, `EVENT`, `EVENT_TIME` |
| `BINANCE_TRADE` | `=RTD("crypto",,"BINANCE_TRADE",simbolo,campo)` | `PRICE`, `QUANTITY`, `TRADE_TIME`, `FIRST_ID`, `LAST_ID`, `BUYER_IS_MAKER`, `IGNORE`, `SYMBOL` |
| `COINBASE` | `=RTD("crypto",,"COINBASE",simbolo,campo)` | `BID`, `ASK`, `BID_SIZE`, `ASK_SIZE`, `LAST`, `LAST_SIZE`, `SIDE`, `OPEN`, `HIGH`, `LOW`, `VOL`, `VOL_30D`, `TRADE_ID`, `TIME`, `SYMBOL` (símbolo no formato `BTC-USD`) |
| `BINANCE_FUTURES` | `=RTD("crypto",,"BINANCE_FUTURES",simbolo,campo)` | Ticker: `BID`, `ASK`, `LAST`, `HIGH`, `LOW`, `VOL`, `QUOTE_VOL`, `PRICE_CHANGE`, `PRICE%`, `SPREAD`; mark price: `MARK_PRICE`, `INDEX_PRICE`, `FUNDING_RATE`, `NEXT_FUNDING_TIME`, `SETTLE_PRICE` |
| `BINANCE_FUTURES_DEPTH` | `=RTD("crypto",,"BINANCE_FUTURES_DEPTH",simbolo,campo,depth)` | `BID_DEPTH`, `ASK_DEPTH`, `BID_DEPTH_SIZE`, `ASK_DEPTH_SIZE` (`depth` 0–9) |
| `BINANCE_FUTURES_CANDLE` | `=RTD("crypto",,"BINANCE_FUTURES_CANDLE",simbolo,intervalo,campo)` | `OPEN`, `HIGH`, `LOW`, `CLOSE`, `OPEN_TIME`, `CLOSE_TIME`, `FINAL`, `VOL`, `QUOTE_VOL`, `TRADES`, `TAKE_BUY_VOL`, `TAKE_BUY_QUOTE_VOL`, `INTERVAL`, `EVENT`, `EVENT_TIME` |
| `BINANCE_FUTURES_TRADE` | `=RTD("crypto",,"BINANCE_FUTURES_TRADE",simbolo,campo)` | `PRICE`, `QUANTITY`, `TRADE_TIME`, `FIRST_ID`, `LAST_ID`, `BUYER_IS_MAKER`, `TRADE_ID`, `SYMBOL` |
| `CLOCK` | `=RTD("crypto",,"CLOCK")` | relógio interno atualizado junto com os dados |

`intervalo` para `BINANCE_CANDLE`: `0`=1m, `1`=3m, `2`=5m, `3`=15m, `4`=30m, `5`=1h, `6`=2h, `7`=4h, `8`=6h, `9`=8h, `10`=12h, `11`=1d.

Observações:

- O campo `crypto` é o ProgId registrado automaticamente pelo XLL ao carregar no Excel (via `HKCU`), sem admin.
- `COINBASE` usa o feed público `wss://ws-feed.exchange.coinbase.com` (`GDAX` é aceito como alias legado).
- Futuros: `BINANCE_FUTURES*` usa USDⓈ-M (`fstream.binance.com`); `BINANCE_FUTURES_COIN*` cobre COIN-M (`dstream.binance.com`). `BINANCE_FUTURES_USDM` e `BINANCE_FUTURES_COINM` são aliases.
- Campos não implementados retornam `<?>` ou `<!>`.
- `BINANCE_24H` e `BINANCE_HISTORY` existem no código legado, mas não foram validados nesta versão.

## Logs e diagnóstico

O XLL grava um log de diagnóstico com NLog em:

```text
%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log
```

- **Rotação e disco:** arquivo diário e a cada **10 MB**; os anteriores vão para `%LOCALAPPDATA%\CryptoRtd\logs\archive\cryptortd.N.log`, mantendo **10 dias / 10 arquivos** (limite de ~110 MB). **Dados de mercado contínuos nunca são gravados em `Info`**: apenas uma linha por assinatura (`ConnectData`), uma por primeiro valor recebido (`First value path=...`) e avisos/erros. Múltiplos Excel abertos compartilham o arquivo com segurança (`concurrentWrites` e `pid=` em cada linha).
- **`CRYPTORTD_LOG_LEVEL`:** nível global (`Info` padrão; `Trace`, `Debug`, `Warn`, `Error`, `Fatal`, `Off`; aliases `Verbose`, `Warning`, `Critical`, `None` e `0`–`6`). Valor inválido gera aviso e usa `Info`.
- **`CRYPTORTD_LOG_LEVELS`:** overrides por logger separados por `;`, exemplo `Rtd=Debug;WebSocket=Trace;BinanceNet=Warn;Startup=Off`. Nomes relativos a `CryptoRtd.`; aceita curinga (`Rtd*`). Use `Off` para silenciar um logger.
- **`CRYPTORTD_LOG_DIR`:** diretório alternativo do log.
- **`CRYPTORTD_NLOG_CONFIG`:** caminho de um `NLog.config` XML padrão (também procurado automaticamente em `%LOCALAPPDATA%\CryptoRtd\NLog.config`). Quando presente, substitui a configuração embutida (targets, regras, rotação etc.); `${var:logDir}` aponta para o diretório de log.
- O log registra versão/bitness/caminho do XLL, `AutoOpen`/`AutoClose`, `ServerStart`/`ServerTerminate`, assinatura/desconexão (`ConnectData`/`DisconnectData`), conexões/reconexões/fechamentos e erros de WebSocket, falhas de subscribe, exceções não tratadas e `First value path=...` no primeiro valor de cada assinatura.
- Para diagnosticar uma célula com `#N/A`, `N/A` ou `<?>`: reproduza o problema, feche o Excel e envie o `cryptortd.log` (e a pasta `archive`, se existir). Se o log não existir, o XLL não chegou a ser carregado pelo Excel (verifique Suplementos do Excel / bloqueio do arquivo / bitness 32 ou 64).

## O que foi corrigido em relação ao `itsff/crypto-rtd`

- Empacotado como XLL Excel-DNA (DLLs gerenciadas dentro do próprio `.xll`, usando `Pack="true"`).
- Removida a exigência de `BINANCE_API_KEY` / `BINANCE_SECRET` para dados públicos (credenciais continuam opcionais via variáveis de ambiente).
- Corrigido o parse de `BINANCE_CANDLE`: aceita `(origin, instrument, interval, field)` conforme o README e também a ordem antiga `(origin, instrument, field, interval)`.
- Corrigido o parse do 4º argumento (`TryParse` não zera mais o `depth` para 0 em argumentos não numéricos).
- Projeto migrado para .NET Framework 4.8 com dependências vendorizadas (`Binance.Net` e `CryptoExchange.Net` dos forks do `mdvx`), compilando de forma reproduzível.
- `Newtonsoft.Json` atualizado para 13.0.3.

## Build

```powershell
dotnet build src/CryptoRtdXll/CryptoRtdXll.csproj -c Release
```

Saídas em `src/CryptoRtdXll/bin/Release/net48/publish/`:

- `CryptoRtdXll64-packed.xll` (Excel 64 bits)
- `CryptoRtdXll-packed.xll` (Excel 32 bits)

Instalador (requer [Inno Setup 6](https://jrsoftware.org/isinfo.php)):

```powershell
iscc "/DAppVersion=1.1.1" "installer\CryptoRtd.iss"
```

Gera `installer\output\CryptoRtdSetup-1.1.1.exe`.

## CI/CD

- `.github/workflows/build.yml`: compila o XLL em Windows, verifica o empacotamento, gera o instalador Inno Setup, publica artefatos e, em tags `v*`, cria a GitHub Release com XLLs, instalador versionado + `CryptoRtdSetup.exe` (link estável), planilha de exemplo e README.
- `.github/workflows/pages.yml`: publica a página do projeto (MkDocs Material) no GitHub Pages a cada push em `main` que altere `docs/` ou `mkdocs.yml`.

## Estrutura

```
src/CryptoRtdXll/      projeto Excel-DNA (XLL)
vendor/                Binance.Net e CryptoExchange.Net vendorizados (MIT)
installer/             script Inno Setup + README do instalador
samples/               planilha de exemplo com fórmulas RTD
docs/                  página do projeto (MkDocs Material)
.github/workflows/     CI/CD (build, release, pages)
```

## Créditos e licença

- Projeto original: [`itsff/crypto-rtd`](https://github.com/itsff/crypto-rtd) (Filip Frącz / Marc Deveaux) — MIT.
- Dependências vendorizadas: forks [`mdvx/Binance.Net`](https://github.com/mdvx/Binance.Net) e [`mdvx/CryptoExchange.Net`](https://github.com/mdvx/CryptoExchange.Net), originais de JKorf — MIT.
- [Excel-DNA](https://excel-dna.net/) — zlib.
- [NLog](https://nlog-project.org/) — BSD-3-Clause.
- Empacotamento XLL, instalador e CI/CD inspirados no [`rspadim/RedisExcel`](https://github.com/rspadim/RedisExcel) — MIT.

Licença: [MIT](LICENSE).
