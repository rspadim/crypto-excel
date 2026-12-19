# CryptoRtd XLL

[![Build & Release](https://github.com/rspadim/crypto-excel/actions/workflows/build.yml/badge.svg)](https://github.com/rspadim/crypto-excel/actions/workflows/build.yml)
[![Deploy Pages](https://github.com/rspadim/crypto-excel/actions/workflows/pages.yml/badge.svg)](https://github.com/rspadim/crypto-excel/actions/workflows/pages.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

Add-in Excel em **um único `.xll`** (Excel-DNA) que expõe cotações da **Binance** (spot e futuros) e **Coinbase** em tempo real via WebSocket usando a função `RTD()` do Excel, além de UDFs para histórico de trades em tabela — sem instalar servidor, sem registrar COM manualmente e sem DLLs soltas.

Baseado no [`itsff/crypto-rtd`](https://github.com/itsff/crypto-rtd), com correções e empacotamento XLL.

**Página do projeto:** https://rspadim.github.io/crypto-excel/

## Download

**Versão atual:** [v1.2.5](https://github.com/rspadim/crypto-excel/releases/tag/v1.2.5)

- **Instalador (recomendado):** https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdSetup.exe ([v1.2.5](https://github.com/rspadim/crypto-excel/releases/download/v1.2.5/CryptoRtdSetup-1.2.5.exe))
- **XLL 64 bits avulso:** https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll64-packed.xll
- **XLL 32 bits avulso:** https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll-packed.xll
- **Planilha de exemplo:** https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtd-Sample.xlsx
- **Checksums SHA-256:** https://github.com/rspadim/crypto-excel/releases/latest/download/SHA256SUMS.txt
- **Assinatura keyless (cosign/Sigstore):** https://github.com/rspadim/crypto-excel/releases/latest/download/SHA256SUMS.sigstore.json
- **Avisos/licenças de terceiros:** [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

Requisitos: Windows, Excel 64 ou 32 bits e .NET Framework 4.8 (o instalador verifica o requisito).

## Instalação

### Instalador (Inno Setup)

1. Baixe e execute `CryptoRtdSetup.exe`.
2. O instalador é **por usuário** (não pede admin), verifica o .NET Framework 4.8, copia o XLL compatível com o seu Office para `%LOCALAPPDATA%\CryptoRtd` e registra o add-in para carregar automaticamente no Excel.
3. Ao final, marque a opção para abrir `CryptoRtd-Sample.xlsx` (abas **`Binance RTD`**, **`Coinbase RTD`**, **`Binance Futures RTD`** e **`Historico UDF`**) e ver os valores ao vivo.

Instalação silenciosa (o diretório padrão já é `%LOCALAPPDATA%\CryptoRtd`):

```powershell
CryptoRtdSetup-1.2.5.exe /VERYSILENT /SUPPRESSMSGBOXES
```

Para instalar em outro diretório privado do usuário, por exemplo: `... /DIR="%LOCALAPPDATA%\CryptoRtdDev"`.

Atualizações de versões antigas (v1.1.x instaladas em `C:\CryptoRtd`) passam a usar `%LOCALAPPDATA%\CryptoRtd` (`UsePreviousAppDir=no`); o instalador remove o auto-load antigo e tenta limpar os arquivos conhecidos da pasta compartilhada legada `C:\CryptoRtd` (sem tocar em outros arquivos). No diretório de instalação, o `[InstallDelete]` remove DLLs/PDBs/XML gerenciados soltos e artefatos de desenvolvimento `.xll`/`.dna` de builds antigos (`CryptoRtdXll.dll/.pdb`, `Binance.Net`, `CryptoExchange.Net`, `Newtonsoft.Json`, `WebSocket4Net`, `SuperSocket.ClientEngine`, `NLog`, `ExcelDna.Integration/Loader/ManagedHost`), sem tocar nos `*-packed.xll` atuais, `config.json`, logs, sample ou arquivos desconhecidos — evitando que DLLs soltas sombreiem os assemblies empacotados. O `config.json` do usuário nunca é sobrescrito — apenas `config.example.json` é instalado.

O instalador/desinstalador grava logs em `%TEMP%\Setup Log*.txt` e `%TEMP%\Uninstall Log*.txt` (`SetupLogging=yes`/`UninstallLogging=yes`); também é possível usar `/LOG="%TEMP%\CryptoRtdSetup.log"`.

Para remover: Painel de Controle → Aplicativos → CryptoRtd → Desinstalar, ou o atalho **Desinstalar CryptoRtd** na pasta `CryptoRtd` do Menu Iniciar. O desinstalador remove o auto-load, o ProgId `crypto` (somente quando aponta para os CLSIDs do CryptoRtd) e os CLSIDs em `HKCU`/`HKCU64`, em `HKEY_USERS\<SID>_Classes` e em `HKLM\Software\Classes` (quando acessível), sem tocar em NATSExcel/RedisExcel/CcxtExcel.

Para verificar o download:

```powershell
Get-FileHash .\CryptoRtdSetup-1.2.5.exe -Algorithm SHA256
# compare com a linha correspondente de SHA256SUMS.txt
```

`SHA256SUMS.txt` é gerado em ASCII com **LF puro** (sem CRLF/BOM); em Linux/WSL/Git Bash, no diretório dos artefatos:

```bash
sha256sum -c SHA256SUMS.txt
```

Em releases de tag (`v*`), o CI assina `SHA256SUMS.txt` com **cosign keyless** (OIDC do GitHub Actions, sem chave privada) e publica o bundle `SHA256SUMS.sigstore.json`; a attestation de build provenance do GitHub continua sendo publicada. O bundle autentica o `SHA256SUMS.txt`, que por sua vez lista os hashes dos demais arquivos. Para verificar (cosign 3.1.5+, com o bundle e o `SHA256SUMS.txt` no mesmo diretório):

```bash
cosign verify-blob \
  --bundle SHA256SUMS.sigstore.json \
  --certificate-identity-regexp 'https://github.com/rspadim/crypto-excel/.github/workflows/build.yml@refs/tags/.*' \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com \
  SHA256SUMS.txt
```

### Manual (XLL avulso)

1. Baixe `CryptoRtdXll64-packed.xll` (Excel 64 bits) ou `CryptoRtdXll-packed.xll` (Excel 32 bits).
2. No Excel: **Arquivo → Opções → Suplementos → Gerenciar: Suplementos do Excel → Ir → Procurar...** e selecione o `.xll` (ou abra o `.xll` com duplo clique).

## Configuração (`config.json`, sem variáveis de ambiente)

Todo o comportamento de runtime é configurado por um arquivo JSON. Ordem de resolução:

1. `config.json` **ao lado do XLL carregado** (se existir) — útil para instalações portáteis/testes isolados;
2. `%LOCALAPPDATA%\CryptoRtd\config.json`.

Se nenhum existir, os defaults embutidos são usados (o add-in não cria o arquivo automaticamente). Use [`config.example.json`](config.example.json) como base:

```json
{
  "log": {
    "level": "Info",
    "levels": { "Rtd": "Debug", "WebSocket": "Trace", "BinanceNet": "Warn" },
    "directory": "C:\\caminho\\logs",
    "nlogConfig": "C:\\caminho\\NLog.config"
  },
  "binance": { "apiKey": "", "secret": "" },
  "historyRefreshSec": 10,
  "conflateMs": 500,
  "allowInvalidTls": false
}
```

| Chave | Default | Descrição |
| --- | --- | --- |
| `log.level` | `Info` | Nível global: `Trace`, `Debug`, `Info`, `Warn`, `Error`, `Fatal`, `Off`; aliases `Verbose`/`All`, `Information`, `Warning`, `Critical`, `None`/`Disabled` e `0`–`6`. Inválido → aviso + `Info`. |
| `log.levels` | `{}` | Objeto `{"Logger":"Nivel"}`; nomes relativos a `CryptoRtd.` (`Rtd`, `WebSocket`, `BinanceNet`, `HistoryUdf`, `Startup`, etc.) ou `CryptoRtd.*`; aceita curingas (`Rtd*`, `*`). **O padrão mais específico vence o curinga** (ex.: `{"*":"Off","Rtd":"Trace"}` mantém `Rtd`), case-insensitive; nomes de logger duplicados (inclusive só por caixa) geram aviso e o último vence; loggers desconhecidos geram aviso. |
| `log.directory` | `%LOCALAPPDATA%\CryptoRtd\logs` | Diretório alternativo do log. Inválido/sem escrita → aviso + fallback (`%LOCALAPPDATA%\CryptoRtd\logs`, depois `%TEMP%\CryptoRtd\logs`). |
| `log.nlogConfig` | vazio | Caminho de um `NLog.config` XML padrão. Validado estritamente: XML inválido, arquivo ausente, caminho inválido, sem regras/targets ou **sem `FileTarget`** → aviso + fallback embutido. Quando válido, `${var:logDir}` aponta para o diretório de log e `LogFile` reflete o `FileTarget` customizado. Trate o XML como configuração confiável do usuário. |
| `binance.apiKey` / `binance.secret` | vazios | Credenciais opcionais da Binance (dados públicos não exigem). Se apenas uma for preenchida → aviso e credenciais desabilitadas. |
| `historyRefreshSec` | `10` | Cooldown (segundos, inteiro `1..3600`) de atualização real da UDF volátil `CRYPTORTD_HISTORY_VOLATILE`. Valores inválidos → aviso + `10`. |
| `conflateMs` | `500` | Janela mínima (inteiro `0..5000`) entre lotes de atualização RTD entregues ao Excel. Dentro da janela os updates são **conflitados** no `SubscriptionManager` (mantém apenas o valor mais recente por tópico/rota) e publicados juntos na próxima entrega; `0` desativa a conflação. Valores inválidos → aviso + `500`. |
| `allowInvalidTls` | `false` | Booleano. Quando `true`, ignora a validação de certificado TLS no processo (callback `ServicePointManager`) para permitir CAs privadas/proxy corporativo confiável; use com cautela e somente em rede confiável. `false`/inválido → validação padrão + aviso no inválido. |

**Conflação RTD:** o timer interno continua drenando o `SubscriptionManager` na cadência configurada, mas só chama `Topic.UpdateValue` quando `conflateMs` decorreu desde o último lote; valores intermediários do mesmo tópico são sobrescritos no store (o último valor sempre é entregue) e o relógio `CLOCK` respeita a mesma janela. O default `500 ms` reduz a frequência de recálculo do Excel (~2 Hz) sem perder o valor final.

Validação: JSON ausente usa defaults; JSON inválido (sintaxe, raiz não-objeto, chave duplicada inclusive quando difere só por maiúsculas/minúsculas em qualquer objeto — nesse caso são usados os defaults), tipos errados, chaves desconhecidas e valores fora da faixa geram avisos no log (logger `CryptoRtd.Config`, sempre gravados mesmo com nível `Off`/`Error`, além de fallback em `%TEMP%\CryptoRtd\logs\cryptortd-init-error.log`) e nunca derrubam o add-in. **Não há variáveis de ambiente de configuração**; apenas variáveis de sistema do Windows (`LOCALAPPDATA`, `TEMP`) são usadas para caminhos padrão e expansão opcional em `log.directory`/`log.nlogConfig`.

Os logs ficam em `%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log` (configurável por `log.directory`):

- **Rotação e disco:** arquivo diário e a cada **10 MB**; os anteriores vão para `archive\cryptortd.N.log`, mantendo **10 dias / 10 arquivos** (~110 MB). **Dados de mercado contínuos nunca são gravados em `Info`**: há algumas linhas por assinatura (`ConnectData`/`DisconnectData`, primeira conexão, `First value path=...`) e avisos/erros, nenhum log por tick. Múltiplos Excel compartilham o arquivo com segurança (`KeepFileOpen=true` + `ConcurrentWrites=true`: append atômico no fim do arquivo no NLog 5.4, com `pid=` em cada linha); o stress versionado `tests/Test-LogRotationStress.ps1` grava 3 processos ×12k linhas (~38 MB) na mesma pasta e valida layout/PIDs, integridade (sem linhas truncadas/duplicadas/malformadas), archives ≤10 (~10 MB, tolerância de poucas linhas em rotação concorrente) e retenção/soak. A retenção do NLog entre processos não garante fairness (um processo pode terminar antes e suas linhas serem descartadas primeiro); para isolamento estrito use `log.directory` distinto por instância. Mensagens do Binance.Net/CryptoExchange.Net preservam o nível original (`Warn`/`Error`/`Debug`).
- `ServerTerminate` faz flush do NLog e limpa o cache de histórico; ele sempre roda no fechamento/Quit (inclusive automação COM). **`AutoClose`:** no Excel-DNA 1.9 o Excel pode **não chamar** `AutoClose` no `Quit` via automação/COM (limitação conhecida); quando chamado (Excel interativo ou teste direto), registra `AutoClose` e faz `RtdLog.Shutdown()`/flush. `RtdLog.Shutdown()` permite reconfigurar/reinicializar os logs no mesmo processo. Avisos/erros repetidos de validação, retry e queda de WebSocket são deduplicados/throttled (janela de 60 s) para evitar rajadas no log; o `concurrentWrites` mantém o arquivo íntegro entre vários Excel e o stress versionado (`tests/Test-LogRotationStress.ps1`, 3 processos ×12k linhas/~38 MB, retenção cap e soak opcional) valida rotação/arquivos/retensão; o mutex do NLog não garante fairness (um processo pode terminar antes e suas linhas serem descartadas primeiro na retenção); para isolamento estrito use `log.directory` distinto por instância.

## Fórmulas RTD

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
| `BINANCE` | `=RTD("crypto",,"BINANCE",simbolo,campo)` | Ticker: `SYMBOL`, `BID`, `ASK`, `SPREAD`, `BID_SIZE`, `ASK_SIZE`, `LAST`, `PRICE`, `LAST_SIZE`, `OPEN`, `HIGH`, `LOW`, `VOL`, `QUOTE_VOL`, `FIRST_ID`, `LAST_ID`, `OPEN_TIME`, `CLOSE_TIME`, `CLOSE`, `VWAP`, `PRICE_CHANGE`, `PRICE%`, `TRADES`; `DRIFT` (segundos, número, atualizado periodicamente a cada ~30 s; erro não é cacheado permanentemente) |
| `BINANCE_DEPTH` | `=RTD("crypto",,"BINANCE_DEPTH",simbolo,campo,depth)` | `BID_DEPTH`, `ASK_DEPTH`, `BID_DEPTH_SIZE`, `ASK_DEPTH_SIZE` (`depth` obrigatório, 0 a 9) |
| `BINANCE_CANDLE` | `=RTD("crypto",,"BINANCE_CANDLE",simbolo,intervalo,campo)` | `OPEN`, `HIGH`, `LOW`, `CLOSE`, `OPEN_TIME`, `CLOSE_TIME`, `FINAL`, `VOL`, `QUOTE_VOL`, `TRADES`, `TAKE_BUY_VOL`, `TAKE_BUY_QUOTE_VOL`, `INTERVAL`, `EVENT`, `EVENT_TIME`, `SYMBOL`, `FIRST_ID`, `LAST_ID` |
| `BINANCE_TRADE` | `=RTD("crypto",,"BINANCE_TRADE",simbolo,campo)` | `SYMBOL`, `TRADE_ID`, `PRICE`, `QUANTITY`, `TRADE_TIME`, `FIRST_ID`, `LAST_ID`, `BUYER_IS_MAKER`, `IGNORE` |
| `COINBASE` (alias `GDAX`) | `=RTD("crypto",,"COINBASE",simbolo,campo)` | `BID`, `ASK`, `BID_SIZE`, `ASK_SIZE`, `LAST`, `LAST_SIZE`, `SIDE`, `OPEN`, `HIGH`, `LOW`, `VOL`, `VOL_30D`, `TRADE_ID`, `TIME`, `SYMBOL` (símbolo `BASE-QUOTE`, ex. `BTC-USD`; aliases `PRICE`/`LAST_PRICE`→`LAST`, `LAST_SIDE`→`SIDE`, `OPEN_24H`→`OPEN`, etc.) |
| `BINANCE_FUTURES` | `=RTD("crypto",,"BINANCE_FUTURES",simbolo,campo)` | Ticker: `SYMBOL`, `LAST`, `LAST_SIZE`, `OPEN`, `HIGH`, `LOW`, `VOL`, `QUOTE_VOL`, `VWAP`, `PRICE_CHANGE`, `PRICE%`, `TRADES`, `FIRST_ID`, `LAST_ID`, `OPEN_TIME`, `CLOSE_TIME`; top-of-book via `depth5@500ms` (2 Hz, `BID`, `ASK`, `BID_SIZE`, `ASK_SIZE`, `SPREAD`); mark price: `MARK_PRICE`, `INDEX_PRICE`, `FUNDING_RATE`, `NEXT_FUNDING_TIME`, `SETTLE_PRICE` |
| `BINANCE_FUTURES_DEPTH` | `=RTD("crypto",,"BINANCE_FUTURES_DEPTH",simbolo,campo,depth)` | `BID_DEPTH`, `ASK_DEPTH`, `BID_DEPTH_SIZE`, `ASK_DEPTH_SIZE` (`depth` 0–9) |
| `BINANCE_FUTURES_CANDLE` | `=RTD("crypto",,"BINANCE_FUTURES_CANDLE",simbolo,intervalo,campo)` | mesmos campos de candle acima |
| `BINANCE_FUTURES_TRADE` | `=RTD("crypto",,"BINANCE_FUTURES_TRADE",simbolo,campo)` | `SYMBOL`, `TRADE_ID`, `PRICE`, `QUANTITY`, `TRADE_TIME`, `FIRST_ID`, `LAST_ID`, `BUYER_IS_MAKER`, `EVENT_TIME` |
| `CLOCK` | `=RTD("crypto",,"CLOCK")` | relógio interno atualizado a ~1 Hz mesmo isolado/sem outros streams (não aceita argumentos extras) |

`intervalo` para candles: `0`=1m, `1`=3m, `2`=5m, `3`=15m, `4`=30m, `5`=1h, `6`=2h, `7`=4h, `8`=6h, `9`=8h, `10`=12h, `11`=1d, `12`=3d, `13`=1w, `14`=1M. A sintaxe documentada é `(origem, simbolo, intervalo, campo)`; a ordem legada `(origem, simbolo, campo, intervalo)` também é aceita quando o último argumento é um intervalo válido.

Observações:

- O campo `crypto` é o ProgId registrado automaticamente pelo XLL ao carregar no Excel (via `HKCU`), sem admin. Use um único caminho/versão do XLL por bitness na máquina: o último XLL carregado sobrescreve o caminho do `InprocServer32` até o desinstalador rodar (feche o Excel antes de desinstalar).
- `COINBASE` usa o feed público `wss://ws-feed.exchange.coinbase.com` (`GDAX` é aceito como alias legado). Erros do servidor são casados por `product_id` exato (sem invalidar produtos parecidos) e erros genéricos de subscribe são sinalizados.
- Futuros: `BINANCE_FUTURES*` usa USDⓈ-M (`fstream.binance.com`); `BINANCE_FUTURES_COIN*` cobre COIN-M (`dstream.binance.com`). Os aliases `BINANCE_FUTURES_USDM*` e `BINANCE_FUTURES_COINM*` valem para a origem base e também para os sufixos `_DEPTH`, `_CANDLE` e `_TRADE` (ex.: `BINANCE_FUTURES_USDM_DEPTH` → `BINANCE_FUTURES_DEPTH`).
- Símbolos são normalizados com `Trim()` + maiúsculas. Binance aceita letras/números Unicode (`\p{L}\p{N}`) com no máximo um `_` interno (ex.: `BTCUSDT`, `BTCUSD_PERP`, `币安人生USDT`), rejeitando `/`, espaço, `.`, `-`, `#`, `?`, controles e >30 chars; Coinbase exige `BASE-QUOTE` (`[A-Z0-9]{1,15}-[A-Z0-9]{1,15}`, ex. `BTC-USD`). Sintaxe CCXT (`BTC/USDT`) não é suportada e retorna `ERROR`.
- Símbolos sintaticamente válidos mas inexistentes são detectados por uma verificação assíncrona leve (`ticker/price` da Binance via `HttpClient`, timeout 4 s, single-flight/cache LRU limitado a 256 entradas por símbolo: definitivo 10 min, desconhecido 15 s; poda de expirados e limpeza em `ServerTerminate`/`RtdLog.Shutdown`) e retornam `ERROR: subscribe failed` curto, sem abrir WebSocket. Timeout/rate-limit (`null`) **não** é tratado como símbolo válido: spot e futuros repetem a validação com backoff (até 3 tentativas, revalidando o desconhecido) e, se continuar indisponível, retornam `ERROR: subscribe failed` sem abrir stream. Um símbolo validado cujo stream ainda não enviou dados (pares ilíquidos como `SEUR` ou contratos delivery sem negócio) permanece `<?>` até o primeiro valor, **sem watchdog terminal de primeiro valor** e sem falso `ERROR: subscribe failed`; erros vêm apenas de validação, assinatura/WS ou deserialização. `BINANCE_24H`/`BINANCE_HISTORY` retornam `ERROR: 24h/history request failed` e Coinbase `ERROR: subscribe failed`.
- **Limites/robustez:** até **64 streams ativos** por adaptador spot/futuros (campos do mesmo símbolo/espécie compartilham o stream); excedentes retornam `ERROR: stream limit reached` sem abrir socket. Conexões WebSocket usam timeout (5 s `ClientWebSocket` / 4 s `BaseSocket`), retry limitado com backoff e circuit breaker (8 falhas → aberto 8 s, falha rápida `ERROR: subscribe failed`), watchdog de conexão de 6 s para futuros (sem watchdog terminal de primeiro valor: stream válido ilíquido permanece `<?>` até dado). No spot, queda de conexão entra em loop de reconexão com backoff linear (máximo padrão 5 tentativas, teto de 30 s, socket novo via fábrica) e, se esgotar, remove o socket órfão, emite erro/closed, publica `ERROR: subscribe failed` nas células e descarta o socket; `Dispose`/`Stop` cancelam o loop sem reconexão pós-stop. Frames de erro/close/desconhecidos e falhas de deserialização publicam `ERROR: subscribe failed` e limpam o estado. `COINBASE` conecta lazily no primeiro subscribe (sem socket ocioso em workbooks só-Binance), desconecta quando ocioso e no reconnect normal envia na 1ª tentativa (até 8 tentativas em falha). O timer de entrega RTD é 500 ms (~2 Hz) com coalescência por célula; futuros usam top-of-book `depth5@500ms` em vez do `@bookTicker` sem throttle (reduz muito CPU/rede) e o `RawWebSocketClient` coalesce rajadas (100 ms, entrega o último quadro); com muitas células/streams a CPU ainda cresce proporcionalmente (reduza campos/streams se necessário).
- Payloads parciais/inválidos (spot, futuros e `BINANCE_24H`) não publicam `0`/`false`/`1970`/`DateTime.MinValue`/`1m` falsos: o campo permanece `<?>` até chegar valor válido. Valores ausentes/inválidos de futuros (`r=""`, `T=0`, tokens ausentes) seguem a mesma regra; o modelo vendor `Binance24HPrice` é anulável para preservar presença.
- Campos não implementados, intervalos fora de `0..14`, `depth` fora de `0..9`, argumentos extras, origem inválida ou limite inválido retornam uma mensagem curta `ERROR: ...` e **não** abrem stream. `<!>` é o fallback interno de campo não suportado. `CLOCK` aceita somente `=RTD("crypto",,"CLOCK")`.
- Entrada `2026/12/19` (v1.2.4): release assina `SHA256SUMS.txt` com cosign keyless (bundle `SHA256SUMS.sigstore.json`, action/SHA e cosign fixados, mantendo a attestation de build provenance) e documenta a verificação; instalador ganha E2E real de instalação/desinstalação silenciosa em diretório temporário com espaços/acentos (backup/restauração exata de `HKCU`/`HKU`, XLL 64/32 bits, preservação de `config.json`/logs/arquivos/ProgIds de terceiros, limpeza de auto-load/COM/Uninstall e da pasta vazia); rotação NLog multi-processo tem stress versionado (3 processos ×12k linhas ~38 MB, sem linhas truncadas/duplicadas/malformadas, PIDs no layout, archives ≤10 MB, retenção cap e soak opcional de 60–120 s com memória/handles) e o `FileTarget` interno passou a `KeepFileOpen=true`+`ConcurrentWrites=true` (append atômico no NLog 5.4) após o soak detectar perda rara com `KeepFileOpen=false`; Protected View/MOTW tem script opcional (`Zone.Identifier`, Excel próprio, sem cache antes de Habilitar Edição, `fullCalcOnLoad=1`) e `Test-SampleStructure.py` cobre 39 checagens (formatos, larguras, wrap, links, abas/activeTab, erros/`###`, ausência de cache em fórmulas).
- Entrada `2026/12/18` (v1.2.3): sample com `Formula usada` em texto (sem RTD duplicado), UDFs dinâmicas lado a lado (limite 1..500), formatos visuais/percentual/data-hora, larguras/freeze/impressão, orientação de Protected View; UDF ignora linhas inválidas e aceita tokens numéricos em qualquer cultura; sanitização UTF-16/line separators; NLog wrappers/relativos/fallback e níveis `?`×`*`; instalador com `SuppressibleMsgBox`, aviso de bitness e atalho “Desinstalar CryptoRtd”; testes offline/live ampliados e estáticos de sample/instalador.
- Entrada `2026/12/17` (v1.2.2): correção do loop de reconexão spot no vendor (backoff/limite/notificação/limpeza de órfão e fechamento durante `Connect()`), validação de símbolo com retry/erro claro, cache de validação com LRU/TTL/clear, descarte de `WebException.Response`, `SHA256SUMS.txt` LF puro validado por `sha256sum -c` e harness adversarial com listas válidas/inválidas separadas. Streams válidos ilíquidos permanecem `<?>` até o primeiro dado (sem watchdog terminal de primeiro valor).
- Entrada `2026/12/17` (v1.2.1): `BID`/`ASK`/`BID_SIZE`/`ASK_SIZE`/`SPREAD` de futuros vêm do `depthUpdate` top-of-book via stream `@depth5@500ms` (rota `/public/ws/` em USD-M e `dstream.binance.com/ws/` em COIN-M; 2 Hz, sem o custo de CPU do `@bookTicker` sem throttle); `SETTLE_PRICE` lê `P` (estimated settle price); timestamps de Coinbase/24H são convertidos para hora local como os da Binance; `CLOSE` do ticker spot é o fechamento anterior (`PrevDayClosePrice`), igual ao `BINANCE_24H`; `INTERVAL` de candle é a string canônica (`1m`...`1M`); depth limpa níveis antigos quando o livro encolhe/vem vazio.
- Legado: `BINANCE_24H` faz uma consulta REST por instrumento (com cache por instrumento e tratamento de erro padronizado; não atualiza continuamente). `BINANCE_HISTORY` aceita `(origem, símbolo, [campo], [limite])`, com campos `SYMBOL`, `TRADE_ID`, `PRICE`, `QUANTITY`, `TRADE_TIME`, `IS_BEST_MATCH` e `BUYER_IS_MAKER`; para evitar o limite de 255 caracteres de strings RTD do Excel, **somente `limite=1` é aceito** e o retorno é o valor escalar do campo escolhido no trade mais recente (`limite > 1` retorna `ERROR: use CRYPTORTD_HISTORY UDF for limit > 1`). Para tabelas históricas use as UDFs abaixo.
- **Limites do Excel (não é bug do XLL):** argumentos RTD muito longos (ex.: campo com 300 caracteres) ou `=RTD("crypto")` sem a assinatura completa são rejeitados pelo próprio Excel (`HRESULT 0x800A03EC`) antes de chegar ao XLL; quando a chamada chega ao XLL, os erros são mensagens curtas `ERROR: ...` (≤ ~120 chars). O Excel também limita strings RTD a 255 caracteres — por isso a tabela histórica é retornada por UDF `object[,]`.

## Histórico em tabela — UDFs `CRYPTORTD_HISTORY` e `CRYPTORTD_HISTORY_VOLATILE`

O Excel limita strings retornadas por RTD a 255 caracteres (por isso `BINANCE_HISTORY` via RTD é apenas escalar com limite 1). Para dados tabulares históricos, o CryptoRtd oferece duas UDFs públicas registradas na categoria **CryptoRtd**, que retornam uma matriz `object[,]` (sem o limite de 255 chars):

```excel
=CRYPTORTD_HISTORY("BTCUSDT", 100)
=CRYPTORTD_HISTORY_VOLATILE("BTCUSDT", 100)
```

- **`CRYPTORTD_HISTORY(instrument, [limit])`** — **não volátil** (`IsVolatile=false`): atualiza com **Ctrl+Alt+F9**, `Application.CalculateFull()`, `Application.CalculateFullRebuild()`, mudança de argumentos/precedentes ou macro. **Importante (testado no Excel 16.0):** um F9 simples/`Application.Calculate()` em célula limpa **não recalcula** UDF não volátil; use `Application.CalculateFullRebuild` (ou Ctrl+Alt+F9) para refresh garantido. Permite refresh explícito (single-flight + micro-cache de ~1,5 s para várias células da mesma rajada, sem cooldown longo).
- **`CRYPTORTD_HISTORY_VOLATILE(instrument, [limit])`** — **volátil** (`IsVolatile=true`): recalcula nos cálculos/F9 automáticos, porém com **contenção forte**: cache por `(instrument, limit)` + cooldown `historyRefreshSec` do `config.json` (default 10 s, faixa 1..3600) **ancorado na conclusão do fetch** (não expira durante o próprio fetch), single-flight/deduplicação concorrente (várias células/chaves compartilham a mesma task), backoff de rate limit da Binance, timeout e erro cacheado curto. N recálculos dentro do cooldown retornam o cache sem nova requisição HTTP. O cache é **compacto** (sem `object[,]`/objetos boxed retidos), com TTL de inatividade 1 h, limite de 128 entradas/8 MB estimados e eviction LRU, e é limpo em `ServerTerminate`/`RtdLog.Shutdown`. Há **limite global** de 4 fetches concorrentes/fila 64 (excesso retorna `#N/A` curto) e orçamento de bloqueio por lote de `min(2 s, max(300 ms, historyRefreshSec/2))`; chaves distintas em excesso retornam `#N/A` e continuam em background para o próximo recálculo.
- **Argumentos:** `instrument` Binance Spot (mesmas regras de símbolo/Unicode, trim+uppercase; inválido → `#VALUE!`); `limit` opcional inteiro `1..500` (default `100`; vazio/omitido = default; texto/negativo/zero/>500/não inteiro → `#VALUE!`). Erros de rede/API/limite retornam `#N/A` (curto, cacheado) e nunca derrubam o Excel.
- **Retorno:** matriz com cabeçalho `SYMBOL | TRADE_ID | PRICE | QUANTITY | TRADE_TIME | IS_BEST_MATCH | BUYER_IS_MAKER` e uma linha por trade (até `limit`; a primeira linha é sempre o cabeçalho, inclusive com 0 trades). `TRADE_TIME` é `DateTime` local; preços/quantidades são `decimal`; flags são booleanas. Linhas parciais/inválidas do JSON (id/preço/quantidade/tempo/flags ausentes ou inválidos, tempo em segundos etc.) são ignoradas — nunca viram `0`/`false`/`1899`/`1970`; payload sem linhas válidas retorna só o cabeçalho. Em Excel 365 com arrays dinâmicos a fórmula em célula única (ex.: `B10` e `J10` na amostra) derrama a tabela e acompanha `limite` 1..500; em versões antigas selecione `B10:H<1+limite>` (ou `J10:P<1+limite>`) e confirme com Ctrl+Shift+Enter. A planilha de exemplo traz a aba **`Historico UDF`** com os dois exemplos dinâmicos lado a lado e instruções.
- **Refresh/macro:** **Ctrl+Alt+F9**, `Application.CalculateFull()` ou `Application.CalculateFullRebuild()` (e mudança de argumentos/precedentes) atualiza `CRYPTORTD_HISTORY`; **F9 simples/`Application.Calculate()` em célula limpa não recalcula UDF não volátil**. `CRYPTORTD_HISTORY_VOLATILE` atualiza nos recálculos respeitando `historyRefreshSec`. Exemplo curto de macro VBA:

```vba
Sub AtualizarHistorico()
    Application.CalculateFullRebuild
End Sub
```

- **Formatação na planilha de exemplo:** a coluna “Fórmula usada” das abas RTD é **texto estático** (`=RTD(...)`) para copiar, sem duplicar chamadas RTD ao vivo; campos de tempo (`TIME`/`CLOCK`/`NEXT_FUNDING_TIME`/`TRADE_TIME`) e `PRICE%` usam formatos de data/hora e percentual (os valores subjacentes são data/hora do Excel e fração, ex.: `0,025` = `2,5%`); a tabela UDF tem colunas largas e formatos legíveis (`TRADE_ID` inteiro, `TRADE_TIME` data/hora).
- **Modo de Exibição Protegido:** ao abrir o arquivo baixado, o Excel pode manter o sample em Protected View (fórmulas não calculam e o XLL não carrega); clique em **Habilitar Edição**. A amostra mostra essa orientação e `fullCalcOnLoad=1` força o recálculo após habilitar.
- **Logs:** a UDF não grava `Info` por chamada/recálculo; apenas `Debug` para buscas reais e `Warn`/`Error` throttled para falhas, sempre sanitizados. É thread-safe com RTD/timer e usa timeout/deadline de rede (o wait não é mais fixo de 20 s).

## Logs e diagnóstico (resumo)

- Arquivo padrão `%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log`; diretório/rotação configuráveis por `config.json` (`log.directory` etc.); rotação diária/10 MB, retenção 10 dias/10 arquivos (~110 MB).
- Níveis/overrides por `log.level` e `log.levels`; padrão específico vence curinga, case-insensitive, `Off` silencia.
- XML NLog externo via `log.nlogConfig` deve conter um `FileTarget`; caso contrário há aviso e fallback embutido. O `LogFile` reportado no startup é o caminho do `FileTarget` customizado quando válido.
- `ServerTerminate` faz flush do NLog e limpa o cache UDF; `AutoClose` pode não ser invocado pelo Excel-DNA 1.9 em Quit COM (limitação documentada) e, quando chamado, faz log + `RtdLog.Shutdown()`; `RtdLog.Shutdown()` permite reinit/reload no mesmo processo. Avisos/erros repetidos são throttled por 60 s; rotação simultânea entre vários Excel não é coordenada (use `log.directory` por instância se precisar isolamento).
- Para diagnóstico de célula com `#N/A`, `N/A`, `<?>` ou `ERROR:`: reproduza, feche o Excel e envie o `cryptortd.log` (e `archive`, se existir). Se o log não existir, o XLL não foi carregado pelo Excel.

## Testes

Testes persistentes ficam em [`tests/`](tests/README.md). Requisitos para o script de testes: .NET SDK (restore/build; CI usa 8.0.404), PowerShell e **Python 3** no PATH (`python` ou `py -3`; usado apenas por `Test-SampleStructure.py`, que usa só a biblioteca padrão — não precisa de `openpyxl`). Se o Python 3 não estiver disponível, `Run-HistoryTests.ps1` encerra com mensagem explícita; o console `CryptoRtd.Tests.exe --offline` continua executável sem Python:

```powershell
# Offline determinísticos (config.json, UDFs, cultura, futuros, Coinbase, validação, shutdown, vendor)
powershell -ExecutionPolicy Bypass -File .\tests\Run-HistoryTests.ps1

# Offline + live opcional de rede Binance (SKIP se offline)
powershell -ExecutionPolicy Bypass -File .\tests\Run-HistoryTests.ps1 -Live
```

O CI executa os testes offline no runner Windows após o build/verificação dos XLLs, valida a estrutura/visual do sample (`tests/Test-SampleStructure.py`, 39 checagens), invariantes do instalador (`tests/Test-InstallerStatic.ps1`), o stress de rotação de logs multi-processo (`tests/Test-LogRotationStress.ps1`: 3 processos na mesma pasta/config isolada, sem linhas truncadas/duplicadas/malformadas, archives ~10 MB, retenção cap e soak opcional `-SoakSeconds 60`), gera `SHA256SUMS.txt` em ASCII/LF puro e o valida com `tests/Test-Sha256Sums.ps1` e `sha256sum -c` (Git Bash), e roda `tests/Test-InstallerUpgrade.ps1` (upgrade/`[InstallDelete]` em cópia isolada) e `tests/Test-InstallerE2E.ps1` (instalação/desinstalação silenciosa real com snapshot/restauração exata de `HKCU`/`HKU`, usando `/TASKS=""` e `/NOCLOSEAPPLICATIONS`, sem tocar o Excel do usuário). Em tags `v*`, o release assina `SHA256SUMS.txt` com cosign keyless e publica `SHA256SUMS.sigstore.json` além dos artefatos. Testes ao vivo de Excel COM (fanout, UDF/F9/spill, sample, concorrência, CPU/memória, fechamento) são opcionais via `tests/Run-ExcelComTests.ps1`; `tests/Test-ProtectedView.ps1` cobre o fluxo Protected View/MOTW em Excel próprio (fecha sem editar/salvar; se a política bloquear, imprime SKIP e o passo manual; feche o Excel antes).

## O que foi corrigido em relação ao `itsff/crypto-rtd`

- Empacotado como XLL Excel-DNA (DLLs gerenciadas dentro do próprio `.xll`, usando `Pack="true"`).
- Dados públicos sem exigência de credenciais; credenciais opcionais apenas em `config.json` (`binance.apiKey`/`secret`).
- Parse de `BINANCE_CANDLE` aceita `(origin, instrument, interval, field)` e a ordem antiga `(origin, instrument, field, interval)`; 4º argumento numérico só em origens depth/candle; validação estrita de símbolos/intervalos/depth/limites/args.
- Projeto .NET Framework 4.8 com dependências vendorizadas (`Binance.Net` e `CryptoExchange.Net` dos forks do `mdvx`), `packages.lock.json`/restore `--locked-mode` no CI e dependências fixadas.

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
iscc "/DAppVersion=1.2.5" "installer\CryptoRtd.iss"
```

Gera `installer\output\CryptoRtdSetup-1.2.5.exe`.

## CI/CD

- `.github/workflows/build.yml`: valida a tag `vX.Y.Z` contra `<Version>` do `.csproj`, restaura com `--locked-mode`, compila o XLL em Windows, verifica PE (64/32 bits) e a **tabela de recursos PE** (`ASSEMBLY_LZMA`, `ASSEMBLY`, `DNA`) nos **dois** XLLs via `.github/scripts/verify-xll.ps1`, verifica a versão do assembly e do instalador, executa os testes offline (`tests/`), o stress de rotação multi-processo, gera `SHA256SUMS.txt`, roda os testes de instalador (upgrade/`[InstallDelete]` e E2E silencioso real com snapshot/restore de registro), publica um único artefato e, em tags `v*`, instala cosign fixado (`sigstore/cosign-installer` por SHA completo + `v3.1.5`), assina `dist/SHA256SUMS.txt` keyless gerando `dist/SHA256SUMS.sigstore.json`, verifica o bundle com `--certificate-identity-regexp` do workflow e emissor OIDC do GitHub Actions, mantém a attestation de build provenance (`actions/attest-build-provenance`) e cria a GitHub Release com XLLs, instalador versionado + `CryptoRtdSetup.exe` (link estável), planilha de exemplo, README, LICENSE, `config.example.json`, `THIRD-PARTY-NOTICES.md`, `SHA256SUMS.txt` e `SHA256SUMS.sigstore.json`. Actions fixadas por SHA e Inno Setup fixado em 6.7.1.
- `.github/workflows/pages.yml`: build e deploy separados; build só tem `contents: read` + `pages: read` e instala o MkDocs a partir de `requirements-pages.txt` com `--require-hashes`; apenas o deploy recebe `pages: write`/`id-token: write`.

## Estrutura

```
src/CryptoRtdXll/      projeto Excel-DNA (XLL)
vendor/                Binance.Net e CryptoExchange.Net vendorizados (MIT)
installer/             script Inno Setup + README do instalador
samples/               planilha de exemplo (4 abas: Binance RTD, Coinbase RTD, Binance Futures RTD, Historico UDF)
tests/                 testes persistentes offline/live opcionais
docs/                  página do projeto (MkDocs Material)
.github/workflows/     CI/CD (build, release, pages)
THIRD-PARTY-NOTICES.md licenças completas das dependências empacotadas
config.example.json    exemplo do config.json schema
```

## Créditos e licença

- Projeto original: [`itsff/crypto-rtd`](https://github.com/itsff/crypto-rtd) (Filip Frącz / Marc Deveaux) — MIT.
- Dependências vendorizadas: forks [`mdvx/Binance.Net`](https://github.com/mdvx/Binance.Net) e [`mdvx/CryptoExchange.Net`](https://github.com/mdvx/CryptoExchange.Net), originais de JKorf — MIT.
- [Excel-DNA](https://excel-dna.net/) — zlib; [NLog](https://nlog-project.org/) — BSD-3-Clause; [Newtonsoft.Json](https://www.newtonsoft.com/json) — MIT; [WebSocket4Net](https://github.com/kerryjiang/WebSocket4Net) e [SuperSocket.ClientEngine](https://github.com/kerryjiang/SuperSocket.ClientEngine) — Apache-2.0.
- Textos completos em [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).
- Empacotamento XLL, instalador e CI/CD inspirados no [`rspadim/RedisExcel`](https://github.com/rspadim/RedisExcel) — MIT.

Licença: [MIT](LICENSE).

## Autor, contato e aviso do Windows

Projeto mantido por **Roberto Spadim** — [rspadim@gmail.com](mailto:rspadim@gmail.com).

Os executáveis e XLLs não usam certificado Authenticode comercial, então o Windows/SmartScreen pode mostrar **“Editor desconhecido”**. Isso é esperado para este projeto gratuito e de código aberto: clique em **Mais informações → Executar assim mesmo**. A integridade pode ser conferida em `SHA256SUMS.txt` e na assinatura keyless `SHA256SUMS.sigstore.json` (cosign/Sigstore, publicada na release), além do código-fonte.
