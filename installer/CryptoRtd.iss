; CryptoRtd installer + uninstaller (Inno Setup 6).
;
; Build:  iscc /DAppVersion=1.2.4 .\installer\CryptoRtd.iss
; CI builds it on every run and attaches CryptoRtdSetup-<version>.exe and the
; stable copy CryptoRtdSetup.exe to v* tag releases (see .github/workflows/build.yml).
;
; Per-user install (no admin): copies the packed XLL matching the Office
; bitness into %LOCALAPPDATA%\CryptoRtd, registers the XLL as an Excel
; auto-load add-in (HKCU) and optionally opens the sample workbook. The
; Excel-DNA add-in registers its own ProgId ("crypto") under HKCU when Excel
; loads it.

#define AppName "CryptoRtd"
#define AppPublisher "Roberto Spadim"
#define AppContact "rspadim@gmail.com"
#define AppUrl "https://github.com/rspadim/crypto-excel"
#ifndef AppVersion
  #define AppVersion "1.2.4"
#endif
#ifndef BuildDir
  #define BuildDir "..\src\CryptoRtdXll\bin\Release\net48\publish"
#endif
#ifndef RepoRoot
  #define RepoRoot ".."
#endif

[Setup]
AppId={{9E6B7B5D-4A2F-4A63-8B7D-6E1F3C9D2A41}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppContact={#AppContact}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
DefaultDirName={localappdata}\CryptoRtd
; Always default to the per-user private directory, including when upgrading from v1.1.x.
UsePreviousAppDir=no
DefaultGroupName={#AppName}
DisableDirPage=no
; Per-user install (no admin): the add-in registers its own COM ProgId under HKCU.
PrivilegesRequired=lowest
AllowNoIcons=yes
OutputDir={#RepoRoot}\installer\output
OutputBaseFilename=CryptoRtdSetup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; Include packed XLLs in Restart Manager detection.
CloseApplicationsFilter=*.exe,*.dll,*.chm,*.xll
SetupLogging=yes
UninstallLogging=yes
UninstallDisplayName={#AppName} {#AppVersion}
UninstallDisplayIcon={uninstallexe}
LicenseFile={#RepoRoot}\LICENSE
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany={#AppPublisher}
VersionInfoCopyright=Copyright (c) 2017-2026 CryptoRtd contributors
VersionInfoDescription={#AppName} Setup
VersionInfoProductName={#AppName}
VersionInfoTextVersion={#AppVersion}
VersionInfoOriginalFileName=CryptoRtdSetup-{#AppVersion}.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[CustomMessages]
english.OpenSample=Open the sample workbook (CryptoRtd-Sample.xlsx) at the end
english.GroupAddin=Excel:
english.TaskAutoLoadDesc=Register CryptoRtd so Excel loads it automatically (recommended)
english.NeedsNet48=CryptoRtd requires .NET Framework 4.8 (or later).%n%nInstall .NET Framework 4.8 from https://dotnet.microsoft.com/download/dotnet-framework/net48 and run setup again.
english.AutoLoadFailed=The CryptoRtd add-in was installed, but automatic loading in Excel could not be registered (no Excel/Office registry keys found or registry write failed). Register the XLL manually in Excel: File > Options > Add-ins > Excel Add-ins > Browse.
english.BitnessUndetected=Office bitness could not be detected; defaulting to %1.

brazilianportuguese.OpenSample=Abrir a planilha de exemplo (CryptoRtd-Sample.xlsx) ao final
brazilianportuguese.GroupAddin=Excel:
brazilianportuguese.TaskAutoLoadDesc=Registrar o CryptoRtd para o Excel carregar automaticamente (recomendado)
brazilianportuguese.NeedsNet48=O CryptoRtd requer .NET Framework 4.8 (ou superior).%n%nInstale o .NET Framework 4.8 em https://dotnet.microsoft.com/download/dotnet-framework/net48 e execute o instalador novamente.
brazilianportuguese.AutoLoadFailed=O add-in CryptoRtd foi instalado, mas o carregamento automático no Excel não pôde ser registrado. Registre o XLL manualmente no Excel: Arquivo > Opções > Suplementos > Suplementos do Excel > Procurar.
brazilianportuguese.BitnessUndetected=Não foi possível detectar a arquitetura do Office; usando %1 como padrão.

spanish.OpenSample=Abrir el libro de ejemplo (CryptoRtd-Sample.xlsx) al final
spanish.GroupAddin=Excel:
spanish.TaskAutoLoadDesc=Registrar CryptoRtd para que Excel lo cargue automáticamente (recomendado)
spanish.NeedsNet48=CryptoRtd requiere .NET Framework 4.8 (o superior).%n%nInstale .NET Framework 4.8 desde https://dotnet.microsoft.com/download/dotnet-framework/net48 y vuelva a ejecutar el instalador.
spanish.AutoLoadFailed=El complemento CryptoRtd se instaló, pero no se pudo registrar la carga automática en Excel. Registre el XLL manualmente en Excel: Archivo > Opciones > Complementos > Complementos de Excel > Examinar.
spanish.BitnessUndetected=No se pudo detectar la arquitectura de Office; usando %1 por defecto.

[Tasks]
Name: "excelautoload"; Description: "{cm:TaskAutoLoadDesc}"; GroupDescription: "{cm:GroupAddin}"

[Icons]
Name: "{group}\Desinstalar {#AppName}"; Filename: "{uninstallexe}"; Comment: "Uninstall {#AppName}"

[InstallDelete]
; Remove loose managed DLLs/PDBs (and unpacked dev .dna/.xll artifacts) from
; legacy/dev installs in the destination folder: they can shadow the assemblies
; packed inside the self-contained XLL. Current *-packed.xll files, user
; config.json/logs, sample and unknown files are never listed here.
Type: files; Name: "{app}\CryptoRtdXll.dll"
Type: files; Name: "{app}\CryptoRtdXll.pdb"
Type: files; Name: "{app}\Binance.Net.dll"
Type: files; Name: "{app}\Binance.Net.pdb"
Type: files; Name: "{app}\CryptoExchange.Net.dll"
Type: files; Name: "{app}\CryptoExchange.Net.pdb"
Type: files; Name: "{app}\Newtonsoft.Json.dll"
Type: files; Name: "{app}\Newtonsoft.Json.pdb"
Type: files; Name: "{app}\Newtonsoft.Json.xml"
Type: files; Name: "{app}\WebSocket4Net.dll"
Type: files; Name: "{app}\WebSocket4Net.pdb"
Type: files; Name: "{app}\SuperSocket.ClientEngine.dll"
Type: files; Name: "{app}\SuperSocket.ClientEngine.pdb"
Type: files; Name: "{app}\NLog.dll"
Type: files; Name: "{app}\NLog.pdb"
Type: files; Name: "{app}\NLog.xml"
Type: files; Name: "{app}\ExcelDna.Integration.dll"
Type: files; Name: "{app}\ExcelDna.Integration.pdb"
Type: files; Name: "{app}\ExcelDna.Integration.xml"
Type: files; Name: "{app}\ExcelDna.Loader.dll"
Type: files; Name: "{app}\ExcelDna.Loader.pdb"
Type: files; Name: "{app}\ExcelDna.ManagedHost.dll"
Type: files; Name: "{app}\ExcelDna.ManagedHost.pdb"
Type: files; Name: "{app}\CryptoRtdXll.xll"
Type: files; Name: "{app}\CryptoRtdXll64.xll"
Type: files; Name: "{app}\CryptoRtdXll.dna"
Type: files; Name: "{app}\CryptoRtdXll64.dna"

[Files]
; Both packed XLLs are self-contained (Excel-DNA packs every managed dependency);
; the post-install step keeps only the one matching the installed Office bitness.
Source: "{#BuildDir}\CryptoRtdXll64-packed.xll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildDir}\CryptoRtdXll-packed.xll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\samples\CryptoRtd-Sample.xlsx"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\README.md"; DestDir: "{app}"; DestName: "LEIA-ME.md"; Flags: ignoreversion
Source: "{#RepoRoot}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\config.example.json"; DestDir: "{app}"; Flags: ignoreversion

[Run]
Filename: "{app}\CryptoRtd-Sample.xlsx"; Description: "{cm:OpenSample}"; Flags: postinstall shellexec skipifsilent nowait

[Code]
var
  Is64BitOffice: Boolean;
  BitnessUndetectedWarning: Boolean;

function DetectNet48(): Boolean;
var
  Rel: Cardinal;
begin
  Result := False;
  if RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Rel) and (Rel >= 528040) then
    Result := True
  else if IsWin64 and RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Rel) and (Rel >= 528040) then
    Result := True
  else if IsWin64 and RegQueryDWordValue(HKLM32, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Rel) and (Rel >= 528040) then
    Result := True;
end;

// ---- Office bitness / versions --------------------------------------------
function Detect64BitOffice(): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
  V, P: String;
begin
  P := 'SOFTWARE\Microsoft\Office\ClickToRun\Configuration';
  if IsWin64 and RegQueryStringValue(HKLM64, P, 'Platform', V) then
  begin
    Result := (CompareText(V, 'x64') = 0);
    Log('Office Platform (HKLM64) = ' + V);
    Exit;
  end;
  if RegQueryStringValue(HKLM, P, 'Platform', V) then
  begin
    Result := (CompareText(V, 'x64') = 0);
    Log('Office Platform (HKLM) = ' + V);
    Exit;
  end;
  if IsWin64 and RegQueryStringValue(HKLM32, P, 'Platform', V) then
  begin
    Result := (CompareText(V, 'x64') = 0);
    Log('Office Platform (HKLM32) = ' + V);
    Exit;
  end;
  if RegQueryStringValue(HKCU, P, 'Platform', V) then
  begin
    Result := (CompareText(V, 'x64') = 0);
    Log('Office Platform (HKCU) = ' + V);
    Exit;
  end;
  if RegGetSubkeyNames(HKCU, 'SOFTWARE\Microsoft\Office', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
      if RegQueryStringValue(HKCU,
           'SOFTWARE\Microsoft\Office\' + Names[I] + '\Common\General', 'Bitness', V) then
      begin
        Result := (CompareText(V, 'x64') = 0);
        Log('Office Bitness (HKCU ' + Names[I] + ') = ' + V);
        Exit;
      end;
  end;
  if RegGetSubkeyNames(HKLM, 'SOFTWARE\Microsoft\Office', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
      if RegQueryStringValue(HKLM,
           'SOFTWARE\Microsoft\Office\' + Names[I] + '\Common\General', 'Bitness', V) then
      begin
        Result := (CompareText(V, 'x64') = 0);
        Log('Office Bitness (HKLM ' + Names[I] + ') = ' + V);
        Exit;
      end;
  end;
  Result := IsWin64;
  BitnessUndetectedWarning := True;
  if Result then
    Log('WARN: Office bitness not detected; defaulting to 64-bit (IsWin64=true)')
  else
    Log('WARN: Office bitness not detected; defaulting to 32-bit (IsWin64=false)');
end;

procedure AddOfficeVersionKeys(const Root: Integer; var Acc: TArrayOfString);
var
  Names: TArrayOfString;
  I, J: Integer;
  Duplicate: Boolean;
begin
  if not RegGetSubkeyNames(Root, 'SOFTWARE\Microsoft\Office', Names) then Exit;
  for I := 0 to GetArrayLength(Names) - 1 do
    if (Length(Names[I]) > 0) and (Names[I][1] >= '0') and (Names[I][1] <= '9') then
    begin
      Duplicate := False;
      for J := 0 to GetArrayLength(Acc) - 1 do
        if CompareText(Acc[J], Names[I]) = 0 then
        begin
          Duplicate := True;
          Break;
        end;
      if not Duplicate then
      begin
        SetArrayLength(Acc, GetArrayLength(Acc) + 1);
        Acc[GetArrayLength(Acc) - 1] := Names[I];
      end;
    end;
end;

// Office version subkeys are like "16.0"; use every one that has Excel.
function OfficeExcelKeys(): TArrayOfString;
var
  Acc: TArrayOfString;
begin
  SetArrayLength(Acc, 0);
  AddOfficeVersionKeys(HKCU, Acc);
  AddOfficeVersionKeys(HKLM, Acc);
  if IsWin64 then
  begin
    AddOfficeVersionKeys(HKLM64, Acc);
    AddOfficeVersionKeys(HKLM32, Acc);
  end;
  if GetArrayLength(Acc) = 0 then
  begin
    SetArrayLength(Acc, 1);
    Acc[0] := '16.0';
    Log('WARN: no Office version key found; using 16.0');
  end;
  Result := Acc;
end;

// ---- Register the XLL as an Excel auto-open add-in -------------------------
function QuotePath(const Path: String): String;
begin
  Result := '"' + Path + '"';
end;

function SamePath(Cur, Path: String): Boolean;
begin
  Result := CompareText(RemoveQuotes(Trim(Cur)), RemoveQuotes(Trim(Path))) = 0;
end;

function RegisterExcelAutoLoad(const XllPath: String): Boolean;
var
  Keys: TArrayOfString;
  I, N: Integer;
  BaseKey, ValName, Cur, Quoted: String;
  Found: Boolean;
begin
  Result := False;
  Quoted := QuotePath(XllPath);
  Keys := OfficeExcelKeys();
  for I := 0 to GetArrayLength(Keys) - 1 do
  begin
    BaseKey := 'SOFTWARE\Microsoft\Office\' + Keys[I] + '\Excel\Options';
    Found := False;
    if RegQueryStringValue(HKCU, BaseKey, 'OPEN', Cur) and SamePath(Cur, XllPath) then
    begin
      if CompareStr(Cur, Quoted) <> 0 then
        RegWriteStringValue(HKCU, BaseKey, 'OPEN', Quoted);
      Found := True;
    end;
    N := 1;
    while (not Found) and (N < 100) do
    begin
      ValName := 'OPEN' + IntToStr(N);
      if not RegQueryStringValue(HKCU, BaseKey, ValName, Cur) then
      begin
        if RegWriteStringValue(HKCU, BaseKey, ValName, Quoted) then
        begin
          Result := True;
          Log('Auto-load registered: ' + Keys[I] + '\Excel\Options\' + ValName + ' = ' + Quoted);
        end
        else
          Log('ERROR: failed to write auto-load registry value ' + BaseKey + '\' + ValName);
        Found := True;
      end
      else if SamePath(Cur, XllPath) then
      begin
        if CompareStr(Cur, Quoted) <> 0 then
          RegWriteStringValue(HKCU, BaseKey, ValName, Quoted);
        Found := True;
      end;
      N := N + 1;
    end;
    if Found and (not Result) then
      Result := True;
  end;
end;

function XllNameIsCryptoRtd(const Value: String): Boolean;
var
  FileName: String;
begin
  FileName := ExtractFileName(RemoveQuotes(Trim(Value)));
  Result := (CompareText(FileName, 'CryptoRtdXll64-packed.xll') = 0)
    or (CompareText(FileName, 'CryptoRtdXll-packed.xll') = 0)
    or (CompareText(FileName, 'CryptoRtdXll64.xll') = 0)
    or (CompareText(FileName, 'CryptoRtdXll.xll') = 0);
end;

procedure UnregisterExcelAutoLoad();
var
  Keys: TArrayOfString;
  I, N: Integer;
  BaseKey, ValName, Cur: String;
begin
  Keys := OfficeExcelKeys();
  for I := 0 to GetArrayLength(Keys) - 1 do
  begin
    BaseKey := 'SOFTWARE\Microsoft\Office\' + Keys[I] + '\Excel\Options';
    if RegQueryStringValue(HKCU, BaseKey, 'OPEN', Cur) and
       XllNameIsCryptoRtd(Cur) then
    begin
      if RegDeleteValue(HKCU, BaseKey, 'OPEN') then
        Log('Auto-load removed: ' + Keys[I] + '\Excel\Options\OPEN = ' + Cur);
    end;
    N := 1;
    while N < 100 do
    begin
      ValName := 'OPEN' + IntToStr(N);
      if RegQueryStringValue(HKCU, BaseKey, ValName, Cur) then
      begin
        if XllNameIsCryptoRtd(Cur) then
        begin
          if RegDeleteValue(HKCU, BaseKey, ValName) then
            Log('Auto-load removed: ' + Keys[I] + '\Excel\Options\' + ValName + ' = ' + Cur);
        end;
      end;
      N := N + 1;
    end;
  end;
end;

// ---- Remove auto-load entries from stale/old CryptoRtd installs ------------
function IsStaleCryptoRtdEntry(const Value, KeepPath: String): Boolean;
var
  Target: String;
begin
  Result := False;
  if (Trim(Value) = '') or (not XllNameIsCryptoRtd(Value)) then Exit;
  Target := RemoveQuotes(Trim(Value));
  if Pos('\', Target) = 0 then
    Result := CompareText(Target, ExtractFileName(KeepPath)) <> 0
  else
    Result := CompareText(Target, KeepPath) <> 0;
end;

function RemoveStaleExcelEntries(const KeepPath: String): Integer;
var
  Keys: TArrayOfString;
  I, N: Integer;
  BaseKey, ValName, Cur: String;
begin
  Result := 0;
  Keys := OfficeExcelKeys();
  for I := 0 to GetArrayLength(Keys) - 1 do
  begin
    BaseKey := 'SOFTWARE\Microsoft\Office\' + Keys[I] + '\Excel\Options';
    if RegQueryStringValue(HKCU, BaseKey, 'OPEN', Cur) and
       IsStaleCryptoRtdEntry(Cur, KeepPath) then
    begin
      if RegDeleteValue(HKCU, BaseKey, 'OPEN') then
      begin
        Result := Result + 1;
        Log('Stale add-in removed: ' + Keys[I] + '\Excel\Options\OPEN = ' + Cur);
      end;
    end;
    N := 1;
    while N < 100 do
    begin
      ValName := 'OPEN' + IntToStr(N);
      if RegQueryStringValue(HKCU, BaseKey, ValName, Cur) and
         IsStaleCryptoRtdEntry(Cur, KeepPath) then
      begin
        if RegDeleteValue(HKCU, BaseKey, ValName) then
        begin
          Result := Result + 1;
          Log('Stale add-in removed: ' + Keys[I] + '\Excel\Options\' + ValName + ' = ' + Cur);
        end;
      end;
      N := N + 1;
    end;
  end;
end;

procedure CleanupLegacySharedInstall(const CurrentDir: String);
var
  LegacyDir: String;
  I, Removed: Integer;
  Files: TArrayOfString;
begin
  LegacyDir := 'C:\CryptoRtd';
  if CompareText(RemoveBackslashUnlessRoot(CurrentDir), LegacyDir) = 0 then Exit;
  if not DirExists(LegacyDir) then Exit;
  SetArrayLength(Files, 8);
  Files[0] := 'CryptoRtdXll64-packed.xll';
  Files[1] := 'CryptoRtdXll-packed.xll';
  Files[2] := 'CryptoRtd-Sample.xlsx';
  Files[3] := 'LEIA-ME.md';
  Files[4] := 'README.md';
  Files[5] := 'LICENSE';
  Files[6] := 'THIRD-PARTY-NOTICES.md';
  Files[7] := 'config.example.json';
  Removed := 0;
  for I := 0 to GetArrayLength(Files) - 1 do
  begin
    if FileExists(LegacyDir + '\' + Files[I]) then
    begin
      if DeleteFile(LegacyDir + '\' + Files[I]) then
      begin
        Removed := Removed + 1;
        Log('Legacy shared install file removed: ' + LegacyDir + '\' + Files[I]);
      end
      else
        Log('WARN: could not remove legacy file (close Excel?): ' + LegacyDir + '\' + Files[I]);
    end;
  end;
  if RemoveDir(LegacyDir) then
    Log('Legacy shared install directory removed: ' + LegacyDir)
  else if Removed > 0 then
    Log('WARN: legacy directory kept (contains other files or in use): ' + LegacyDir);
end;

function CurrentXllPath(): String;
begin
  if Is64BitOffice then
    Result := ExpandConstant('{app}\CryptoRtdXll64-packed.xll')
  else
    Result := ExpandConstant('{app}\CryptoRtdXll-packed.xll');
end;

// ---- COM registration cleanup (Excel-DNA/CryptoRtd) ------------------------
function IsOurCryptoProgId(const Root: Integer; const ClassPrefix: String): Boolean;
var
  V: String;
begin
  Result := False;
  // Excel-DNA writes ProgId\CLSID as a subkey whose default value is the GUID.
  if RegQueryStringValue(Root, ClassPrefix + 'crypto\CLSID', '', V) or
     RegQueryStringValue(Root, ClassPrefix + 'crypto', 'CLSID', V) then
    Result := (CompareText(V, Chr(123) + '0C4B8374-4DDF-3328-BE1B-77A613C4464A' + Chr(125)) = 0)
      or (CompareText(V, Chr(123) + '6CB82B03-9067-350B-B12E-AC69C8499FD7' + Chr(125)) = 0);
end;

procedure DeleteComKeysForRoot(const Root: Integer; const ClassPrefix: String);
begin
  // Only remove ProgId "crypto" when it still points to one of our CLSIDs.
  if IsOurCryptoProgId(Root, ClassPrefix) then
    RegDeleteKeyIncludingSubkeys(Root, ClassPrefix + 'crypto');
  RegDeleteKeyIncludingSubkeys(Root, ClassPrefix + 'CLSID\' +
    Chr(123) + '0C4B8374-4DDF-3328-BE1B-77A613C4464A' + Chr(125));
  // Legacy auto-generated CLSID used by builds without an explicit [Guid].
  RegDeleteKeyIncludingSubkeys(Root, ClassPrefix + 'CLSID\' +
    Chr(123) + '6CB82B03-9067-350B-B12E-AC69C8499FD7' + Chr(125));
end;

procedure DeleteAllComRegistrations();
var
  SubKey, Classes: String;
  Names: TArrayOfString;
  I: Integer;
begin
  DeleteComKeysForRoot(HKCU, 'Software\Classes\');
  if IsWin64 then
    DeleteComKeysForRoot(HKCU64, 'Software\Classes\');
  // Admin Excel may register under HKLM\Software\Classes (machine-wide).
  DeleteComKeysForRoot(HKLM, 'Software\Classes\');
  if IsWin64 then
    DeleteComKeysForRoot(HKLM64, 'Software\Classes\');
  // Non-admin Excel-DNA may use HKEY_USERS\<SID>_Classes.
  if RegGetSubkeyNames(HKU, '', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      SubKey := Names[I];
      if Length(SubKey) > 8 then
        if CompareText(Copy(SubKey, Length(SubKey) - 7, 8), '_Classes') = 0 then
        begin
          Classes := SubKey + '\';
          if IsOurCryptoProgId(HKU, Classes) then
            RegDeleteKeyIncludingSubkeys(HKU, Classes + 'crypto');
          RegDeleteKeyIncludingSubkeys(HKU, Classes + 'CLSID\' +
            Chr(123) + '0C4B8374-4DDF-3328-BE1B-77A613C4464A' + Chr(125));
          RegDeleteKeyIncludingSubkeys(HKU, Classes + 'CLSID\' +
            Chr(123) + '6CB82B03-9067-350B-B12E-AC69C8499FD7' + Chr(125));
          Log('COM keys cleaned for HKU\' + SubKey);
        end;
    end;
  end;
end;

function InitializeSetup(): Boolean;
var
  WarningText: String;
begin
  if not DetectNet48() then
  begin
    Log('ERROR: .NET Framework 4.8 not found');
    SuppressibleMsgBox(CustomMessage('NeedsNet48'), mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;
  BitnessUndetectedWarning := False;
  Is64BitOffice := Detect64BitOffice();
  if Is64BitOffice then
    Log('Detected Office bitness: 64-bit')
  else
    Log('Detected Office bitness: 32-bit');
  if BitnessUndetectedWarning then
  begin
    if Is64BitOffice then
      WarningText := FmtMessage(CustomMessage('BitnessUndetected'), ['64 bits'])
    else
      WarningText := FmtMessage(CustomMessage('BitnessUndetected'), ['32 bits']);
    Log('WARN: ' + WarningText);
    SuppressibleMsgBox(WarningText, mbInformation, MB_OK, IDOK);
  end;
  Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    // Keep only the XLL matching the installed Office bitness.
    if Is64BitOffice then
      DeleteFile(ExpandConstant('{app}\CryptoRtdXll-packed.xll'))
    else
      DeleteFile(ExpandConstant('{app}\CryptoRtdXll64-packed.xll'));

    if RemoveStaleExcelEntries(CurrentXllPath()) > 0 then
      Log('Stale CryptoRtd entries removed');

    CleanupLegacySharedInstall(ExpandConstant('{app}'));

    if WizardIsTaskSelected('excelautoload') then
    begin
      if RegisterExcelAutoLoad(CurrentXllPath()) then
        Log('Auto-load registered: ' + CurrentXllPath())
      else
      begin
        Log('ERROR: could not register Excel auto-load for ' + CurrentXllPath());
        SuppressibleMsgBox(CustomMessage('AutoLoadFailed'), mbInformation, MB_OK, IDOK);
      end;
    end;
  end;
end;

// ---- Uninstall: clean Excel auto-load and Excel-DNA COM registration -------
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    UnregisterExcelAutoLoad();
    DeleteAllComRegistrations();
  end;
end;
