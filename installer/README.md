# Instalador CryptoRtd

Instalador [Inno Setup 6](https://jrsoftware.org/isinfo.php) por usuário (sem admin) para o add-in CryptoRtd XLL.

## O que faz

1. Verifica o pré-requisito .NET Framework 4.8 (`Release >= 528040`) e mostra mensagem clara se faltar.
2. Detecta a bitness do Office instalado (64 ou 32 bits) lendo `ClickToRun\Configuration\Platform` em `HKLM64`/`HKLM`/`HKLM32`/`HKCU` e `Bitness` em `HKCU`/`HKLM`, com fallback para `IsWin64` (registrado no log do instalador).
3. Copia os arquivos para a pasta escolhida (padrão `%LOCALAPPDATA%\CryptoRtd`, privada do usuário) e mantém apenas o XLL compatível (`CryptoRtdXll64-packed.xll` ou `CryptoRtdXll-packed.xll`).
4. Registra o XLL como add-in de auto-load do Excel em `HKCU\Software\Microsoft\Office\<versao>\Excel\Options` (`OPEN` / `OPENn`), com o caminho entre aspas, comparação case-insensitive/trim e remoção de entradas antigas do CryptoRtd por nome exato do arquivo (preserva NATSExcel/RedisExcel/CcxtExcel). Se o registro falhar, avisa e registra no log.
5. Copia a planilha de exemplo `CryptoRtd-Sample.xlsx` (abas Binance Spot, Coinbase e Binance Futures), `LEIA-ME.md`, `LICENSE` e `THIRD-PARTY-NOTICES.md`.
6. Opcionalmente abre a planilha de exemplo ao final.

O instalador e o desinstalador geram logs em `%TEMP%\Setup Log*.txt` / `%TEMP%\Uninstall Log*.txt` (`SetupLogging=yes`/`UninstallLogging=yes`); também aceitam `/LOG="%TEMP%\CryptoRtdSetup.log"`. O filtro do Restart Manager inclui `*.xll` (`CloseApplicationsFilter`), avisando/fechando o Excel em uso durante upgrade/desinstalação.

Os logs de diagnóstico do XLL ficam em `%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log` (rotação diária/10 MB, retenção de 10 dias). Configure com `CRYPTORTD_LOG_LEVEL`, `CRYPTORTD_LOG_LEVELS`, `CRYPTORTD_LOG_DIR` ou `CRYPTORTD_NLOG_CONFIG` (veja o README principal).

O XLL é autocontido: todas as DLLs gerenciadas (Binance.Net, CryptoExchange.Net, Newtonsoft.Json, WebSocket4Net, SuperSocket.ClientEngine e NLog) já estão empacotadas dentro do `.xll`. As licenças completas estão em `THIRD-PARTY-NOTICES.md`.

## Modo silencioso

```powershell
CryptoRtdSetup-1.2.0.exe /VERYSILENT /SUPPRESSMSGBOXES
```

A pasta padrão é `%LOCALAPPDATA%\CryptoRtd`; para outro diretório privado do usuário use `/DIR="%LOCALAPPDATA%\CryptoRtd"`. Para não registrar o auto-load:

```powershell
CryptoRtdSetup-1.2.0.exe /VERYSILENT /SUPPRESSMSGBOXES /TASKS=""
```

## Desinstalação

O desinstalador remove o add-in do auto-load do Excel (comparando o nome exato do arquivo, case-insensitive) e apaga o ProgId `crypto` e os CLSIDs registrados pelo Excel-DNA (fixo `{0C4B8374-4DDF-3328-BE1B-77A613C4464A}` e legado `{6CB82B03-9067-350B-B12E-AC69C8499FD7}`) em `HKCU\Software\Classes`, `HKCU64\Software\Classes` (quando 64 bits), `HKEY_USERS\<SID>_Classes` e `HKLM\Software\Classes`/`HKLM64\Software\Classes`; remove os arquivos instalados. Feche o Excel antes de desinstalar.

## Build

```powershell
iscc "/DAppVersion=1.2.0" "installer\CryptoRtd.iss"
```

Saída: `installer\output\CryptoRtdSetup-1.2.0.exe`. O `ProductVersion`/`FileVersion` do executável refletem a versão informada em `/DAppVersion` (`VersionInfoVersion`, `VersionInfoCompany`, `VersionInfoDescription` etc.).

No CI, `CryptoRtdSetup.exe` (cópia sem versão) também é publicado na release para o link estável `releases/latest/download/CryptoRtdSetup.exe`, junto com `SHA256SUMS.txt` e `THIRD-PARTY-NOTICES.md`.
