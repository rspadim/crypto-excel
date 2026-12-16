; CryptoRtd installer + uninstaller (Inno Setup 6).
;
; Build:  iscc /DAppVersion=1.1.1 .\installer\CryptoRtd.iss
; CI builds it on every run and attaches CryptoRtdSetup-<version>.exe and the
; stable copy CryptoRtdSetup.exe to v* tag releases (see .github/workflows/build.yml).
;
; Per-user install (no admin): copies the packed XLL matching the Office
; bitness, registers the XLL as an Excel auto-load add-in (HKCU) and optionally
; opens the sample workbook. The Excel-DNA add-in registers its own ProgId
; ("crypto") under HKCU when Excel loads it.

#define AppName "CryptoRtd"
#define AppPublisher "rspadim"
#define AppUrl "https://github.com/rspadim/crypto-excel"
#ifndef AppVersion
  #define AppVersion "dev"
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
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
DefaultDirName=C:\CryptoRtd
DisableDirPage=no
; Per-user install (no admin): the add-in registers its own COM ProgId under HKCU.
PrivilegesRequired=lowest
DefaultGroupName={#AppName}
AllowNoIcons=yes
OutputDir={#RepoRoot}\installer\output
OutputBaseFilename=CryptoRtdSetup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName={#AppName} {#AppVersion}
UninstallDisplayIcon={app}\CryptoRtdXll64-packed.xll
LicenseFile={#RepoRoot}\LICENSE

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[CustomMessages]
english.OpenSample=Open the sample workbook (CryptoRtd-Sample.xlsx) at the end
english.GroupAddin=Excel:
english.TaskAutoLoadDesc=Register CryptoRtd so Excel loads it automatically (recommended)

brazilianportuguese.OpenSample=Abrir a planilha de exemplo (CryptoRtd-Sample.xlsx) ao final
brazilianportuguese.GroupAddin=Excel:
brazilianportuguese.TaskAutoLoadDesc=Registrar o CryptoRtd para o Excel carregar automaticamente (recomendado)

spanish.OpenSample=Abrir el libro de ejemplo (CryptoRtd-Sample.xlsx) al final
spanish.GroupAddin=Excel:
spanish.TaskAutoLoadDesc=Registrar CryptoRtd para que Excel lo cargue automáticamente (recomendado)

[Tasks]
Name: "excelautoload"; Description: "{cm:TaskAutoLoadDesc}"; GroupDescription: "{cm:GroupAddin}"

[Icons]
Name: "{group}\{#AppName}"; Filename: "{uninstallexe}"; Comment: "Uninstall {#AppName}"

[Files]
; Both packed XLLs are self-contained (Excel-DNA packs every managed dependency);
; the post-install step keeps only the one matching the installed Office bitness.
Source: "{#BuildDir}\CryptoRtdXll64-packed.xll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildDir}\CryptoRtdXll-packed.xll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\samples\CryptoRtd-Sample.xlsx"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\README.md"; DestDir: "{app}"; DestName: "LEIA-ME.md"; Flags: ignoreversion
Source: "{#RepoRoot}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Run]
Filename: "{app}\CryptoRtd-Sample.xlsx"; Description: "{cm:OpenSample}"; Flags: postinstall shellexec skipifsilent nowait

[Code]
var
  Is64BitOffice: Boolean;

// ---- Office bitness / versions --------------------------------------------
function Detect64BitOffice(): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
  V, P: String;
begin
  Result := True;
  P := 'SOFTWARE\Microsoft\Office\ClickToRun\Configuration';
  if RegQueryStringValue(HKLM, P, 'Platform', V) then
    Result := (CompareText(V, 'x64') = 0)
  else if RegQueryStringValue(HKCU, P, 'Platform', V) then
    Result := (CompareText(V, 'x64') = 0)
  else if RegGetSubkeyNames(HKCU, 'SOFTWARE\Microsoft\Office', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
      if RegQueryStringValue(HKCU,
           'SOFTWARE\Microsoft\Office\' + Names[I] + '\Common\General', 'Bitness', V) then
      begin
        Result := (CompareText(V, 'x64') = 0);
        Exit;
      end;
  end;
end;

// Office version subkeys are like "16.0"; use every one that has Excel.
function OfficeExcelKeys(): TArrayOfString;
var
  Names: TArrayOfString;
  I: Integer;
  Acc: TArrayOfString;
begin
  SetArrayLength(Acc, 0);
  if RegGetSubkeyNames(HKCU, 'SOFTWARE\Microsoft\Office', Names) then
    for I := 0 to GetArrayLength(Names) - 1 do
      if (Length(Names[I]) > 0) and (Names[I][1] >= '0') and (Names[I][1] <= '9') then
      begin
        SetArrayLength(Acc, GetArrayLength(Acc) + 1);
        Acc[GetArrayLength(Acc) - 1] := Names[I];
      end;
  Result := Acc;
end;

// ---- Register the XLL as an Excel auto-open add-in -------------------------
function RegisterExcelAutoLoad(const XllPath: String): Boolean;
var
  Keys: TArrayOfString;
  I, N: Integer;
  BaseKey, ValName, Cur: String;
  Found: Boolean;
begin
  Result := False;
  Keys := OfficeExcelKeys();
  for I := 0 to GetArrayLength(Keys) - 1 do
  begin
    BaseKey := 'SOFTWARE\Microsoft\Office\' + Keys[I] + '\Excel\Options';
    Found := False;
    if RegQueryStringValue(HKCU, BaseKey, 'OPEN', Cur) and (CompareText(Cur, XllPath) = 0) then
      Found := True;
    N := 1;
    while (not Found) and (N < 100) do
    begin
      ValName := 'OPEN' + IntToStr(N);
      if not RegQueryStringValue(HKCU, BaseKey, ValName, Cur) then
      begin
        if RegWriteStringValue(HKCU, BaseKey, ValName, XllPath) then Result := True;
        Found := True;
      end
      else if CompareText(Cur, XllPath) = 0 then
        Found := True;
      N := N + 1;
    end;
    if Found and (not Result) then
      Result := True;
  end;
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
       (Pos('CryptoRtdXll', Cur) > 0) then
      RegDeleteValue(HKCU, BaseKey, 'OPEN');
    N := 1;
    while N < 100 do
    begin
      ValName := 'OPEN' + IntToStr(N);
      if RegQueryStringValue(HKCU, BaseKey, ValName, Cur) then
      begin
        if Pos('CryptoRtdXll', Cur) > 0 then RegDeleteValue(HKCU, BaseKey, ValName);
      end;
      N := N + 1;
    end;
  end;
end;

// ---- Remove auto-load entries from stale/old CryptoRtd installs ------------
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

function CurrentXllPath(): String;
begin
  if Is64BitOffice then
    Result := ExpandConstant('{app}\CryptoRtdXll64-packed.xll')
  else
    Result := ExpandConstant('{app}\CryptoRtdXll-packed.xll');
end;

function InitializeSetup(): Boolean;
begin
  Is64BitOffice := Detect64BitOffice();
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

    if WizardIsTaskSelected('excelautoload') then
      RegisterExcelAutoLoad(CurrentXllPath());

    if RemoveStaleExcelEntries(CurrentXllPath()) > 0 then
      Log('Stale CryptoRtd entries removed');
  end;
end;

// ---- Uninstall: clean Excel auto-load and Excel-DNA COM registration -------
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    UnregisterExcelAutoLoad();
    // Excel-DNA registers ProgId "crypto" and its CLSID under HKCU when the XLL
    // loads. A 64-bit Excel writes them in the 64-bit registry view; the Inno
    // uninstaller is 32-bit, so clean both views. Braces are built with Chr()
    // so Inno does not treat {...} as a constant.
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\crypto');
    RegDeleteKeyIncludingSubkeys(HKCU64, 'Software\Classes\crypto');
    RegDeleteKeyIncludingSubkeys(HKCU,
      'Software\Classes\CLSID\' + Chr(123) + '0C4B8374-4DDF-3328-BE1B-77A613C4464A' + Chr(125));
    RegDeleteKeyIncludingSubkeys(HKCU64,
      'Software\Classes\CLSID\' + Chr(123) + '0C4B8374-4DDF-3328-BE1B-77A613C4464A' + Chr(125));
    // Legacy auto-generated CLSID used by builds without an explicit [Guid].
    RegDeleteKeyIncludingSubkeys(HKCU,
      'Software\Classes\CLSID\' + Chr(123) + '6CB82B03-9067-350B-B12E-AC69C8499FD7' + Chr(125));
    RegDeleteKeyIncludingSubkeys(HKCU64,
      'Software\Classes\CLSID\' + Chr(123) + '6CB82B03-9067-350B-B12E-AC69C8499FD7' + Chr(125));
  end;
end;
