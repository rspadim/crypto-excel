# Cotações de criptomoedas ao vivo no seu Excel

**Baixe, instale e abra a planilha pronta. Sem programar, sem cadastro e sem conta em exchange.**

[Baixar instalador para Windows](https://github.com/rspadim/crypto-excel/releases/download/v1.2.5/CryptoRtdSetup-1.2.5.exe){ .md-button .md-button--primary }
[Baixar planilha de exemplo](https://github.com/rspadim/crypto-excel/releases/download/v1.2.5/CryptoRtd-Sample.xlsx){ .md-button }

**Versão 1.2.5** · Excel 64 ou 32 bits · Não precisa de administrador

---

## Como começar em 3 passos

1. **Baixe o instalador** e abra o arquivo `CryptoRtdSetup-1.2.5.exe`.
2. **Siga o assistente até o final.** O instalador confere o .NET Framework 4.8, reconhece sozinho se o seu Excel é 64 ou 32 bits, instala em `%LOCALAPPDATA%\CryptoRtd` (pasta privada do usuário) e deixa o CryptoRtd pronto para carregar.
3. **Abra a planilha de exemplo** (marque a opção no final do instalador ou abra `CryptoRtd-Sample.xlsx`). As cotações aparecem e passam a se atualizar sozinhas nas abas **`Binance RTD`**, **`Coinbase RTD`** e **`Binance Futures RTD`**, e a aba **`Historico UDF`** traz exemplos das UDFs de histórico em tabela.

!!! tip "Quero ver outro par de criptomoedas"
    Na planilha de exemplo, altere o símbolo na célula **B4** da aba desejada (por exemplo, `BTCUSDT`, `ETHUSDT` ou `SOLUSDT`; `BTC-USD` na aba Coinbase) e pressione **Enter**. O resto da planilha é atualizado automaticamente.

## O que você recebe

- **Planilha pronta:** não precisa montar fórmulas nem conhecer programação.
- **Cotações ao vivo:** compra, venda, spread, máxima, mínima, volume, variação, profundidade do livro e candles.
- **Atualização automática:** os valores mudam conforme o mercado, sem precisar clicar em nada.
- **Histórico em tabela:** UDFs `CRYPTORTD_HISTORY` (não volátil, atualiza com Ctrl+Alt+F9/`CalculateFullRebuild`/mudança de precedente/macro) e `CRYPTORTD_HISTORY_VOLATILE` (volátil com cooldown configurável) retornam os trades em matriz, sem o limite de 255 caracteres do RTD.
- **Sem conta nem API:** são dados públicos de mercado; não é preciso criar conta na exchange nem informar chaves (credenciais opcionais ficam em `config.json`).
- **Vários mercados:** Binance Spot, Binance Futures (USDⓈ-M e COIN-M) e Coinbase.
- **Funciona no seu Excel:** Excel 64 ou 32 bits em Windows 10/11 (o .NET Framework 4.8 necessário já vem com o Windows; o instalador avisa se faltar).

## Dúvidas frequentes

### Preciso saber criar fórmulas ou programar?

Não. A planilha de exemplo já vem pronta. Se quiser criar suas próprias fórmulas ou usar as UDFs de histórico, os detalhes estão no final desta página.

### Apareceu `#N/A`, `<?>` ou `ERROR:` e os valores não atualizam?

1. Feche e abra o Excel novamente.
2. Confira em **Arquivo → Opções → Suplementos → Gerenciar: Suplementos do Excel → Ir...** se o `CryptoRtdXll64-packed.xll` (ou `CryptoRtdXll-packed.xll` no Excel 32 bits) está marcado.
3. Se a planilha abriu em **Modo de Exibição Protegido**, clique em **Habilitar Edição** — a amostra traz essa orientação visível e `fullCalcOnLoad=1` para recarregar/recalcular o XLL e as UDFs.
4. Confira se o símbolo está no formato da exchange (`BTCUSDT`, `BTC-USD`, `BTCUSD_PERP`) e se o campo/intervalo existem. Símbolos inexistentes, campos inválidos ou argumentos extras retornam `ERROR: ...` em vez de abrir conexões.
5. Se o problema continuar, feche o Excel e envie o arquivo de log (veja abaixo).

### Onde fica o log para pedir ajuda?

O CryptoRtd grava um histórico simples (sem dados de mercado contínuos) em:

```text
%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log
```

Para pedir suporte, feche o Excel e envie esse arquivo `cryptortd.log` (e a pasta `archive`, se existir) junto com uma descrição do que aconteceu. Ele não cresce sem controle: é rotacionado a cada 10 MB/dia e mantém apenas os últimos 10 dias. O instalador e o desinstalador também gravam logs em `%TEMP%\Setup Log*.txt` e `%TEMP%\Uninstall Log*.txt`.

### Preciso pagar algo ou ter conta na Binance/Coinbase?

Não. O CryptoRtd é gratuito e de código aberto (licença MIT), exibe dados públicos de mercado e não exige cadastro nem chaves de API. Credenciais opcionais da Binance podem ser informadas em `config.json` (`binance.apiKey`/`binance.secret`).

### Como desinstalar?

Em **Configurações → Aplicativos → Aplicativos instalados**, procure **CryptoRtd** e clique em **Desinstalar** (ou use o atalho **Desinstalar CryptoRtd** no Menu Iniciar). O Excel deve estar fechado.

---

## Para usuários avançados

??? note "Detalhes técnicos: fórmulas, UDFs, config.json, logs, instalação manual e créditos"

    ### Downloads

    | Arquivo | Versão 1.2.5 | Sempre a última versão |
    | --- | --- | --- |
    | Instalador (detecta Excel 64/32 bits) | [`CryptoRtdSetup-1.2.5.exe`](https://github.com/rspadim/crypto-excel/releases/download/v1.2.5/CryptoRtdSetup-1.2.5.exe) | [`CryptoRtdSetup.exe`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdSetup.exe) |
    | XLL para Excel 64 bits | [`CryptoRtdXll64-packed.xll`](https://github.com/rspadim/crypto-excel/releases/download/v1.2.5/CryptoRtdXll64-packed.xll) | [`CryptoRtdXll64-packed.xll`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll64-packed.xll) |
    | XLL para Excel 32 bits | [`CryptoRtdXll-packed.xll`](https://github.com/rspadim/crypto-excel/releases/download/v1.2.5/CryptoRtdXll-packed.xll) | [`CryptoRtdXll-packed.xll`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll-packed.xll) |
    | Planilha de exemplo | [`CryptoRtd-Sample.xlsx`](https://github.com/rspadim/crypto-excel/releases/download/v1.2.5/CryptoRtd-Sample.xlsx) | [`CryptoRtd-Sample.xlsx`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtd-Sample.xlsx) |
    | Checksums | [`SHA256SUMS.txt`](https://github.com/rspadim/crypto-excel/releases/download/v1.2.5/SHA256SUMS.txt) | [`SHA256SUMS.txt`](https://github.com/rspadim/crypto-excel/releases/latest/download/SHA256SUMS.txt) |
    | Assinatura keyless (cosign bundle) | [`SHA256SUMS.sigstore.json`](https://github.com/rspadim/crypto-excel/releases/download/v1.2.5/SHA256SUMS.sigstore.json) | [`SHA256SUMS.sigstore.json`](https://github.com/rspadim/crypto-excel/releases/latest/download/SHA256SUMS.sigstore.json) |

    Instalação silenciosa (pasta padrão `%LOCALAPPDATA%\CryptoRtd`):

    ```powershell
    CryptoRtdSetup-1.2.5.exe /VERYSILENT /SUPPRESSMSGBOXES
    ```

    Para outro diretório privado do usuário: `/DIR="%LOCALAPPDATA%\CryptoRtdDev"`. Atualizações de v1.1.x em `C:\CryptoRtd` migram para `%LOCALAPPDATA%\CryptoRtd` e limpam os arquivos conhecidos da pasta legada; no destino, o `[InstallDelete]` remove DLLs/PDBs/XML gerenciados soltos e artefatos `.xll`/`.dna` de desenvolvimento antigos, preservando os `*-packed.xll`, `config.json`, logs, sample e arquivos desconhecidos.

    Para conferir a integridade:

    ```powershell
    Get-FileHash .\CryptoRtdSetup-1.2.5.exe -Algorithm SHA256
    ```

    `SHA256SUMS.txt` usa ASCII com LF puro (sem CRLF/BOM); em Linux/WSL/Git Bash rode `sha256sum -c SHA256SUMS.txt` no diretório dos artefatos.

    Em tags `v*`, o release também publica a assinatura keyless **cosign** (`SHA256SUMS.sigstore.json`) do `SHA256SUMS.txt` (além da attestation de build provenance do GitHub). Para verificar o bundle (cosign 3.1.5+):

    ```bash
    cosign verify-blob \
      --bundle SHA256SUMS.sigstore.json \
      --certificate-identity-regexp 'https://github.com/rspadim/crypto-excel/.github/workflows/build.yml@refs/tags/.*' \
      --certificate-oidc-issuer https://token.actions.githubusercontent.com \
      SHA256SUMS.txt
    ```


    Instalação manual do XLL: baixe o arquivo compatível com o seu Excel e abra-o em **Arquivo → Opções → Suplementos → Gerenciar: Suplementos do Excel → Ir... → Procurar...**.

    ### Fórmulas RTD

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

    Origens: `BINANCE`, `BINANCE_DEPTH`, `BINANCE_CANDLE`, `BINANCE_TRADE`, `BINANCE_FUTURES` (+ `_DEPTH`, `_CANDLE`, `_TRADE`), `BINANCE_FUTURES_COIN` (+ `_DEPTH`, `_CANDLE`, `_TRADE`), `COINBASE` (alias `GDAX`) e `CLOCK` (somente sem argumentos extras). Aliases `BINANCE_FUTURES_USDM*`/`BINANCE_FUTURES_COINM*` valem para a origem base e os sufixos `_DEPTH`/`_CANDLE`/`_TRADE`. Intervalos de candle: `0`=1m, `1`=3m, `2`=5m, `3`=15m, `4`=30m, `5`=1h, `6`=2h, `7`=4h, `8`=6h, `9`=8h, `10`=12h, `11`=1d, `12`=3d, `13`=1w, `14`=1M. Depth: `0` a `9` (obrigatório em origens `_DEPTH`).

    Lista completa de campos, origens e observações: [`README.md`](https://github.com/rspadim/crypto-excel/blob/main/README.md). Campos não implementados, argumentos extras, símbolos inexistentes e valores fora das faixas retornam uma mensagem curta `ERROR: ...`; `<!>` é o fallback interno de campo não suportado. `CLOCK` isola ~1 Hz; `BINANCE_HISTORY` via RTD aceita somente `limite=1` e retorna o valor escalar do campo escolhido (para tabelas use as UDFs); `DRIFT` retorna segundos (atualizado periodicamente). Limites/robustez: até 64 streams ativos por adaptador spot/futuros (`ERROR: stream limit reached` acima disso), timeouts de conexão 5 s/4 s, retry/backoff com circuit breaker 8 falhas/8 s, validação de símbolo assíncrona com single-flight/cache e Coinbase lazy no primeiro subscribe; o timer RTD entrega a ~2 Hz (500 ms) com coalescência e futuros usam top-of-book `depth5@500ms` (2 Hz) + coalescência de rajadas para reduzir CPU com muitas células. O Excel rejeita campos RTD muito longos/`=RTD("crypto")` inválido com `0x800A03EC` antes do XLL. `THIRD-PARTY-NOTICES.md` traz as licenças completas (Excel-DNA zlib, NLog BSD-3, Newtonsoft.Json MIT, WebSocket4Net/SuperSocket Apache-2.0, Binance.Net/CryptoExchange.Net MIT).

    ### Histórico em tabela (UDFs)

    ```excel
    =CRYPTORTD_HISTORY("BTCUSDT", 100)          ' não volátil: Ctrl+Alt+F9/CalculateFull*/mudança de argumentos
    =CRYPTORTD_HISTORY_VOLATILE("BTCUSDT", 100) ' volátil com cooldown historyRefreshSec
    ```

    Ambas retornam matriz `object[,]` com cabeçalho `SYMBOL | TRADE_ID | PRICE | QUANTITY | TRADE_TIME | IS_BEST_MATCH | BUYER_IS_MAKER` e até `limit` trades (`limit` opcional `1..500`, default `100`; inválido → `#VALUE!`; erro de rede/API → `#N/A`). `CRYPTORTD_HISTORY` é `IsVolatile=false`: no Excel 16.0 testado, `Application.Calculate()`/F9 simples em célula limpa não o recalcula — use **Ctrl+Alt+F9 / `Application.CalculateFull` / `Application.CalculateFullRebuild`**, mudança de precedente/argumentos ou macro (`Sub Atualizar() : Application.CalculateFullRebuild : End Sub`). `CRYPTORTD_HISTORY_VOLATILE` é `IsVolatile=true` e usa cache compacto por `(instrument, limit)` com TTL 1 h/128 entradas/8 MB e LRU, cooldown `historyRefreshSec` (default 10 s, faixa 1..3600) ancorado na conclusão do fetch, single-flight, backoff de rate limit, timeout/deadline e erro cacheado curto — recálculos dentro do cooldown não geram novas requisições. Limites globais: 4 fetches concorrentes/fila 64 com backpressure `#N/A`, orçamento de bloqueio por lote `min(2 s, max(300 ms, historyRefreshSec/2))` e cache limpo em `ServerTerminate`/`RtdLog.Shutdown`. A planilha de exemplo tem a aba **`Historico UDF`** com ambas (em versões sem arrays dinâmicos, confirme o intervalo como fórmula matricial Ctrl+Shift+Enter).

    ### Configuração (`config.json`, sem variáveis de ambiente)

    Todo o runtime é configurado por JSON, resolvido nesta ordem: `config.json` ao lado do XLL carregado (se existir) ou `%LOCALAPPDATA%\CryptoRtd\config.json`. Se ausente, usa defaults embutidos. Exemplo em `config.example.json`:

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

    - `log.level`: `Info` padrão; `Trace`, `Debug`, `Info`, `Warn`, `Error`, `Fatal`, `Off`; aliases `Verbose`/`All`, `Information`, `Warning`, `Critical`, `None`/`Disabled` e `0`–`6`. Inválido → aviso + `Info`.
    - `log.levels`: overrides por logger (objeto JSON, ex. `{"Rtd":"Debug","WebSocket":"Trace","BinanceNet":"Warn","HistoryUdf":"Debug"}`), aceita `*`/`Rtd*`; padrão mais específico vence curinga, case-insensitive, nomes de logger duplicados (inclusive só por caixa) geram aviso e o último vence, desconhecidos geram aviso, `Off` silencia.
    - `log.directory`: diretório do log; inválido/sem escrita → aviso + fallback `%LOCALAPPDATA%\CryptoRtd\logs`/`%TEMP%\CryptoRtd\logs`.
    - `log.nlogConfig`: XML NLog externo; validado estritamente (XML inválido, ausente, sem regras/targets ou sem `FileTarget` → aviso + fallback embutido). Quando válido, `${var:logDir}` aponta para o diretório de log e `LogFile` reflete o `FileTarget` customizado; trate como configuração confiável do usuário.
    - `binance.apiKey`/`binance.secret`: credenciais opcionais (dados públicos não exigem); incompletas → aviso e desabilitadas.
    - `historyRefreshSec`: cooldown da UDF volátil em segundos (inteiro 1..3600, default 10); inválido → aviso + 10.
    - `conflateMs`: conflação dos updates RTD em ms (inteiro 0..5000, default 500; `0` desativa). O add-in acumula o valor mais recente por tópico no store e entrega um único lote ao Excel por janela, reduzindo recálculos “frenéticos” sem perder o último valor; inválido → aviso + 500.
    - `allowInvalidTls`: booleano (default `false`). Quando `true`, ignora validação de certificado TLS no processo (CAs privadas/proxy corporativo confiável); `false`/inválido → validação padrão + aviso no inválido. Use somente em rede confiável.
    - JSON inválido/tipos errados/chaves desconhecidas/valores fora da faixa geram avisos (logger `CryptoRtd.Config`, sempre gravados mesmo com `Off`/`Error`, e fallback em `%TEMP%\CryptoRtd\logs\cryptortd-init-error.log`) e nunca derrubam o Excel. Chaves duplicadas em qualquer objeto, inclusive diferindo apenas por maiúsculas/minúsculas, geram aviso e usam os defaults (em `log.levels`, duplicata de nome de logger é resolvida pelo último com aviso).

    ### Configuração dos logs (detalhes)

    - Arquivo padrão: `%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log` (rotação diária e a cada 10 MB; retenção de 10 dias / 10 arquivos em `archive\`, limite ~110 MB).
    - Dados de mercado contínuos não são gravados em `Info`: somente algumas linhas por assinatura (conexão, primeiro valor, desconexão), avisos e erros. A UDF de histórico só registra `Debug` em buscas reais e `Warn`/`Error` em falhas.
    - `ServerTerminate` faz flush do NLog e limpa o cache de histórico; `AutoClose` pode não ser chamado pelo Excel-DNA 1.9 no Quit via automação/COM (limitação conhecida), mas quando chamado registra e faz `RtdLog.Shutdown()`; `RtdLog.Shutdown()` permite reconfigurar/reiniciar no mesmo processo. Avisos/erros repetidos são deduplicados/throttled (60 s); o `FileTarget` interno usa `KeepFileOpen=true` + `ConcurrentWrites=true` (append atômico no NLog 5.4) e a rotação entre processos é coberta pelo stress versionado (`tests/Test-LogRotationStress.ps1`, 3 processos/arquivos ~10 MB/retensão/soak); a retenção do NLog não garante fairness (um processo pode terminar antes e suas linhas serem descartadas primeiro) — para isolamento estrito use `log.directory` por instância.

    ### Versão, código, testes e licenças

    **Confiabilidade (v1.2.5):** reconexão spot com backoff/limite e `ERROR: subscribe failed` em vez de célula congelada (inclusive fechamento durante `Connect()`); validação de símbolos com retry e streams válidos ilíquidos permanecem `<?>` até o primeiro dado, sem falso `ERROR`; cache de validação LRU/limpo no shutdown; checksums em LF puro assinados com cosign keyless (`SHA256SUMS.sigstore.json`, mantendo a attestation de build provenance); instalador validado por E2E silencioso real em diretório temporário com backup/restauração exata de registro; rotação de logs multi-processo testada com 3 processos (integridade/retenção/soak) e `FileTarget` interno ajustado para `KeepFileOpen=true`+`ConcurrentWrites=true` (append atômico) após o soak detectar perda rara com `KeepFileOpen=false`; Protected View/MOTW validado com Excel próprio (sem cache de fórmulas antes de Habilitar Edição e `fullCalcOnLoad=1`). A planilha de exemplo traz “Fórmula usada” em texto (sem RTD duplicado), UDFs dinâmicas (limite 1..500), formatos visuais legíveis para datas, percentuais e IDs e 39 checagens estruturais/visuais (formatos, larguras, wrap, links, abas/activeTab, erros/`###`, ausência de cache).

    Versão atual: [v1.2.5](https://github.com/rspadim/crypto-excel/releases/tag/v1.2.5) · [CHANGELOG](https://github.com/rspadim/crypto-excel/blob/main/CHANGELOG.md) · [Código no GitHub](https://github.com/rspadim/crypto-excel). Testes persistentes offline/live em `tests/` (`powershell -ExecutionPolicy Bypass -File .\tests\Run-HistoryTests.ps1`; requer PowerShell, .NET SDK e Python 3 no PATH para o teste estrutural do sample — somente stdlib, sem `openpyxl`). Testes opcionais: instalador E2E (`tests\Test-InstallerE2E.ps1`), rotação multi-processo (`tests\Test-LogRotationStress.ps1`, soak `-SoakSeconds 60`) e Protected View (`tests\Test-ProtectedView.ps1`, feche o Excel antes; aceita `-SkipExcel` para só estáticas).

    Licença MIT. Créditos: [`itsff/crypto-rtd`](https://github.com/itsff/crypto-rtd) (Filip Frącz / Marc Deveaux), forks `mdvx/Binance.Net` e `mdvx/CryptoExchange.Net`, [Excel-DNA](https://excel-dna.net/), [NLog](https://nlog-project.org/), [Newtonsoft.Json](https://www.newtonsoft.com/json), [WebSocket4Net](https://github.com/kerryjiang/WebSocket4Net) e [SuperSocket.ClientEngine](https://github.com/kerryjiang/SuperSocket.ClientEngine). Textos completos em [`THIRD-PARTY-NOTICES.md`](https://github.com/rspadim/crypto-excel/blob/main/THIRD-PARTY-NOTICES.md).

## Autor, contato e aviso do Windows

Projeto mantido por **Roberto Spadim** — [rspadim@gmail.com](mailto:rspadim@gmail.com).

Os executáveis e XLLs não usam certificado Authenticode comercial, então o Windows/SmartScreen pode mostrar **“Editor desconhecido”**. Isso é esperado para este projeto gratuito e de código aberto: clique em **Mais informações → Executar assim mesmo**. A integridade pode ser conferida em `SHA256SUMS.txt` e na assinatura keyless `SHA256SUMS.sigstore.json` (cosign/Sigstore, publicada na release), além do código-fonte.
