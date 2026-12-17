# CryptoRtd XLL

[![Build & Release](https://github.com/rspadim/crypto-excel/actions/workflows/build.yml/badge.svg)](https://github.com/rspadim/crypto-excel/actions/workflows/build.yml)
[![Deploy Pages](https://github.com/rspadim/crypto-excel/actions/workflows/pages.yml/badge.svg)](https://github.com/rspadim/crypto-excel/actions/workflows/pages.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

Add-in Excel em **um único `.xll`** (Excel-DNA) que expõe cotações da **Binance** (spot e futuros) e **Coinbase** em tempo real via WebSocket usando a função `RTD()` do Excel — sem instalar servidor, sem registrar COM manualmente e sem DLLs soltas.

Baseado no [`itsff/crypto-rtd`](https://github.com/itsff/crypto-rtd), com correções e empacotamento XLL.

**Página do projeto:** https://rspadim.github.io/crypto-excel/

## Download

**Versão atual:** [v1.2.0](https://github.com/rspadim/crypto-excel/releases/tag/v1.2.0)

- **Instalador (recomendado):** https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdSetup.exe ([v1.2.0](https://github.com/rspadim/crypto-excel/releases/download/v1.2.0/CryptoRtdSetup-1.2.0.exe))
- **XLL 64 bits avulso:** https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll64-packed.xll
- **XLL 32 bits avulso:** https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll-packed.xll
- **Planilha de exemplo:** https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtd-Sample.xlsx
- **Checksums SHA-256:** https://github.com/rspadim/crypto-excel/releases/latest/download/SHA256SUMS.txt
- **Avisos/licenças de terceiros:** [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

Requisitos: Windows, Excel 64 ou 32 bits e .NET Framework 4.8 (o instalador verifica o requisito).

## Instalação

### Instalador (Inno Setup)

1. Baixe e execute `CryptoRtdSetup.exe`.
2. O instalador é **por usuário** (não pede admin), verifica o .NET Framework 4.8, copia o XLL compatível com o seu Office para `%LOCALAPPDATA%\CryptoRtd` e registra o add-in para carregar automaticamente no Excel.
3. Ao final, marque a opção para abrir `CryptoRtd-Sample.xlsx` (abas Binance Spot, Coinbase e Binance Futures) e ver os valores ao vivo.

Instalação silenciosa (o diretório padrão já é `%LOCALAPPDATA%\CryptoRtd`):

```powershell
CryptoRtdSetup-1.2.0.exe /VERYSILENT /SUPPRESSMSGBOXES
```

Para instalar em outro diretório privado do usuário: `... /DIR="%LOCALAPPDATA%\CryptoRtd"`.

O instalador/desinstalador grava logs em `%TEMP%\Setup Log*.txt` e `%TEMP%\Uninstall Log*.txt` (`SetupLogging=yes`/`UninstallLogging=yes`); também é possível usar `/LOG="%TEMP%\CryptoRtdSetup.log"`.

Para remover: Painel de Controle → Aplicativos → CryptoRtd → Desinstalar, ou o atalho *Uninstall CryptoRtd* no Menu Iniciar. O desinstalador remove o auto-load, o ProgId `crypto` e os CLSIDs em `HKCU`/`HKCU64`, em `HKEY_USERS\<SID>_Classes` e em `HKLM\Software\Classes` (quando acessível), sem tocar em NATSExcel/RedisExcel/CcxtExcel.

Para verificar o download:

```powershell
Get-FileHash .\CryptoRtdSetup-1.2.0.exe -Algorithm SHA256
# compare com a linha correspondente de SHA256SUMS.txt
```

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
=RTD("crypto",,"COINBASE","BTC-USD","BID")
=RTD("crypto",,"BINANCE_FUTURES","BTCUSDT","MARK_PRICE")
=RTD("crypto",,"CLOCK")
```

### Origens e campos

| Origem | Sintaxe | Campos |
| --- | --- | --- |
| `BINANCE` | `=RTD("crypto",,"BINANCE",simbolo,campo)` | Ticker: `SYMBOL`, `BID`, `ASK`, `SPREAD`, `BID_SIZE`, `ASK_SIZE`, `LAST`, `PRICE`, `LAST_SIZE`, `OPEN`, `HIGH`, `LOW`, `VOL`, `QUOTE_VOL`, `FIRST_ID`, `LAST_ID`, `OPEN_TIME`, `CLOSE_TIME`, `CLOSE`, `VWAP`, `PRICE_CHANGE`, `PRICE%`, `TRADES`; `DRIFT` (segundos, número) |
| `BINANCE_DEPTH` | `=RTD("crypto",,"BINANCE_DEPTH",simbolo,campo,depth)` | `BID_DEPTH`, `ASK_DEPTH`, `BID_DEPTH_SIZE`, `ASK_DEPTH_SIZE` (`depth` obrigatório, 0 a 9) |
| `BINANCE_CANDLE` | `=RTD("crypto",,"BINANCE_CANDLE",simbolo,intervalo,campo)` | `OPEN`, `HIGH`, `LOW`, `CLOSE`, `OPEN_TIME`, `CLOSE_TIME`, `FINAL`, `VOL`, `QUOTE_VOL`, `TRADES`, `TAKE_BUY_VOL`, `TAKE_BUY_QUOTE_VOL`, `INTERVAL`, `EVENT`, `EVENT_TIME`, `SYMBOL`, `FIRST_ID`, `LAST_ID` |
| `BINANCE_TRADE` | `=RTD("crypto",,"BINANCE_TRADE",simbolo,campo)` | `SYMBOL`, `TRADE_ID`, `PRICE`, `QUANTITY`, `TRADE_TIME`, `FIRST_ID`, `LAST_ID`, `BUYER_IS_MAKER`, `IGNORE` |
| `COINBASE` (alias `GDAX`) | `=RTD("crypto",,"COINBASE",simbolo,campo)` | `BID`, `ASK`, `BID_SIZE`, `ASK_SIZE`, `LAST`, `LAST_SIZE`, `SIDE`, `OPEN`, `HIGH`, `LOW`, `VOL`, `VOL_30D`, `TRADE_ID`, `TIME`, `SYMBOL` (símbolo `BASE-QUOTE`, ex. `BTC-USD`; aliases `PRICE`/`LAST_PRICE`→`LAST`, `OPEN_24H`→`OPEN`, etc.) |
| `BINANCE_FUTURES` | `=RTD("crypto",,"BINANCE_FUTURES",simbolo,campo)` | Ticker: `SYMBOL`, `LAST`, `LAST_SIZE`, `OPEN`, `HIGH`, `LOW`, `VOL`, `QUOTE_VOL`, `VWAP`, `PRICE_CHANGE`, `PRICE%`, `TRADES`, `FIRST_ID`, `LAST_ID`, `OPEN_TIME`, `CLOSE_TIME`; bookTicker (tempo real): `BID`, `ASK`, `BID_SIZE`, `ASK_SIZE`, `SPREAD`; mark price: `MARK_PRICE`, `INDEX_PRICE`, `FUNDING_RATE`, `NEXT_FUNDING_TIME`, `SETTLE_PRICE` |
| `BINANCE_FUTURES_DEPTH` | `=RTD("crypto",,"BINANCE_FUTURES_DEPTH",simbolo,campo,depth)` | `BID_DEPTH`, `ASK_DEPTH`, `BID_DEPTH_SIZE`, `ASK_DEPTH_SIZE` (`depth` 0–9) |
| `BINANCE_FUTURES_CANDLE` | `=RTD("crypto",,"BINANCE_FUTURES_CANDLE",simbolo,intervalo,campo)` | mesmos campos de candle acima |
| `BINANCE_FUTURES_TRADE` | `=RTD("crypto",,"BINANCE_FUTURES_TRADE",simbolo,campo)` | `SYMBOL`, `TRADE_ID`, `PRICE`, `QUANTITY`, `TRADE_TIME`, `FIRST_ID`, `LAST_ID`, `BUYER_IS_MAKER`, `EVENT_TIME` |
| `CLOCK` | `=RTD("crypto",,"CLOCK")` | relógio interno atualizado junto com os dados |

`intervalo` para candles: `0`=1m, `1`=3m, `2`=5m, `3`=15m, `4`=30m, `5`=1h, `6`=2h, `7`=4h, `8`=6h, `9`=8h, `10`=12h, `11`=1d, `12`=3d, `13`=1w, `14`=1M. A sintaxe documentada é `(origem, simbolo, intervalo, campo)`; a ordem legada `(origem, simbolo, campo, intervalo)` também é aceita quando o último argumento é um intervalo válido.

Observações:

- O campo `crypto` é o ProgId registrado automaticamente pelo XLL ao carregar no Excel (via `HKCU`), sem admin. Use um único caminho/versão do XLL por bitness na máquina: o último XLL carregado sobrescreve o caminho do `InprocServer32` até o desinstalador rodar (feche o Excel antes de desinstalar).
- `COINBASE` usa o feed público `wss://ws-feed.exchange.coinbase.com` (`GDAX` é aceito como alias legado).
- Futuros: `BINANCE_FUTURES*` usa USDⓈ-M (`fstream.binance.com`); `BINANCE_FUTURES_COIN*` cobre COIN-M (`dstream.binance.com`). Os aliases `BINANCE_FUTURES_USDM*` e `BINANCE_FUTURES_COINM*` valem para a origem base e também para os sufixos `_DEPTH`, `_CANDLE` e `_TRADE` (ex.: `BINANCE_FUTURES_USDM_DEPTH` → `BINANCE_FUTURES_DEPTH`).
- Símbolos são normalizados com `Trim()` + maiúsculas: Binance aceita `[A-Z0-9._-]` (ex. `BTCUSDT`, `BTCUSD_PERP`) e Coinbase exige `BASE-QUOTE` (ex. `BTC-USD`). Sintaxe CCXT (`BTC/USDT`) não é suportada e retorna `ERROR`.
- Valores ausentes/inválidos de futuros não são publicados como `0`/`false`/`1970`; a célula permanece `<?>` até chegar um valor válido (ou `ERROR: subscribe failed` se a assinatura falhar).
- Campos não implementados, intervalos fora de `0..14`, `depth` fora de `0..9`, argumentos extras ou símbolos inválidos retornam uma mensagem curta `ERROR: ...` e **não** abrem stream. `<!>` é usado internamente como fallback de campo não suportado.
- Entrada `2026/12/16`: `BID`/`ASK`/`BID_SIZE`/`ASK_SIZE`/`SPREAD` de futuros vêm do stream `@bookTicker` (rota `/public/ws/` em USD-M e `dstream.binance.com/ws/` em COIN-M); `SETTLE_PRICE` lê `P` (estimated settle price); timestamps de Coinbase/24H são convertidos para hora local como os da Binance; `CLOSE` do ticker spot é o fechamento anterior (`PrevDayClosePrice`), igual ao `BINANCE_24H`; `INTERVAL` de candle é a string canônica (`1m`...`1M`).
- Legado: `BINANCE_24H` faz uma consulta REST por instrumento (com cache por instrumento e tratamento de erro padronizado; não atualiza continuamente). `BINANCE_HISTORY` aceita `(origem, símbolo, [campo], [limite 1..500])`; os campos válidos são `SYMBOL`, `TRADE_ID`, `PRICE`, `QUANTITY`, `TRADE_TIME`, `IS_BEST_MATCH`, `BUYER_IS_MAKER` e `TRADES` (o campo é validado para compatibilidade; o retorno é a tabela JSON completa com todas as colunas). Resultados são cacheados por instrumento+limite e erros retornam `ERROR: ...` truncado.

## Logs e diagnóstico

O XLL grava um log de diagnóstico com NLog em:

```text
%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log
```

- **Rotação e disco:** arquivo diário e a cada **10 MB**; os anteriores vão para `%LOCALAPPDATA%\CryptoRtd\logs\archive\cryptortd.N.log`, mantendo **10 dias / 10 arquivos** (limite de ~110 MB). **Dados de mercado contínuos nunca são gravados em `Info`**: há algumas linhas por assinatura (`ConnectData`/`DisconnectData`, primeira conexão, `First value path=...`) e avisos/erros, nenhum log por tick. Múltiplos Excel abertos compartilham o arquivo com segurança (`concurrentWrites` e `pid=` em cada linha). As mensagens do Binance.Net/CryptoExchange.Net preservam o nível original (`Warn`/`Error`/`Debug`).
- **`CRYPTORTD_LOG_LEVEL`:** nível global (`Info` padrão; `Trace`, `Debug`, `Info`, `Warn`, `Error`, `Fatal`, `Off`; aliases `Verbose`/`All`, `Information`, `Warning`, `Critical`, `None`/`Disabled` e `0`–`6`). Valor inválido gera aviso e usa `Info`.
- **`CRYPTORTD_LOG_LEVELS`:** overrides por logger separados por `;` ou `,`, exemplo `Rtd=Debug;WebSocket=Trace;BinanceNet=Warn;Startup=Off`. Nomes relativos a `CryptoRtd.`; aceita curingas (`Rtd*`, `*`). **O padrão mais específico vence o curinga** (ex.: `*=Off;Rtd=Trace` mantém `Rtd` em `Trace`), sem depender da ordem; nomes e níveis são case-insensitive; `Off` silencia.
- **`CRYPTORTD_LOG_DIR`:** diretório alternativo do log (se não for gravável, tenta `%LOCALAPPDATA%\CryptoRtd\logs` e depois `%TEMP%\CryptoRtd\logs`).
- **`CRYPTORTD_NLOG_CONFIG`:** caminho de um `NLog.config` XML padrão (também procurado automaticamente em `%LOCALAPPDATA%\CryptoRtd\NLog.config`). Quando presente e válido (com regras e targets), substitui a configuração embutida (targets, regras, rotação etc.); `${var:logDir}` aponta para o diretório de log. O XML externo é tratado como configuração confiável do usuário (pode carregar targets/extensões do NLog); não use caminhos graváveis por terceiros. O `LogFile` reportado no log do `AutoOpen` reflete o primeiro `FileTarget` encontrado no XML. Config inválida/sem targets/regras gera aviso (sempre registrado, mesmo com nível global `Off`/`Error`) e volta para a configuração embutida.
- Avisos de configuração inválida também são gravados em `%TEMP%\CryptoRtd\logs\cryptortd-init-error.log` como fallback.
- O log registra versão/bitness/caminho do XLL, `AutoOpen`/`AutoClose`, `ServerStart`/`ServerTerminate`, assinatura/desconexão (`ConnectData`/`DisconnectData`), conexões/reconexões/fechamentos e erros de WebSocket, falhas de subscribe, exceções não tratadas e `First value path=...` no primeiro valor de cada assinatura. `AutoClose` faz flush/shutdown do NLog para não perder linhas finais.
- Para diagnosticar uma célula com `#N/A`, `N/A` ou `<?>`: reproduza o problema, feche o Excel e envie o `cryptortd.log` (e a pasta `archive`, se existir). Se o log não existir, o XLL não chegou a ser carregado pelo Excel (verifique Suplementos do Excel / bloqueio do arquivo / bitness 32 ou 64).

## O que foi corrigido em relação ao `itsff/crypto-rtd`

- Empacotado como XLL Excel-DNA (DLLs gerenciadas dentro do próprio `.xll`, usando `Pack="true"`).
- Removida a exigência de `BINANCE_API_KEY` / `BINANCE_SECRET` para dados públicos (credenciais continuam opcionais via variáveis de ambiente).
- Corrigido o parse de `BINANCE_CANDLE`: aceita `(origin, instrument, interval, field)` conforme o README e também a ordem antiga `(origin, instrument, field, interval)`.
- Corrigido o parse do 4º argumento (`TryParse` não zera mais o `depth` para 0 em argumentos não numéricos).
- Projeto migrado para .NET Framework 4.8 com dependências vendorizadas (`Binance.Net` e `CryptoExchange.Net` dos forks do `mdvx`), com `packages.lock.json`/restore `--locked-mode` no CI e dependências fixadas.

## Build

```powershell
dotnet restore src/CryptoRtdXll/CryptoRtdXll.csproj --locked-mode
dotnet build src/CryptoRtdXll/CryptoRtdXll.csproj -c Release --no-restore
```

Saídas em `src/CryptoRtdXll/bin/Release/net48/publish/`:

- `CryptoRtdXll64-packed.xll` (Excel 64 bits)
- `CryptoRtdXll-packed.xll` (Excel 32 bits)

Instalador (requer [Inno Setup 6](https://jrsoftware.org/isinfo.php)):

```powershell
iscc "/DAppVersion=1.2.0" "installer\CryptoRtd.iss"
```

Gera `installer\output\CryptoRtdSetup-1.2.0.exe`.

## CI/CD

- `.github/workflows/build.yml`: valida a tag `vX.Y.Z` contra `<Version>` do `.csproj`, restaura com `--locked-mode`, compila o XLL em Windows, verifica PE (64/32 bits) e todos os recursos `packed:*` nos **dois** XLLs, verifica a versão do assembly e do instalador, gera `SHA256SUMS.txt`, publica um único artefato e, em tags `v*`, cria a GitHub Release com atestação de proveniência (build provenance), XLLs, instalador versionado + `CryptoRtdSetup.exe` (link estável), planilha de exemplo, README, LICENSE, `THIRD-PARTY-NOTICES.md` e `SHA256SUMS.txt`. As actions são fixadas por SHA e o Inno Setup é fixado na versão 6.7.1.
- `.github/workflows/pages.yml`: build e deploy separados; o build só tem `contents: read` + `pages: read` e instala o MkDocs a partir de `requirements-pages.txt` com `--require-hashes`; apenas o deploy recebe `pages: write`/`id-token: write`.

## Estrutura

```
src/CryptoRtdXll/      projeto Excel-DNA (XLL)
vendor/                Binance.Net e CryptoExchange.Net vendorizados (MIT)
installer/             script Inno Setup + README do instalador
samples/               planilha de exemplo com fórmulas RTD (Spot, Coinbase, Futures)
docs/                  página do projeto (MkDocs Material)
.github/workflows/     CI/CD (build, release, pages)
THIRD-PARTY-NOTICES.md licenças completas das dependências empacotadas
```

## Créditos e licença

- Projeto original: [`itsff/crypto-rtd`](https://github.com/itsff/crypto-rtd) (Filip Frącz / Marc Deveaux) — MIT.
- Dependências vendorizadas: forks [`mdvx/Binance.Net`](https://github.com/mdvx/Binance.Net) e [`mdvx/CryptoExchange.Net`](https://github.com/mdvx/CryptoExchange.Net), originais de JKorf — MIT.
- [Excel-DNA](https://excel-dna.net/) — zlib; [NLog](https://nlog-project.org/) — BSD-3-Clause; [Newtonsoft.Json](https://www.newtonsoft.com/json) — MIT; [WebSocket4Net](https://github.com/kerryjiang/WebSocket4Net) e [SuperSocket.ClientEngine](https://github.com/kerryjiang/SuperSocket.ClientEngine) — Apache-2.0.
- Textos completos em [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).
- Empacotamento XLL, instalador e CI/CD inspirados no [`rspadim/RedisExcel`](https://github.com/rspadim/RedisExcel) — MIT.

Licença: [MIT](LICENSE).
