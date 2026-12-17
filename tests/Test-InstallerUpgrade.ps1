param(
  [string]$Iscc
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$issReal = Join-Path $repoRoot 'installer\CryptoRtd.iss'
$publishDir = Join-Path $repoRoot 'src\CryptoRtdXll\bin\Release\net48\publish'
$sampleDir = Join-Path $repoRoot 'samples'

if (-not $Iscc) {
  $cmd = Get-Command iscc -ErrorAction SilentlyContinue
  if ($cmd) { $Iscc = $cmd.Source }
  else { $Iscc = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe' }
}
if (-not (Test-Path -LiteralPath $Iscc)) { throw "ISCC not found: $Iscc" }
foreach ($needed in @(
  (Join-Path $publishDir 'CryptoRtdXll64-packed.xll'),
  (Join-Path $publishDir 'CryptoRtdXll-packed.xll'),
  (Join-Path $sampleDir 'CryptoRtd-Sample.xlsx')
)) {
  if (-not (Test-Path -LiteralPath $needed)) { throw "missing build artifact: $needed (run Release build first)" }
}

$src = [IO.File]::ReadAllText($issReal)
function Get-Section([string]$name) {
  $m = [regex]::Match($src, "(?ms)^\[$([regex]::Escape($name))\]\s*\r?\n(.*?)(?=^\[|\z)")
  if (-not $m.Success) { throw "section [$name] not found in CryptoRtd.iss" }
  return $m.Groups[1].Value.TrimEnd()
}
$installDelete = Get-Section 'InstallDelete'
$files = Get-Section 'Files'

# Assert the real installer script lists every known loose managed DLL/PDB/dev artifact.
$mustDelete = @(
  'CryptoRtdXll.dll', 'CryptoRtdXll.pdb',
  'Binance.Net.dll', 'Binance.Net.pdb',
  'CryptoExchange.Net.dll', 'CryptoExchange.Net.pdb',
  'Newtonsoft.Json.dll', 'Newtonsoft.Json.pdb', 'Newtonsoft.Json.xml',
  'WebSocket4Net.dll', 'WebSocket4Net.pdb',
  'SuperSocket.ClientEngine.dll', 'SuperSocket.ClientEngine.pdb',
  'NLog.dll', 'NLog.pdb', 'NLog.xml',
  'ExcelDna.Integration.dll', 'ExcelDna.Integration.pdb', 'ExcelDna.Integration.xml',
  'ExcelDna.Loader.dll', 'ExcelDna.Loader.pdb',
  'ExcelDna.ManagedHost.dll', 'ExcelDna.ManagedHost.pdb',
  'CryptoRtdXll.xll', 'CryptoRtdXll64.xll', 'CryptoRtdXll.dna', 'CryptoRtdXll64.dna'
)
foreach ($name in $mustDelete) {
  $pattern = '(?m)^Type:\s*files;\s*Name:\s*"\{app\}\\' + [regex]::Escape($name) + '"\s*$'
  if ($installDelete -notmatch $pattern) { throw "InstallDelete missing real entry: $name" }
}
if ($installDelete -match '(?m)^Type:\s*files;\s*Name:\s*"\{app\}\\CryptoRtd\.dll"') {
  throw "InstallDelete still has obsolete typo CryptoRtd.dll"
}
if ($installDelete -match '(?m)^Type:[^
]*packed\.xll') { throw "InstallDelete must never list packed XLLs" }

$deleteNames = @([regex]::Matches($installDelete, '(?m)^Type:\s*files;\s*Name:\s*"\{app\}\\([^"]+)"') |
  ForEach-Object { $_.Groups[1].Value })

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('CryptoRtdInstallerTest-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$testGuid = '7B0E7A26-4A3B-4F2C-9D5E-6C1A2B3C4D5E'
$uninstallReg = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$testGuid}_is1"
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
try {
  $filesAbs = $files.Replace('{#BuildDir}', $publishDir).Replace('{#RepoRoot}', $repoRoot)
  $testIss = @"
[Setup]
AppId={{$testGuid}
AppName=CryptoRtdInstallerTest
AppVersion=1.0.0
DefaultDirName={localappdata}\CryptoRtdInstallerTest
OutputDir=$tmp
OutputBaseFilename=installer-test-setup
PrivilegesRequired=lowest
DisableDirPage=yes
DisableProgramGroupPage=yes
Uninstallable=no
CreateUninstallRegKey=no
UsePreviousAppDir=no
AllowNoIcons=yes
SetupLogging=no
CloseApplications=no

[InstallDelete]
$installDelete

[Files]
$filesAbs
"@
  $issPath = Join-Path $tmp 'installer-test.iss'
  [IO.File]::WriteAllText($issPath, $testIss, (New-Object System.Text.UTF8Encoding($false)))
  $compileOut = & $Iscc $issPath 2>&1
  if ($LASTEXITCODE -ne 0) { throw "ISCC test compile failed ($LASTEXITCODE): $($compileOut -join ' | ')" }
  $setup = Join-Path $tmp 'installer-test-setup.exe'
  if (-not (Test-Path -LiteralPath $setup)) { throw "test setup not produced" }

  $target = Join-Path $tmp 'upgrade-target'
  New-Item -ItemType Directory -Force -Path $target, (Join-Path $target 'logs') | Out-Null
  # Fake legacy/dev loose artifacts: every name present in the real [InstallDelete].
  foreach ($name in $deleteNames) {
    [IO.File]::WriteAllText((Join-Path $target $name), "LEGACY_FAKE_$name")
  }
  # Pre-existing install files (must be overwritten by [Files]) and user files (must be preserved).
  [IO.File]::WriteAllText((Join-Path $target 'CryptoRtdXll64-packed.xll'), 'OLD_PACKED64')
  [IO.File]::WriteAllText((Join-Path $target 'CryptoRtdXll-packed.xll'), 'OLD_PACKED32')
  [IO.File]::WriteAllText((Join-Path $target 'CryptoRtd-Sample.xlsx'), 'OLD_SAMPLE')
  [IO.File]::WriteAllText((Join-Path $target 'LEIA-ME.md'), 'OLD_README')
  [IO.File]::WriteAllText((Join-Path $target 'config.json'), '{"user":"keep-config"}')
  [IO.File]::WriteAllText((Join-Path $target 'logs\cryptortd.log'), 'USER_LOG_KEEP')
  [IO.File]::WriteAllText((Join-Path $target 'custom-user.dll'), 'UNKNOWN_DLL_KEEP')
  [IO.File]::WriteAllText((Join-Path $target 'notes.txt'), 'UNKNOWN_TXT_KEEP')

  $proc = Start-Process -FilePath $setup -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NOICONS', "/DIR=$target") -Wait -PassThru
  if ($proc.ExitCode -ne 0) { throw "test setup exited with $($proc.ExitCode)" }
  Start-Sleep -Milliseconds 200

  $problems = New-Object System.Collections.Generic.List[string]
  foreach ($name in $deleteNames) {
    if (Test-Path -LiteralPath (Join-Path $target $name)) { $problems.Add("legacy file not removed: $name") }
  }
  foreach ($preserve in @(
    @{ Path = 'config.json'; Text = '{"user":"keep-config"}' },
    @{ Path = 'logs\cryptortd.log'; Text = 'USER_LOG_KEEP' },
    @{ Path = 'custom-user.dll'; Text = 'UNKNOWN_DLL_KEEP' },
    @{ Path = 'notes.txt'; Text = 'UNKNOWN_TXT_KEEP' }
  )) {
    $p = Join-Path $target $preserve.Path
    if (-not (Test-Path -LiteralPath $p)) { $problems.Add("preserved file missing: $($preserve.Path)") }
    elseif ([IO.File]::ReadAllText($p) -ne $preserve.Text) { $problems.Add("preserved file modified: $($preserve.Path)") }
  }
  function Check-SameFile([string]$rel, [string]$source) {
    $p = Join-Path $target $rel
    if (-not (Test-Path -LiteralPath $p)) { $script:problems.Add("installed file missing: $rel"); return }
    $a = [IO.File]::ReadAllBytes($p)
    $b = [IO.File]::ReadAllBytes($source)
    if ($a.Length -ne $b.Length -or [Convert]::ToBase64String($a) -ne [Convert]::ToBase64String($b)) {
      $script:problems.Add("installed file differs from source: $rel")
    }
  }
  Check-SameFile 'CryptoRtdXll64-packed.xll' (Join-Path $publishDir 'CryptoRtdXll64-packed.xll')
  Check-SameFile 'CryptoRtdXll-packed.xll' (Join-Path $publishDir 'CryptoRtdXll-packed.xll')
  Check-SameFile 'CryptoRtd-Sample.xlsx' (Join-Path $sampleDir 'CryptoRtd-Sample.xlsx')
  Check-SameFile 'LEIA-ME.md' (Join-Path $repoRoot 'README.md')
  Check-SameFile 'LICENSE' (Join-Path $repoRoot 'LICENSE')
  Check-SameFile 'THIRD-PARTY-NOTICES.md' (Join-Path $repoRoot 'THIRD-PARTY-NOTICES.md')
  Check-SameFile 'config.example.json' (Join-Path $repoRoot 'config.example.json')
  if (Test-Path -LiteralPath $uninstallReg) { $problems.Add("test installer created uninstall registry key: $uninstallReg") }

  if ($problems.Count -gt 0) {
    throw ("installer upgrade test failed: " + ($problems -join '; '))
  }
  Write-Host "PASS installer upgrade/InstallDelete test: removed=$($deleteNames.Count) legacy files; preserved config/log/unknown/packed/sample"
}
finally {
  if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
  if (Test-Path -LiteralPath $uninstallReg) { Remove-Item -LiteralPath $uninstallReg -Recurse -Force -ErrorAction SilentlyContinue }
}
