# Cotações de criptomoedas ao vivo no seu Excel

**Baixe, instale e abra a planilha pronta. Sem programar, sem cadastro e sem conta em exchange.**

[Baixar instalador para Windows](https://github.com/rspadim/crypto-excel/releases/download/v1.2.0/CryptoRtdSetup-1.2.0.exe){ .md-button .md-button--primary }
[Baixar planilha de exemplo](https://github.com/rspadim/crypto-excel/releases/download/v1.2.0/CryptoRtd-Sample.xlsx){ .md-button }

**Versão 1.2.0** · Excel 64 ou 32 bits · Não precisa de administrador

---

## Como começar em 3 passos

1. **Baixe o instalador** e abra o arquivo `CryptoRtdSetup-1.2.0.exe`.
2. **Siga o assistente até o final.** O instalador confere o .NET Framework 4.8, reconhece sozinho se o seu Excel é 64 ou 32 bits, instala em `%LOCALAPPDATA%\CryptoRtd` (pasta privada do usuário) e deixa o CryptoRtd pronto para carregar.
3. **Abra a planilha de exemplo** (marque a opção no final do instalador ou abra `CryptoRtd-Sample.xlsx`). As cotações aparecem e passam a se atualizar sozinhas nas abas Binance Spot, Coinbase e Binance Futures.

!!! tip "Quero ver outro par de criptomoedas"
    Na planilha de exemplo, altere o símbolo na célula **B4** da aba desejada (por exemplo, `BTCUSDT`, `ETHUSDT` ou `SOLUSDT`; `BTC-USD` na aba Coinbase) e pressione **Enter**. O resto da planilha é atualizado automaticamente.

## O que você recebe

- **Planilha pronta:** não precisa montar fórmulas nem conhecer programação.
- **Cotações ao vivo:** compra, venda, spread, máxima, mínima, volume, variação, profundidade do livro e candles.
- **Atualização automática:** os valores mudam conforme o mercado, sem precisar clicar em nada.
- **Sem conta nem API:** são dados públicos de mercado; não é preciso criar conta na exchange nem informar chaves.
- **Vários mercados:** Binance Spot, Binance Futures (USDⓈ-M e COIN-M) e Coinbase.
- **Funciona no seu Excel:** Excel 64 ou 32 bits em Windows 10/11 (o .NET Framework 4.8 necessário já vem com o Windows; o instalador avisa se faltar).

## Dúvidas frequentes

### Preciso saber criar fórmulas ou programar?

Não. A planilha de exemplo já vem pronta. Se quiser criar suas próprias fórmulas, os detalhes estão no final desta página.

### Apareceu `#N/A`, `<?>` ou `ERROR:` e os valores não atualizam?

1. Feche e abra o Excel novamente.
2. Confira em **Arquivo → Opções → Suplementos → Gerenciar: Suplementos do Excel → Ir...** se o `CryptoRtdXll64-packed.xll` (ou `CryptoRtdXll-packed.xll` no Excel 32 bits) está marcado.
3. Se a planilha abriu em **Modo de Exibição Protegido**, clique em **Habilitar Edição**.
4. Confira se o símbolo está no formato da exchange (`BTCUSDT`, `BTC-USD`, `BTCUSD_PERP`) e se o campo/intervalo existem. Campos inválidos ou argumentos extras retornam `ERROR: ...` em vez de abrir conexões.
5. Se o problema continuar, feche o Excel e envie o arquivo de log (veja abaixo).

### Onde fica o log para pedir ajuda?

O CryptoRtd grava um histórico simples (sem dados de mercado contínuos) em:

```text
%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log
```

Para pedir suporte, feche o Excel e envie esse arquivo `cryptortd.log` (e a pasta `archive`, se existir) junto com uma descrição do que aconteceu. Ele não cresce sem controle: é rotacionado a cada 10 MB/dia e mantém apenas os últimos 10 dias. O instalador e o desinstalador também gravam logs em `%TEMP%\Setup Log*.txt` e `%TEMP%\Uninstall Log*.txt`.

### Preciso pagar algo ou ter conta na Binance/Coinbase?

Não. O CryptoRtd é gratuito e de código aberto (licença MIT), exibe dados públicos de mercado e não exige cadastro nem chaves de API.

### Como desinstalar?

Em **Configurações → Aplicativos → Aplicativos instalados**, procure **CryptoRtd** e clique em **Desinstalar** (ou use o atalho de desinstalação no Menu Iniciar). O Excel deve estar fechado.

---

## Para usuários avançados

??? note "Detalhes técnicos: fórmulas, logs, instalação manual e créditos"

    ### Downloads

    | Arquivo | Versão 1.2.0 | Sempre a última versão |
    | --- | --- | --- |
    | Instalador (detecta Excel 64/32 bits) | [`CryptoRtdSetup-1.2.0.exe`](https://github.com/rspadim/crypto-excel/releases/download/v1.2.0/CryptoRtdSetup-1.2.0.exe) | [`CryptoRtdSetup.exe`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdSetup.exe) |
    | XLL para Excel 64 bits | [`CryptoRtdXll64-packed.xll`](https://github.com/rspadim/crypto-excel/releases/download/v1.2.0/CryptoRtdXll64-packed.xll) | [`CryptoRtdXll64-packed.xll`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll64-packed.xll) |
    | XLL para Excel 32 bits | [`CryptoRtdXll-packed.xll`](https://github.com/rspadim/crypto-excel/releases/download/v1.2.0/CryptoRtdXll-packed.xll) | [`CryptoRtdXll-packed.xll`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtdXll-packed.xll) |
    | Planilha de exemplo | [`CryptoRtd-Sample.xlsx`](https://github.com/rspadim/crypto-excel/releases/download/v1.2.0/CryptoRtd-Sample.xlsx) | [`CryptoRtd-Sample.xlsx`](https://github.com/rspadim/crypto-excel/releases/latest/download/CryptoRtd-Sample.xlsx) |
    | Checksums | [`SHA256SUMS.txt`](https://github.com/rspadim/crypto-excel/releases/download/v1.2.0/SHA256SUMS.txt) | [`SHA256SUMS.txt`](https://github.com/rspadim/crypto-excel/releases/latest/download/SHA256SUMS.txt) |

    Instalação silenciosa (pasta padrão `%LOCALAPPDATA%\CryptoRtd`):

    ```powershell
    CryptoRtdSetup-1.2.0.exe /VERYSILENT /SUPPRESSMSGBOXES
    ```

    Para conferir a integridade:

    ```powershell
    Get-FileHash .\CryptoRtdSetup-1.2.0.exe -Algorithm SHA256
    ```

    Instalação manual do XLL: baixe o arquivo compatível com o seu Excel e abra-o em **Arquivo → Opções → Suplementos → Gerenciar: Suplementos do Excel → Ir... → Procurar...**.

    ### Fórmulas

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

    Origens: `BINANCE`, `BINANCE_DEPTH`, `BINANCE_CANDLE`, `BINANCE_TRADE`, `BINANCE_FUTURES` (+ `_DEPTH`, `_CANDLE`, `_TRADE`), `BINANCE_FUTURES_COIN` (+ `_DEPTH`, `_CANDLE`, `_TRADE`), `COINBASE` (alias `GDAX`) e `CLOCK`. Aliases `BINANCE_FUTURES_USDM*`/`BINANCE_FUTURES_COINM*` valem para a origem base e os sufixos `_DEPTH`/`_CANDLE`/`_TRADE`. Intervalos de candle: `0`=1m, `1`=3m, `2`=5m, `3`=15m, `4`=30m, `5`=1h, `6`=2h, `7`=4h, `8`=6h, `9`=8h, `10`=12h, `11`=1d, `12`=3d, `13`=1w, `14`=1M. Depth: `0` a `9` (obrigatório em origens `_DEPTH`).

    Lista completa de campos, origens e observações: [`README.md`](https://github.com/rspadim/crypto-excel/blob/main/README.md). Campos não implementados, argumentos extras e valores fora das faixas retornam uma mensagem curta `ERROR: ...`; `<!>` é o fallback interno de campo não suportado. `THIRD-PARTY-NOTICES.md` no repositório/release traz as licenças completas (Excel-DNA zlib, NLog BSD-3, Newtonsoft.Json MIT, WebSocket4Net/SuperSocket Apache-2.0, Binance.Net/CryptoExchange.Net MIT).

    ### Configuração dos logs

    - Arquivo: `%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log` (rotação diária e a cada 10 MB; retenção de 10 dias / 10 arquivos em `archive\`, limite ~110 MB).
    - `CRYPTORTD_LOG_LEVEL`: nível global (`Info` padrão; `Trace`, `Debug`, `Info`, `Warn`, `Error`, `Fatal`, `Off`; aliases `Verbose`/`All`, `Information`, `Warning`, `Critical`, `None`/`Disabled` e `0`–`6`).
    - `CRYPTORTD_LOG_LEVELS`: overrides por logger, ex.: `Rtd=Debug;WebSocket=Trace;BinanceNet=Warn;Startup=Off` (aceita `*`; o padrão mais específico vence o curinga, ex. `*=Off;Rtd=Trace`; nomes/níveis case-insensitive; `Off` silencia).
    - `CRYPTORTD_LOG_DIR`: diretório alternativo do log (fallback `%TEMP%\CryptoRtd\logs`).
    - `CRYPTORTD_NLOG_CONFIG`: caminho de um `NLog.config` XML padrão (ou `%LOCALAPPDATA%\CryptoRtd\NLog.config`), que substitui a configuração embutida quando válido (com regras e targets); `${var:logDir}` aponta para o diretório de log. Config inválida gera aviso e fallback.
    - Dados de mercado contínuos não são gravados em `Info`: somente algumas linhas por assinatura (conexão, primeiro valor, desconexão), avisos e erros.

    ### Versão, código e licenças

    Versão atual: [v1.2.0](https://github.com/rspadim/crypto-excel/releases/tag/v1.2.0) · [CHANGELOG](https://github.com/rspadim/crypto-excel/blob/main/CHANGELOG.md) · [Código no GitHub](https://github.com/rspadim/crypto-excel).

    Licença MIT. Créditos: [`itsff/crypto-rtd`](https://github.com/itsff/crypto-rtd) (Filip Frącz / Marc Deveaux), forks `mdvx/Binance.Net` e `mdvx/CryptoExchange.Net`, [Excel-DNA](https://excel-dna.net/), [NLog](https://nlog-project.org/), [Newtonsoft.Json](https://www.newtonsoft.com/json), [WebSocket4Net](https://github.com/kerryjiang/WebSocket4Net) e [SuperSocket.ClientEngine](https://github.com/kerryjiang/SuperSocket.ClientEngine). Textos completos em [`THIRD-PARTY-NOTICES.md`](https://github.com/rspadim/crypto-excel/blob/main/THIRD-PARTY-NOTICES.md).
