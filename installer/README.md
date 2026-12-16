# Instalador CryptoRtd

Instalador [Inno Setup 6](https://jrsoftware.org/isinfo.php) por usuário (sem admin) para o add-in CryptoRtd XLL.

## O que faz

1. Detecta a bitness do Office instalado (64 ou 32 bits).
2. Copia os arquivos para a pasta escolhida (padrão `C:\CryptoRtd`) e mantém apenas o XLL compatível (`CryptoRtdXll64-packed.xll` ou `CryptoRtdXll-packed.xll`).
3. Registra o XLL como add-in de auto-load do Excel em `HKCU\Software\Microsoft\Office\<versao>\Excel\Options` (`OPEN` / `OPENn`), removendo entradas antigas do CryptoRtd.
4. Copia a planilha de exemplo `CryptoRtd-Sample.xlsx` e o `LEIA-ME.md`.
5. Opcionalmente abre a planilha de exemplo ao final.

Os logs de diagnóstico do XLL ficam em `%LOCALAPPDATA%\CryptoRtd\logs\cryptortd.log` (rotação diária/10 MB, retenção de 10 dias). Configure com `CRYPTORTD_LOG_LEVEL`, `CRYPTORTD_LOG_LEVELS`, `CRYPTORTD_LOG_DIR` ou `CRYPTORTD_NLOG_CONFIG` (veja o README principal).

O XLL é autocontido: todas as DLLs gerenciadas (Binance.Net, CryptoExchange.Net, Newtonsoft.Json, WebSocket4Net, SuperSocket.ClientEngine e NLog) já estão empacotadas dentro do `.xll`.

## Modo silencioso

```powershell
CryptoRtdSetup-1.1.1.exe /VERYSILENT /SUPPRESSMSGBOXES /DIR="C:\CryptoRtd"
```

Para não registrar o auto-load:

```powershell
CryptoRtdSetup-1.1.1.exe /VERYSILENT /SUPPRESSMSGBOXES /DIR="C:\CryptoRtd" /TASKS=""
```

## Desinstalação

O desinstalador remove o add-in do auto-load do Excel, apaga o ProgId `crypto` e o CLSID registrados pelo Excel-DNA em `HKCU` (nas duas views de registro) e remove os arquivos instalados.

## Build

```powershell
iscc "/DAppVersion=1.1.1" "installer\CryptoRtd.iss"
```

Saída: `installer\output\CryptoRtdSetup-1.1.1.exe`.

No CI, `CryptoRtdSetup.exe` (cópia sem versão) também é publicado na release para o link estável `releases/latest/download/CryptoRtdSetup.exe`.
