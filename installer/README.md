# Instalador CryptoRtd

Instalador [Inno Setup 6](https://jrsoftware.org/isinfo.php) por usuário (sem admin) para o add-in CryptoRtd XLL.

## O que faz

1. Verifica o pré-requisito .NET Framework 4.8 (`Release >= 528040`) e mostra mensagem clara se faltar.
2. Detecta a bitness do Office instalado (64 ou 32 bits) lendo `ClickToRun\Configuration\Platform` em `HKLM64`/`HKLM`/`HKLM32`/`HKCU` e `Bitness` em `HKCU`/`HKLM`, com fallback para `IsWin64` (registrado no log do instalador).
3. Copia os arquivos para a pasta escolhida (padrão `%LOCALAPPDATA%\CryptoRtd`, privada do usuário) e mantém apenas o XLL compatível (`CryptoRtdXll64-packed.xll` ou `CryptoRtdXll-packed.xll`). `UsePreviousAppDir=no`: upgrades de v1.1.x instalados em `C:\CryptoRtd` passam a usar o diretório privado; o instalador remove o auto-load antigo e tenta apagar os arquivos conhecidos da pasta legada `C:\CryptoRtd` (sem tocar em outros arquivos). No diretório de destino, `[InstallDelete]` remove DLLs/PDBs/XML gerenciados soltos e `.xll`/`.dna` de desenvolvimento antigos (`CryptoRtdXll`, `Binance.Net`, `CryptoExchange.Net`, `Newtonsoft.Json`, `WebSocket4Net`, `SuperSocket.ClientEngine`, `NLog`, `ExcelDna.Integration/Loader/ManagedHost`) antes de copiar os `*-packed.xll` atuais; `config.json`, logs, sample e arquivos desconhecidos do usuário são preservados (testado por `tests/Test-InstallerUpgrade.ps1`).
4. Registra o XLL como add-in de auto-load do Excel em `HKCU\Software\Microsoft\Office\<versao>\Excel\Options` (`OPEN` / `OPENn`), com o caminho entre aspas, comparação case-insensitive/trim e remoção de entradas antigas do CryptoRtd por nome exato do arquivo (preserva NATSExcel/RedisExcel/CcxtExcel). Se o registro falhar, avisa e registra no log.
5. Copia a planilha de exemplo `CryptoRtd-Sample.xlsx` (4 abas: `Binance RTD`, `Coinbase RTD`, `Binance Futures RTD`, `Historico UDF`), `LEIA-ME.md`, `LICENSE`, `THIRD-PARTY-NOTICES.md` e `config.example.json`. **O `config.json` do usuário nunca é sobrescrito** — ele fica em `%LOCALAPPDATA%\CryptoRtd\config.json` ou ao lado do XLL e é criado/editado pelo usuário a partir do exemplo.
6. Opcionalmente abre a planilha de exemplo ao final.

O instalador e o desinstalador geram logs em `%TEMP%\Setup Log*.txt` / `%TEMP%\Uninstall Log*.txt` (`SetupLogging=yes`/`UninstallLogging=yes`); também aceitam `/LOG="%TEMP%\CryptoRtdSetup.log"`. O filtro do Restart Manager inclui `*.xll` (`CloseApplicationsFilter`), avisando/fechando o Excel em uso durante upgrade/desinstalação.

A configuração de runtime do XLL é feita exclusivamente por `config.json` (sem variáveis de ambiente): `log.level`, `log.levels`, `log.directory`, `log.nlogConfig`, `binance.apiKey`, `binance.secret`, `historyRefreshSec` (cooldown da UDF volátil `CRYPTORTD_HISTORY_VOLATILE`, default 10 s), `conflateMs` (janela de conflação RTD → Excel, default 500 ms, `0` desativa) e `allowInvalidTls` (booleano, default `false`; ignora validação TLS apenas em rede/proxy confiável). Veja o schema completo no README principal e em `config.example.json`.

O XLL é autocontido: todas as DLLs gerenciadas (Binance.Net, CryptoExchange.Net, Newtonsoft.Json, WebSocket4Net, SuperSocket.ClientEngine e NLog) já estão empacotadas dentro do `.xll`. As licenças completas estão em `THIRD-PARTY-NOTICES.md`.

## Modo silencioso

```powershell
CryptoRtdSetup-1.2.5.exe /VERYSILENT /SUPPRESSMSGBOXES
```

A pasta padrão é `%LOCALAPPDATA%\CryptoRtd`; para outro diretório privado do usuário use, por exemplo, `/DIR="%LOCALAPPDATA%\CryptoRtdDev"`. Para não registrar o auto-load:

```powershell
CryptoRtdSetup-1.2.5.exe /VERYSILENT /SUPPRESSMSGBOXES /TASKS=""
```

## Desinstalação

O desinstalador remove o add-in do auto-load do Excel (comparando o nome exato do arquivo, case-insensitive) e apaga o ProgId `crypto` **somente quando `crypto\CLSID` aponta para os CLSIDs do CryptoRtd** (fixo `{0C4B8374-4DDF-3328-BE1B-77A613C4464A}` ou legado `{6CB82B03-9067-350B-B12E-AC69C8499FD7}`), preservando um ProgId `crypto` de terceiros; remove os CLSIDs fixo/legado em `HKCU\Software\Classes`, `HKCU64\Software\Classes` (quando 64 bits), `HKEY_USERS\<SID>_Classes` e `HKLM\Software\Classes`/`HKLM64\Software\Classes`; remove os arquivos instalados. Feche o Excel antes de desinstalar.

## Build

```powershell
iscc "/DAppVersion=1.2.5" "installer\CryptoRtd.iss"
```

Saída: `installer\output\CryptoRtdSetup-1.2.5.exe`. O `ProductVersion`/`FileVersion` do executável refletem a versão informada em `/DAppVersion` (`VersionInfoVersion`, `VersionInfoCompany`, `VersionInfoDescription`, `VersionInfoOriginalFileName` etc.). Testes do instalador: `powershell -File tests\Test-InstallerUpgrade.ps1` (upgrade/`[InstallDelete]` em cópia isolada) e `powershell -File tests\Test-InstallerE2E.ps1` (E2E silencioso real com snapshot/restauração exata de `HKCU`/`HKU`, XLL 64/32 bits, preservação de config/log/terceiros e limpeza de COM/auto-load/pasta vazia; requer build Release + este `.exe`).

No CI, `CryptoRtdSetup.exe` (cópia sem versão) também é publicado na release para o link estável `releases/latest/download/CryptoRtdSetup.exe`, junto com `SHA256SUMS.txt`, `SHA256SUMS.sigstore.json` (assinatura keyless cosign do `SHA256SUMS.txt`, verificável com `cosign verify-blob` — veja o README principal), `config.example.json` e `THIRD-PARTY-NOTICES.md`.

## Autor, contato e aviso do Windows

Projeto mantido por **Roberto Spadim** — [rspadim@gmail.com](mailto:rspadim@gmail.com).

Os executáveis e XLLs não usam certificado Authenticode comercial, então o Windows/SmartScreen pode mostrar **“Editor desconhecido”**. Isso é esperado para este projeto gratuito e de código aberto: clique em **Mais informações → Executar assim mesmo**. A integridade pode ser conferida em `SHA256SUMS.txt` e na assinatura keyless `SHA256SUMS.sigstore.json` (cosign/Sigstore, publicada na release), além do código-fonte.
