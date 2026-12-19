param(
  [string]$InstallerPath = '',
  [switch]$KeepInstall,
  [switch]$SkipLegacyDirCheck
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $repoRoot 'src\CryptoRtdXll\CryptoRtdXll.csproj'
$verMatch = [regex]::Match([IO.File]::ReadAllText($csproj), '<Version>([^<]+)</Version>')
if (-not $verMatch.Success) { throw "Version not found in $csproj" }
$version = $verMatch.Groups[1].Value.Trim()
if (-not $InstallerPath) { $InstallerPath = Join-Path $repoRoot ("installer\output\CryptoRtdSetup-$version.exe") }
if (-not (Test-Path -LiteralPath $InstallerPath)) { throw "Installer not found: $InstallerPath" }
$InstallerPath = (Resolve-Path -LiteralPath $InstallerPath).Path
$publishDir = Join-Path $repoRoot 'src\CryptoRtdXll\bin\Release\net48\publish'
if (-not (Test-Path -LiteralPath (Join-Path $publishDir 'CryptoRtdXll64-packed.xll'))) {
  throw "Missing publish artifacts in $publishDir (build Release first)"
}

$appId = '{9E6B7B5D-4A2F-4A63-8B7D-6E1F3C9D2A41}'
$ourClsid = '{0C4B8374-4DDF-3328-BE1B-77A613C4464A}'
$legacyClsid = '{6CB82B03-9067-350B-B12E-AC69C8499FD7}'
$uninstallKeyPath = "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\${appId}_is1"
$officeOptionsPaths = New-Object System.Collections.Generic.List[string]
$officeOptionsPaths.Add('HKCU\Software\Microsoft\Office\16.0\Excel\Options')
$officeRoot = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Office', $false)
if ($officeRoot) {
  foreach ($ver in $officeRoot.GetSubKeyNames()) {
    if ($ver -match '^\d+\.\d+$') {
      $p = "HKCU\Software\Microsoft\Office\$ver\Excel\Options"
      if (-not $officeOptionsPaths.Contains($p)) { $officeOptionsPaths.Add($p) }
    }
  }
  $officeRoot.Close()
}
$trackedKeys = New-Object System.Collections.Generic.List[string]
foreach ($k in @(
  $uninstallKeyPath,
  'HKCU\Software\CryptoRtd',
  'HKCU\Software\Classes\crypto',
  "HKCU\Software\Classes\CLSID\$ourClsid",
  "HKCU\Software\Classes\CLSID\$legacyClsid",
  'HKCU\Software\Classes\NATSExcel',
  'HKCU\Software\Classes\RedisExcel',
  'HKCU\Software\Classes\CcxtExcel'
)) { if (-not $trackedKeys.Contains($k)) { $trackedKeys.Add($k) } }
foreach ($k in $officeOptionsPaths) { if (-not $trackedKeys.Contains($k)) { $trackedKeys.Add($k) } }

function Split-RegPath([string]$path) {
  if ($path.StartsWith('HKCU\', [StringComparison]::OrdinalIgnoreCase)) {
    return @{ Root = [Microsoft.Win32.Registry]::CurrentUser; Sub = $path.Substring(5) }
  }
  if ($path.StartsWith('HKLM\', [StringComparison]::OrdinalIgnoreCase)) {
    return @{ Root = [Microsoft.Win32.Registry]::LocalMachine; Sub = $path.Substring(5) }
  }
  if ($path.StartsWith('HKU\', [StringComparison]::OrdinalIgnoreCase)) {
    return @{ Root = [Microsoft.Win32.Registry]::Users; Sub = $path.Substring(4) }
  }
  throw "Unsupported registry root: $path"
}

function Test-RegKeyExists([string]$path) {
  $r = Split-RegPath $path
  $k = $r.Root.OpenSubKey($r.Sub, $false)
  if ($null -eq $k) { return $false }
  $k.Close()
  return $true
}

function Encode-RegValue([string]$kind, $value) {
  if ($null -eq $value) { return '<null>' }
  switch ($kind) {
    'Binary' { return [Convert]::ToBase64String([byte[]]$value) }
    'MultiString' { return (@($value) -join [string][char]1) }
    'DWord' { return ([int]$value).ToString([Globalization.CultureInfo]::InvariantCulture) }
    'QWord' { return ([long]$value).ToString([Globalization.CultureInfo]::InvariantCulture) }
    default { return [string]$value }
  }
}

function Add-RegKeySnapshot([string]$path, $lines) {
  $r = Split-RegPath $path
  $k = $r.Root.OpenSubKey($r.Sub, $false)
  if ($null -eq $k) { [void]$lines.Add("ABSENT|$path"); return }
  [void]$lines.Add("KEY|$path")
  $valueNames = @($k.GetValueNames() | Sort-Object)
  foreach ($name in $valueNames) {
    $kind = [string]$k.GetValueKind($name)
    $val = $k.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    [void]$lines.Add("VAL|$name|$kind|" + (Encode-RegValue $kind $val))
  }
  $subNames = @($k.GetSubKeyNames() | Sort-Object)
  $k.Close()
  foreach ($sn in $subNames) { Add-RegKeySnapshot "$path\$sn" $lines }
}

function Get-RegistrySnapshot {
  $lines = New-Object System.Collections.Generic.List[string]
  foreach ($k in $trackedKeys) { Add-RegKeySnapshot $k $lines }
  return ($lines -join "`n")
}

function Get-DirSnapshot([string]$path) {
  if (-not (Test-Path -LiteralPath $path)) { return 'ABSENT' }
  $lines = New-Object System.Collections.Generic.List[string]
  $root = (Resolve-Path -LiteralPath $path).Path.TrimEnd('\')
  foreach ($item in (Get-ChildItem -LiteralPath $root -Force -Recurse | Sort-Object FullName)) {
    $rel = $item.FullName.Substring($root.Length).TrimStart('\')
    if ($item.PSIsContainer) { [void]$lines.Add("D|$rel") }
    else {
      $hash = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
      [void]$lines.Add("F|$rel|$($item.Length)|$hash|$($item.LastWriteTimeUtc.Ticks)")
    }
  }
  return ($lines -join "`n")
}

function Invoke-RegExe([string[]]$regArgs) {
  $psi = New-Object System.Diagnostics.ProcessStartInfo
  $psi.FileName = 'reg.exe'
  $psi.UseShellExecute = $false
  $psi.CreateNoWindow = $true
  $psi.RedirectStandardOutput = $true
  $psi.RedirectStandardError = $true
  $parts = @()
  foreach ($a in $regArgs) {
    if ($a -match '\s') { $parts += ('"' + $a + '"') } else { $parts += $a }
  }
  $psi.Arguments = ($parts -join ' ')
  $proc = New-Object System.Diagnostics.Process
  $proc.StartInfo = $psi
  [void]$proc.Start()
  $outTask = $proc.StandardOutput.ReadToEndAsync()
  $errTask = $proc.StandardError.ReadToEndAsync()
  $proc.WaitForExit()
  return [pscustomobject]@{ ExitCode = $proc.ExitCode; Stdout = $outTask.Result; Stderr = $errTask.Result }
}

function Get-RegDefaultValue([string]$path) {
  $r = Split-RegPath $path
  $k = $r.Root.OpenSubKey($r.Sub, $false)
  if ($null -eq $k) { return $null }
  try { return $k.GetValue('', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
  finally { $k.Close() }
}

function Get-PeMachine([string]$path) {
  $fs = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
  try {
    $br = New-Object IO.BinaryReader($fs)
    $fs.Position = 0x3c
    $peOffset = $br.ReadInt32()
    $fs.Position = $peOffset
    if ($br.ReadUInt32() -ne 0x00004550) { throw "Not a PE file: $path" }
    return [int]$br.ReadUInt16()
  } finally { $fs.Dispose() }
}

function Restore-RegistrySnapshot {
  # Restore existing tracked keys from full .reg exports: delete the key first
  # so values/subkeys created by the test cannot survive a merge import; then
  # delete keys that did not exist before this test (deepest first).
  foreach ($entry in ($script:existingBackups.GetEnumerator() | Sort-Object { $_.Key.Length })) {
    [void](Invoke-RegExe @('delete', $entry.Key, '/f'))
    $imp = Invoke-RegExe @('import', $entry.Value)
    if ($imp.ExitCode -ne 0) { throw "Registry restore import failed for $($entry.Key): $($imp.Stderr.Trim()) $($imp.Stdout.Trim())" }
  }
  foreach ($path in ($script:absentBefore | Sort-Object { $_.Length } -Descending)) {
    if (Test-RegKeyExists $path) {
      [void](Invoke-RegExe @('delete', $path, '/f'))
    }
  }
}

function Get-ExpectedXllName {
  $p = 'SOFTWARE\Microsoft\Office\ClickToRun\Configuration'
  foreach ($root in @([Microsoft.Win32.Registry]::LocalMachine, [Microsoft.Win32.Registry]::CurrentUser)) {
    $k = $root.OpenSubKey($p, $false)
    if ($k) {
      $v = [string]$k.GetValue('Platform', '')
      $k.Close()
      if ($v) { return $(if ($v -ieq 'x64') { 'CryptoRtdXll64-packed.xll' } else { 'CryptoRtdXll-packed.xll' }) }
    }
  }
  if ([Environment]::Is64BitOperatingSystem) { return 'CryptoRtdXll64-packed.xll' }
  return 'CryptoRtdXll-packed.xll'
}

function Get-FreeOpenValueName($optionsSnapshot) {
  foreach ($n in 90..99) {
    $name = "OPEN$n"
    if ($optionsSnapshot -notmatch "(?m)^VAL\|$name\|") { return $name }
  }
  throw 'No free OPEN90..99 registry name for test'
}

$legacyDir = 'C:\CryptoRtd'
$legacySnapshotBefore = $null
if (Test-Path -LiteralPath $legacyDir) {
  # The installer's CleanupLegacySharedInstall targets these known files in
  # C:\CryptoRtd. If any exist, refuse rather than risk altering a real legacy
  # installation; on clean/leftover (unins000.*) folders it is a no-op.
  $legacyTargets = @('CryptoRtdXll64-packed.xll','CryptoRtdXll-packed.xll','CryptoRtd-Sample.xlsx','LEIA-ME.md','README.md','LICENSE','THIRD-PARTY-NOTICES.md','config.example.json')
  $risky = @($legacyTargets | Where-Object { Test-Path -LiteralPath (Join-Path $legacyDir $_) })
  if ($risky.Count -gt 0 -and -not $SkipLegacyDirCheck) {
    throw "Refusing E2E: $legacyDir contains files targeted by CleanupLegacySharedInstall ($($risky -join ', ')). Use a clean VM or -SkipLegacyDirCheck."
  }
  $legacySnapshotBefore = Get-DirSnapshot $legacyDir
}

$tmpRoot = Join-Path ([IO.Path]::GetTempPath()) ('CryptoRtdInstallerE2E-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $tmpRoot | Out-Null
$backupDir = Join-Path $tmpRoot 'regbackup'
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
$script:existingBackups = @{}
$script:absentBefore = New-Object System.Collections.Generic.List[string]
$snapshotBefore = $null
$pass = $false
try {
  # ---- Registry snapshot + full exports ----
  $snapshotBefore = Get-RegistrySnapshot
  $bi = 0
  foreach ($path in $trackedKeys) {
    if (Test-RegKeyExists $path) {
      $bi++
      $file = Join-Path $backupDir ("key$bi.reg")
      $exp = Invoke-RegExe @('export', $path, $file, '/y')
      if ($exp.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $file)) { throw "Registry export failed for ${path}: $($exp.Stderr.Trim())" }
      $script:existingBackups[$path] = $file
    } else {
      $script:absentBefore.Add($path)
    }
  }

  $expectedXll = Get-ExpectedXllName
  $otherXll = if ($expectedXll -eq 'CryptoRtdXll64-packed.xll') { 'CryptoRtdXll-packed.xll' } else { 'CryptoRtdXll64-packed.xll' }
  $expectedInstalled = @(
    $expectedXll, 'CryptoRtd-Sample.xlsx', 'LEIA-ME.md', 'LICENSE',
    'THIRD-PARTY-NOTICES.md', 'config.example.json', 'unins000.exe', 'unins000.dat'
  )
  $foreignFiles = [ordered]@{
    'CryptoRtd-Sample.xlsx' = (Get-FileHash -LiteralPath (Join-Path $repoRoot 'samples\CryptoRtd-Sample.xlsx') -Algorithm SHA256).Hash.ToLowerInvariant()
    'LEIA-ME.md' = (Get-FileHash -LiteralPath (Join-Path $repoRoot 'README.md') -Algorithm SHA256).Hash.ToLowerInvariant()
    'LICENSE' = (Get-FileHash -LiteralPath (Join-Path $repoRoot 'LICENSE') -Algorithm SHA256).Hash.ToLowerInvariant()
    'THIRD-PARTY-NOTICES.md' = (Get-FileHash -LiteralPath (Join-Path $repoRoot 'THIRD-PARTY-NOTICES.md') -Algorithm SHA256).Hash.ToLowerInvariant()
    'config.example.json' = (Get-FileHash -LiteralPath (Join-Path $repoRoot 'config.example.json') -Algorithm SHA256).Hash.ToLowerInvariant()
    $expectedXll = (Get-FileHash -LiteralPath (Join-Path $publishDir $expectedXll) -Algorithm SHA256).Hash.ToLowerInvariant()
  }

  function Invoke-Installer([string]$target) {
    $argLine = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /NOCLOSEAPPLICATIONS /TASKS="" /DIR="' + $target + '"'
    $p = Start-Process -FilePath $InstallerPath -ArgumentList $argLine -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "Installer exit code $($p.ExitCode) for $target" }
  }
  function Invoke-Uninstaller([string]$target) {
    $unins = Join-Path $target 'unins000.exe'
    if (-not (Test-Path -LiteralPath $unins)) { throw "Uninstaller missing: $unins" }
    $p = Start-Process -FilePath $unins -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS' -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "Uninstaller exit code $($p.ExitCode) for $target" }
  }
  function Wait-PathGone([string]$path, [int]$timeoutMs = 15000) {
    $deadline = [DateTime]::UtcNow.AddMilliseconds($timeoutMs)
    while ([DateTime]::UtcNow -lt $deadline) {
      if (-not (Test-Path -LiteralPath $path)) { return $true }
      Start-Sleep -Milliseconds 200
    }
    return -not (Test-Path -LiteralPath $path)
  }
  function Assert-InstalledFiles([string]$target, [string[]]$userFiles = @()) {
    $names = @(Get-ChildItem -LiteralPath $target -Force | Select-Object -ExpandProperty Name)
    foreach ($required in $expectedInstalled) {
      if ($names -notcontains $required) { throw "Missing installed file: $required in $target" }
    }
    if ($names -contains $otherXll) { throw "Wrong-bitness XLL installed: $otherXll" }
    foreach ($f in @($names | Where-Object { $_ -notin $expectedInstalled -and $_ -notin $userFiles })) {
      if ($f -match '\.(dll|pdb|dna)$' -or $f -match '\.xml$') { throw "Unexpected loose legacy artifact installed: $f" }
      if ($f -notin @('config.json','logs','custom-user.txt')) { throw "Unexpected file installed: $f" }
    }
    foreach ($rel in $foreignFiles.Keys) {
      $hash = (Get-FileHash -LiteralPath (Join-Path $target $rel) -Algorithm SHA256).Hash.ToLowerInvariant()
      if ($hash -ne $foreignFiles[$rel]) { throw "Installed file hash mismatch: $rel" }
    }
    $expectedMachine = if ($expectedXll -match '64') { 0x8664 } else { 0x14c }
    $actualMachine = Get-PeMachine (Join-Path $target $expectedXll)
    if ($actualMachine -ne $expectedMachine) {
      throw ("Installed XLL PE machine 0x{0:x4} != expected 0x{1:x4}" -f $actualMachine, $expectedMachine)
    }
  }
  function Seed-ForeignAndCom([string]$target, [string]$expectedXll) {
    # Foreign ProgIds must be preserved by uninstaller. Only create a test
    # ProgId when it did not exist; otherwise capture and preserve the real one.
    $foreignExpected = @{}
    foreach ($name in @('NATSExcel','RedisExcel','CcxtExcel')) {
      $kp = "HKCU:\Software\Classes\$name"
      if (-not (Test-RegKeyExists "HKCU\Software\Classes\$name")) {
        New-Item -Path $kp -Force | Out-Null
        Set-Item -LiteralPath $kp -Value "Foreign-$name-Test"
      }
      $foreignExpected[$name] = Get-RegDefaultValue "HKCU\Software\Classes\$name"
    }
    # Our ProgId + CLSID + legacy CLSID point to the temporary installation and
    # must be removed by the uninstaller (restored from backup in finally).
    $cryptoKey = 'HKCU:\Software\Classes\crypto'
    if (-not (Test-Path -LiteralPath $cryptoKey)) { New-Item -Path $cryptoKey -Force | Out-Null }
    $cryptoClsid = Join-Path $cryptoKey 'CLSID'
    if (-not (Test-Path -LiteralPath $cryptoClsid)) { New-Item -Path $cryptoClsid -Force | Out-Null }
    Set-Item -LiteralPath $cryptoClsid -Value $ourClsid
    foreach ($g in @($ourClsid, $legacyClsid)) {
      $inproc = "HKCU:\Software\Classes\CLSID\$g\InprocServer32"
      New-Item -Path $inproc -Force | Out-Null
      Set-Item -LiteralPath $inproc -Value (Join-Path $target $expectedXll)
      New-ItemProperty -Path $inproc -Name 'ThreadingModel' -Value 'Both' -PropertyType String -Force | Out-Null
    }
    # Seed office OPEN entries: our temp XLL (uninstaller must remove) and a
    # foreign add-in (must be preserved). Names are chosen free from baseline.
    $opt = 'HKCU:\Software\Microsoft\Office\16.0\Excel\Options'
    if (-not (Test-Path -LiteralPath $opt)) { New-Item -Path $opt -Force | Out-Null }
    $foreignOpen = Get-FreeOpenValueName $snapshotBefore
    New-ItemProperty -Path $opt -Name $foreignOpen -Value '"C:\FakeForeign\OtherAddin64.xll"' -PropertyType String -Force | Out-Null
    $ourOpen = Get-FreeOpenValueName ($snapshotBefore + "`nVAL|$foreignOpen|")
    New-ItemProperty -Path $opt -Name $ourOpen -Value ('"' + (Join-Path $target $expectedXll) + '"') -PropertyType String -Force | Out-Null
    return [pscustomobject]@{ ForeignOpen = $foreignOpen; OurOpen = $ourOpen; ForeignProgIds = $foreignExpected }
  }

  # ---- Phase A: pre-existing user files preserved + foreign/COM cleanup ----
  $targetA = Join-Path $tmpRoot 'Instalação Ação & Teste'
  New-Item -ItemType Directory -Force -Path (Join-Path $targetA 'logs') | Out-Null
  [IO.File]::WriteAllText((Join-Path $targetA 'config.json'), '{"user":"keep-e2e-config"}', (New-Object Text.UTF8Encoding($false)))
  [IO.File]::WriteAllText((Join-Path $targetA 'logs\cryptortd.log'), "USER-LOG-KEEP`n", (New-Object Text.UTF8Encoding($false)))
  [IO.File]::WriteAllText((Join-Path $targetA 'custom-user.txt'), 'UNKNOWN-KEEP', (New-Object Text.UTF8Encoding($false)))
  Invoke-Installer $targetA
  Assert-InstalledFiles $targetA @('config.json','logs','custom-user.txt')
  if ([IO.File]::ReadAllText((Join-Path $targetA 'config.json')) -ne '{"user":"keep-e2e-config"}') { throw 'E2E config.json was overwritten' }
  if ([IO.File]::ReadAllText((Join-Path $targetA 'logs\cryptortd.log')) -ne "USER-LOG-KEEP`n") { throw 'E2E log was overwritten' }
  if (-not (Test-RegKeyExists $uninstallKeyPath)) { throw 'Uninstall key not created by installer' }
  $seeded = Seed-ForeignAndCom $targetA $expectedXll
  Invoke-Uninstaller $targetA
  foreach ($f in @($expectedXll, $otherXll, 'CryptoRtd-Sample.xlsx', 'LEIA-ME.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'config.example.json', 'unins000.exe', 'unins000.dat')) {
    if (Test-Path -LiteralPath (Join-Path $targetA $f)) { throw "Uninstaller left installed file: $f" }
  }
  if (-not (Test-Path -LiteralPath (Join-Path $targetA 'config.json')) -or
      [IO.File]::ReadAllText((Join-Path $targetA 'config.json')) -ne '{"user":"keep-e2e-config"}') { throw 'Uninstaller removed/changed user config.json' }
  if (-not (Test-Path -LiteralPath (Join-Path $targetA 'logs\cryptortd.log')) -or
      [IO.File]::ReadAllText((Join-Path $targetA 'logs\cryptortd.log')) -ne "USER-LOG-KEEP`n") { throw 'Uninstaller removed/changed user log' }
  if (-not (Test-Path -LiteralPath (Join-Path $targetA 'custom-user.txt'))) { throw 'Uninstaller removed unknown user file' }
  if (Test-RegKeyExists $uninstallKeyPath) { throw 'Uninstaller left uninstall key' }
  if (Test-RegKeyExists 'HKCU\Software\Classes\crypto') {
    throw 'Uninstaller left our crypto ProgId'
  }
  foreach ($g in @($ourClsid, $legacyClsid)) {
    if (Test-RegKeyExists "HKCU\Software\Classes\CLSID\$g") { throw "Uninstaller left CLSID $g" }
  }
  $optPath = 'HKCU\Software\Microsoft\Office\16.0\Excel\Options'
  foreach ($n in @($seeded.ForeignOpen)) {
    $r = Split-RegPath $optPath; $ok = $r.Root.OpenSubKey($r.Sub, $false)
    if ($null -eq $ok -or $null -eq $ok.GetValue($n)) { throw "Uninstaller removed foreign OPEN value $n" }
    $ok.Close()
  }
  $r = Split-RegPath $optPath; $ok = $r.Root.OpenSubKey($r.Sub, $false)
  if ($null -ne $ok -and $null -ne $ok.GetValue($seeded.OurOpen)) { throw "Uninstaller left our auto-load OPEN value $($seeded.OurOpen)" }
  if ($null -ne $ok) { $ok.Close() }
  foreach ($name in $seeded.ForeignProgIds.Keys) {
    if (-not (Test-RegKeyExists "HKCU\Software\Classes\$name")) { throw "Uninstaller removed foreign ProgId $name" }
    $expectedDefault = $seeded.ForeignProgIds[$name]
    $actualDefault = Get-RegDefaultValue "HKCU\Software\Classes\$name"
    if (($null -eq $expectedDefault) -ne ($null -eq $actualDefault) -or
        ($null -ne $expectedDefault -and [string]$actualDefault -ne [string]$expectedDefault)) {
      throw "Foreign ProgId $name value changed (expected '$expectedDefault' got '$actualDefault')"
    }
  }

  # ---- Phase B: fresh empty directory; uninstaller removes folder ----
  $targetB = Join-Path $tmpRoot 'Instalação B Ação & Teste'
  Invoke-Installer $targetB
  Assert-InstalledFiles $targetB
  if (-not (Test-RegKeyExists $uninstallKeyPath)) { throw 'Phase B uninstall key not created' }
  Invoke-Uninstaller $targetB
  if (-not (Wait-PathGone $targetB 15000)) {
    $left = @(Get-ChildItem -LiteralPath $targetB -Force -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Name)
    throw ("Uninstaller did not remove empty install folder; left: " + ($left -join ', '))
  }
  if (Test-RegKeyExists $uninstallKeyPath) { throw 'Phase B uninstaller left uninstall key' }

  $pass = $true
  Write-Host "PASS installer E2E ($version): silent install/uninstall in spaces+accents path; expected XLL=$expectedXll; preserved config/log/custom/foreign registry; removed our COM/OPEN/uninstall keys; removed empty folder; legacy C:\CryptoRtd unchanged"
}
finally {
  try { Restore-RegistrySnapshot } catch { Write-Host ("E2E registry restore error: " + $_.Exception.Message); $pass = $false }
  if ($null -ne $snapshotBefore) {
    $snapshotAfter = Get-RegistrySnapshot
    if ($snapshotAfter -ne $snapshotBefore) {
      Write-Host 'FAIL installer E2E registry snapshot differs after restore'
      $pass = $false
    } else { Write-Host 'PASS installer E2E registry snapshot identical before/after (exact restore)' }
  }
  if (Test-Path -LiteralPath $legacyDir) {
    $legacySnapshotAfter = Get-DirSnapshot $legacyDir
    if ($null -ne $legacySnapshotBefore -and $legacySnapshotAfter -ne $legacySnapshotBefore) {
      Write-Host 'FAIL installer E2E legacy C:\CryptoRtd changed'
      $pass = $false
    }
  }
  if (-not $KeepInstall -and (Test-Path -LiteralPath $tmpRoot)) {
    try { Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue } catch {}
  } elseif ($KeepInstall) {
    Write-Host "Kept E2E work dir: $tmpRoot"
  }
}
if (-not $pass) { exit 1 }
exit 0
