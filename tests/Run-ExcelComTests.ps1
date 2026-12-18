param(
  [string]$XllPath = '',
  [string]$Scenario = 'all',
  [int]$HistoryRefreshSec = 2,
  [int]$IdleCpuSeconds = 5,
  [string]$CpuMode = 'all',
  [switch]$IsolationSelfTest
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $XllPath) {
  $XllPath = Join-Path $repoRoot 'src\CryptoRtdXll\bin\Release\net48\publish\CryptoRtdXll64-packed.xll'
}
$XllPath = (Resolve-Path -LiteralPath $XllPath).Path

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class Win32PidComTests {
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    public static int FromHwnd(IntPtr hWnd) {
        uint pid;
        GetWindowThreadProcessId(hWnd, out pid);
        return (int)pid;
    }
}
"@

$baseDir = Join-Path ([IO.Path]::GetTempPath()) ('CryptoRtdExcelComTests-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $baseDir | Out-Null
$backupDir = Join-Path $baseDir 'regbackup'
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
$allChecks = New-Object System.Collections.Generic.List[object]
$allResults = [ordered]@{ baseDir = $baseDir; scenarios = [ordered]@{} }

# ---- COM registry backup (register XLL touches HKCU/HKU crypto + CLSID) ----
# Track which keys existed before so cleanup removes keys created on a clean
# machine instead of leaving crypto/CLSID pointing at a temporary XLL.
$comGuid = '{0C4B8374-4DDF-3328-BE1B-77A613C4464A}'
$roots = @('HKCU\Software\Classes')
try {
  foreach ($sid in (Get-ChildItem Registry::HKEY_USERS -ErrorAction SilentlyContinue | Select-Object -ExpandProperty PSChildName)) {
    if ($sid -like '*_Classes') { $roots += "HKU\$sid" }
  }
} catch {}
function Test-RegKey([string]$path) {
  try { & reg.exe query $path 2>$null | Out-Null; return ($LASTEXITCODE -eq 0) } catch { return $false }
}
$trackedKeys = New-Object System.Collections.Generic.List[string]
foreach ($root in $roots) {
  foreach ($sub in @("$root\crypto", "$root\crypto\CLSID", "$root\CLSID\$comGuid", "$root\CLSID\$comGuid\InprocServer32")) {
    if (-not $trackedKeys.Contains($sub)) { $trackedKeys.Add($sub) }
  }
}
$keyExistedBefore = @{}
foreach ($sub in $trackedKeys) { $keyExistedBefore[$sub] = Test-RegKey $sub }
$backupFiles = @(); $bi = 0
foreach ($root in $roots) {
  foreach ($sub in @("$root\crypto", "$root\CLSID\$comGuid")) {
    if (-not $keyExistedBefore[$sub]) { continue }
    $bi++; $file = Join-Path $backupDir ("bk$bi.reg")
    & reg.exe export $sub $file /y 2>$null | Out-Null
    if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $file)) { $backupFiles += $file }
  }
}
function Get-InprocPath([string]$regPath) {
  try { return [string](Get-Item -LiteralPath $regPath -ErrorAction Stop).GetValue('') } catch { return $null }
}
$inprocKeys = @("HKCU:\Software\Classes\CLSID\$comGuid\InprocServer32")
try {
  foreach ($sid in (Get-ChildItem Registry::HKEY_USERS -ErrorAction SilentlyContinue | Select-Object -ExpandProperty PSChildName)) {
    if ($sid -like '*_Classes') { $inprocKeys += "Registry::HKEY_USERS\$sid\CLSID\$comGuid\InprocServer32" }
  }
} catch {}
$inprocBefore = @{}; foreach ($k in $inprocKeys) { $inprocBefore[$k] = Get-InprocPath $k }
$statePath = Join-Path $baseDir 'registry-state.json'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
function Write-HarnessRegistryState([bool]$restored, [hashtable]$extra = @{}) {
  $state = [ordered]@{
    baseDir = $baseDir
    isolationSelfTest = [bool]$IsolationSelfTest
    keyExistedBefore = $keyExistedBefore
    backupFiles = $backupFiles
    inprocBefore = $inprocBefore
    inprocCurrent = @{}
    restored = $restored
  }
  foreach ($k in $inprocKeys) { $state.inprocCurrent[$k] = Get-InprocPath $k }
  foreach ($ek in $extra.Keys) { $state[$ek] = $extra[$ek] }
  [IO.File]::WriteAllText($statePath, ($state | ConvertTo-Json -Depth 8), $utf8NoBom)
}
function Restore-ComRegistryState {
  # Restore exported existing keys first, then remove keys that did not exist
  # before this run (deepest first). User config/installation files are untouched.
  foreach ($file in $backupFiles) { try { & reg.exe import $file 2>$null | Out-Null } catch {} }
  $createdKeys = @($trackedKeys | Where-Object { -not $keyExistedBefore[$_] } | Sort-Object { $_.Length } -Descending)
  foreach ($sub in $createdKeys) {
    if (Test-RegKey $sub) {
      try { & reg.exe delete $sub /f 2>$null | Out-Null } catch {}
    }
  }
  foreach ($k in $inprocKeys) {
    $p = $inprocBefore[$k]
    if ($p -ne $null) { try { Set-ItemProperty -LiteralPath $k -Name '(default)' -Value $p } catch {} }
  }
}
Write-HarnessRegistryState $false

if ($IsolationSelfTest) {
  # No Excel: create a synthetic key that did not exist, run the same restore
  # function and verify it is removed while existing COM keys are preserved.
  $synth = 'HKCU\Software\Classes\CryptoRtdHarnessSelfTest-' + [Guid]::NewGuid().ToString('N').Substring(0, 10)
  $keyExistedBefore[$synth] = $false
  $trackedKeys.Add($synth)
  & reg.exe add $synth /ve /d 'harness-self-test' /f 2>$null | Out-Null
  & reg.exe add "$synth\Child" /ve /d 'child' /f 2>$null | Out-Null
  $created = Test-RegKey $synth
  Restore-ComRegistryState
  $gone = -not (Test-RegKey $synth)
  Write-HarnessRegistryState $true @{ selfTestCreated = $created; selfTestRemoved = $gone }
  $ok = $created -and $gone
  Write-Host ("ISOLATION_SELF_TEST created={0} removed={1} key={2} state={3}" -f $created, $gone, $synth, $statePath)
  Write-Host ("ISOLATION_SELF_TEST_SUMMARY PASS={0} FAIL={1}" -f $(if ($ok) { 1 } else { 0 }), $(if ($ok) { 0 } else { 1 }))
  if (-not $ok) { exit 1 }
  exit 0
}

function Add-Check([string]$scenario, [string]$name, [bool]$cond, [string]$detail = '') {
  $script:allChecks.Add([pscustomobject]@{ scenario = $scenario; name = $name; pass = $cond; detail = $detail })
  Write-Host ("{0} [{1}] {2}{3}" -f $(if ($cond) { 'PASS' } else { 'FAIL' }), $scenario, $name, $(if ($detail) { ' :: ' + $detail } else { '' }))
}

function New-ScenarioEnv([string]$name, [int]$refreshSec = 10, [string]$level = 'Info', [hashtable]$levels = @{ HistoryUdf = 'Debug'; BinanceNet = 'Warn' }) {
  $dir = Join-Path $baseDir $name
  $xllDir = Join-Path $dir 'xll'
  $logDir = Join-Path $dir 'logs'
  New-Item -ItemType Directory -Force -Path $xllDir, $logDir | Out-Null
  $xll = Join-Path $xllDir 'CryptoRtdXll64-packed.xll'
  Copy-Item -LiteralPath $XllPath -Destination $xll -Force
  $cfg = [ordered]@{
    log = [ordered]@{ level = $level; levels = $levels; directory = $logDir; nlogConfig = '' }
    binance = [ordered]@{ apiKey = ''; secret = '' }
    historyRefreshSec = $refreshSec
  }
  $utf8 = New-Object System.Text.UTF8Encoding($false)
  [IO.File]::WriteAllText((Join-Path $xllDir 'config.json'), ($cfg | ConvertTo-Json -Depth 6), $utf8)
  return [pscustomobject]@{ Name = $name; Dir = $dir; Xll = $xll; LogDir = $logDir; LogFile = (Join-Path $logDir 'cryptortd.log') }
}

function Start-OwnExcel($env) {
  $before = @(Get-Process -Name EXCEL -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
  $excel = New-Object -ComObject Excel.Application
  $excel.Visible = $false
  $excel.DisplayAlerts = $false
  $excel.ScreenUpdating = $false
  $excel.EnableEvents = $false
  $pid2 = [Win32PidComTests]::FromHwnd([IntPtr]$excel.Hwnd)
  if ($before -contains $pid2) {
    try { $excel.Quit() } catch {}
    throw "COM reused existing Excel PID $pid2; refusing to touch it"
  }
  $reg = $excel.RegisterXLL($env.Xll)
  if (-not $reg) { try { $excel.Quit() } catch {}; throw "RegisterXLL returned false: $($env.Xll)" }
  return [pscustomobject]@{ Excel = $excel; Pid = $pid2; Env = $env; Before = $before; Workbook = $null }
}

function Release-Com($o) {
  if ($null -ne $o) { try { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($o) } catch {} }
}

function Close-OwnExcel($ctx) {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $ph = [ordered]@{ CloseError = ''; QuitError = '' }
  try { if ($ctx.Workbook) { Invoke-ComRetry { $ctx.Workbook.Close($false) } | Out-Null } } catch { $ph.CloseError = $_.Exception.Message }
  $ph.WbCloseMs = $sw.ElapsedMilliseconds
  Release-Com $ctx.Workbook; $ctx.Workbook = $null
  [GC]::Collect(); [GC]::WaitForPendingFinalizers()
  $ph.Gc1Ms = $sw.ElapsedMilliseconds - $ph.WbCloseMs
  try { Invoke-ComRetry { $ctx.Excel.Quit() } | Out-Null } catch { $ph.QuitError = $_.Exception.Message }
  $ph.QuitMs = $sw.ElapsedMilliseconds
  Release-Com $ctx.Excel; $ctx.Excel = $null
  $ph.ReleaseMs = $sw.ElapsedMilliseconds - $ph.QuitMs
  [GC]::Collect(); [GC]::WaitForPendingFinalizers()
  $ph.Gc2Ms = $sw.ElapsedMilliseconds - $ph.QuitMs
  $p = Get-Process -Id $ctx.Pid -ErrorAction SilentlyContinue
  $killed = $false
  if ($p) {
    if (-not $p.WaitForExit(10000)) {
      try { Stop-Process -Id $ctx.Pid -Force -ErrorAction SilentlyContinue } catch {}
      $killed = $true
    }
  }
  $sw.Stop()
  return [pscustomobject]@{ CloseMs = $sw.ElapsedMilliseconds; Killed = $killed; Phases = $ph }
}

function Invoke-ComRetry([scriptblock]$action, [int]$attempts = 60) {
  for ($retryAttempt = 0; $retryAttempt -lt $attempts; $retryAttempt++) {
    try { return (& $action) }
    catch {
      $msg = $_.Exception.Message
      if ($retryAttempt -eq ($attempts - 1) -or $msg -notmatch '0x80010001|0x8001010A|0x800AC472|rejeitad|rejected|busy|ocupad') { throw }
      Start-Sleep -Milliseconds 100
    }
  }
}

function Get-Cell($ws, [string]$addr) {
  $rng = $null
  try {
    $rng = Invoke-ComRetry { $ws.Range($addr) }
    return (Invoke-ComRetry { $rng.Value2 })
  } finally { Release-Com $rng }
}

function Get-CellFormat($ws, [string]$addr) {
  $rng = $null
  try {
    $rng = Invoke-ComRetry { $ws.Range($addr) }
    return (Invoke-ComRetry { $rng.NumberFormat })
  } finally { Release-Com $rng }
}

function Get-CellText($ws, [string]$addr) {
  $rng = $null
  try {
    $rng = Invoke-ComRetry { $ws.Range($addr) }
    return (Invoke-ComRetry { $rng.Text })
  } finally { Release-Com $rng }
}

function Get-RangeValues($ws, [string]$addr) {
  $rng = $null
  try {
    $rng = Invoke-ComRetry { $ws.Range($addr) }
    $v = Invoke-ComRetry { $rng.Value2 }
    $out = New-Object System.Collections.Generic.List[object]
    if ($v -is [System.Array]) {
      if ($v.Rank -eq 2) {
        $rows = $v.GetLength(0); $cols = $v.GetLength(1)
        $r0 = $v.GetLowerBound(0); $c0 = $v.GetLowerBound(1)
        for ($i = 0; $i -lt $rows; $i++) {
          for ($j = 0; $j -lt $cols; $j++) { $out.Add($v.GetValue($i + $r0, $j + $c0)) }
        }
      } else {
        foreach ($item in $v) { $out.Add($item) }
      }
    } else { $out.Add($v) }
    return $out.ToArray()
  } finally { Release-Com $rng }
}

function Get-ColumnWidth($ws, [string]$col) {
  $rng = $null
  try {
    $rng = Invoke-ComRetry { $ws.Range("${col}1") }
    return [double](Invoke-ComRetry { $rng.ColumnWidth })
  } finally { Release-Com $rng }
}

function Get-WorksheetNames($ctx) {
  $names = New-Object 'System.Collections.Generic.List[string]'
  $count = [int](Invoke-ComRetry { $ctx.Workbook.Worksheets.Count })
  for ($i = 1; $i -le $count; $i++) {
    $idx = $i; $shr = $null
    try {
      $shr = Invoke-ComRetry { $ctx.Workbook.Worksheets.Item($idx) }
      $nm = [string](Invoke-ComRetry { $shr.Name })
      $names.Add($nm)
    } finally { Release-Com $shr }
  }
  return $names.ToArray()
}

function Get-WorksheetByName($ctx, [string]$name) {
  return (Invoke-ComRetry { $ctx.Workbook.Worksheets.Item($name) })
}

function Set-Formula2($ws, [string]$addr, [string]$formula) {
  $rng = $null
  try {
    $rng = Invoke-ComRetry { $ws.Range($addr) }
    try { Invoke-ComRetry { $rng.Formula2 = $formula } | Out-Null }
    catch { Invoke-ComRetry { $rng.FormulaArray = $formula } | Out-Null }
  } finally { Release-Com $rng }
}

function Set-FormulaBlock($ws, [string]$addr, [string[]]$formulas) {
  $arr = New-Object 'object[,]' $formulas.Count, 1
  for ($i = 0; $i -lt $formulas.Count; $i++) { $arr.SetValue($formulas[$i], $i, 0) }
  $rng = $null
  $blockOk = $false
  try {
    if ($addr -eq 'A1') { $rng = Invoke-ComRetry { $ws.Range(("A1:A" + $formulas.Count)) } } else { $rng = Invoke-ComRetry { $ws.Range($addr) } }
    try { Invoke-ComRetry { $rng.Formula = $arr } | Out-Null; $blockOk = $true } catch {}
  } finally { Release-Com $rng }
  if (-not $blockOk) {
    $anchor = $null
    try {
      $anchor = Invoke-ComRetry { $ws.Range($addr) }
      for ($bi = 0; $bi -lt $formulas.Count; $bi++) {
        $cell = $null
        try {
          $cell = Invoke-ComRetry { $anchor.Offset($bi, 0) }
          try { Invoke-ComRetry { $cell.Formula = $formulas[$bi] } | Out-Null }
          catch { $script:formulaBlockRejects = @($script:formulaBlockRejects) + $formulas[$bi] }
        } finally { Release-Com $cell }
      }
    } finally { Release-Com $anchor }
  }
}

function Get-ColumnValues($ws, [int]$count, [string]$col = 'A') {
  $rng = $null
  try {
    $rng = Invoke-ComRetry { $ws.Range("$col`1`:$col$count") }
    $v = Invoke-ComRetry { $rng.Value2 }
    $out = New-Object System.Collections.Generic.List[object]
    if ($v -is [System.Array]) {
      if ($v.Rank -eq 1) {
        foreach ($item in $v) { $out.Add($item) }
      } else {
        $rows = $v.GetLength(0); $cols = $v.GetLength(1)
        $r0 = $v.GetLowerBound(0); $c0 = $v.GetLowerBound(1)
        for ($i = 0; $i -lt $rows; $i++) {
          for ($j = 0; $j -lt $cols; $j++) { $out.Add($v.GetValue($i + $r0, $j + $c0)) }
        }
      }
    } else { $out.Add($v) }
    return $out.ToArray()
  } finally { Release-Com $rng }
}

function Get-LogLines([string]$file) {
  if (-not (Test-Path -LiteralPath $file)) { return @() }
  return @(Get-Content -LiteralPath $file -ErrorAction SilentlyContinue)
}

function Get-LogStats([string]$file) {
  $lines = @(Get-LogLines $file)
  return [pscustomobject]@{
    Lines = $lines.Count
    Warn = @($lines | Where-Object { $_ -match '\|WARN\|' }).Count
    Error = @($lines | Where-Object { $_ -match '\|(ERROR|FATAL)\|' }).Count
    FirstValueError = @($lines | Where-Object { $_ -match 'First value ' -and $_ -match 'ERROR:' }).Count
  }
}

function Get-FetchCount([string]$logFile, [string]$instrument = '', [int]$limit = -1) {
  $lines = Get-LogLines $logFile
  $pat = 'CRYPTORTD_HISTORY fetched'
  if ($instrument) { $pat += " instrument=$instrument " }
  if ($limit -ge 0) { $pat += "limit=$limit " }
  return @($lines | Where-Object { $_.Contains($pat) }).Count
}

function Wait-FetchAtLeast([string]$logFile, [string]$instrument, [int]$limit, [int]$minCount, [int]$timeoutMs = 6000) {
  $deadline = [DateTime]::UtcNow.AddMilliseconds($timeoutMs)
  $count = Get-FetchCount $logFile $instrument $limit
  while ($count -lt $minCount -and [DateTime]::UtcNow -lt $deadline) {
    Start-Sleep -Milliseconds 150
    $count = Get-FetchCount $logFile $instrument $limit
  }
  return $count
}

function Measure-IdleCpu([int]$pid2, [int]$seconds = 5) {
  $p = Get-Process -Id $pid2 -ErrorAction Stop
  $t0 = $p.TotalProcessorTime.TotalMilliseconds
  Start-Sleep -Seconds $seconds
  $p = Get-Process -Id $pid2 -ErrorAction Stop
  $t1 = $p.TotalProcessorTime.TotalMilliseconds
  $cpuPct = [math]::Round((($t1 - $t0) / ($seconds * 1000.0)) * 100.0, 2)
  return [pscustomobject]@{ CpuPct = $cpuPct; PrivateMB = [math]::Round($p.PrivateMemorySize64 / 1MB, 1); WsMB = [math]::Round($p.WorkingSet64 / 1MB, 1); Threads = $p.Threads.Count; Handles = $p.HandleCount }
}

function Add-Worksheet($ctx, [string]$sheetName) {
  $ws = Invoke-ComRetry { $ctx.Workbook.Worksheets.Add() }
  if (-not [string]::IsNullOrEmpty($sheetName)) {
    Invoke-ComRetry { $ws.Name = $sheetName } | Out-Null
  }
  return $ws
}

function Initialize-Sheet($ctx, [string]$sheetName = 'Dados') {
  $ctx.Workbook = Invoke-ComRetry { $ctx.Excel.Workbooks.Add() }
  $ws = Invoke-ComRetry { $ctx.Workbook.Worksheets.Item(1) }
  Invoke-ComRetry { $ws.Name = $sheetName } | Out-Null
  return $ws
}

function Run-LazyScenario {
  $env = New-ScenarioEnv 'lazy' 10
  $ctx = $null; $res = [ordered]@{}
  try {
    $ctx = Start-OwnExcel $env
    $ws = Initialize-Sheet $ctx 'Lazy'
    Invoke-ComRetry { $ws.Range('A1').Formula = '=RTD("crypto",,"CLOCK")' } | Out-Null
    Start-Sleep -Milliseconds 1800
    $lines = Get-LogLines $env.LogFile
    $cbBefore = @($lines | Where-Object { $_ -match 'Starting Coinbase adapter|ws-feed\.exchange\.coinbase\.com' }).Count
    Add-Check 'lazy' 'no Coinbase socket/log for CLOCK-only workbook' ($cbBefore -eq 0) ("matches=$cbBefore")
    Invoke-ComRetry { $ws.Range('A2').Formula = '=RTD("crypto",,"COINBASE","BTC-USD","BID")' } | Out-Null
    $val = $null
    for ($i = 0; $i -lt 40; $i++) {
      Start-Sleep -Milliseconds 250
      $val = Get-Cell $ws 'A2'
      if ($val -is [double] -or $val -is [decimal] -or ($val -is [string] -and $val -notmatch '^<\?>\s*$' -and $val -notmatch '^ERROR')) { break }
    }
    $lines = Get-LogLines $env.LogFile
    $cbAfter = @($lines | Where-Object { $_ -match 'Starting Coinbase adapter' }).Count
    Add-Check 'lazy' 'Coinbase connects on first Coinbase formula' ($val -is [double] -and $cbAfter -ge 1) ("value=$val cbStart=$cbAfter")
    Release-Com $ws; $ws = $null; [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    $res.value = $val; $res.close = Close-OwnExcel $ctx; $ctx = $null
  } finally { if ($ctx) { Close-OwnExcel $ctx | Out-Null } }
  return $res
}

function Run-FanoutScenario {
  $env = New-ScenarioEnv 'fanout' 10
  $ctx = $null; $res = [ordered]@{}
  try {
    $ctx = Start-OwnExcel $env
    $ws = Initialize-Sheet $ctx 'Fanout'
    $seen = New-Object 'System.Collections.Generic.HashSet[string]'
    $list = New-Object 'System.Collections.Generic.List[string]'
    function Add-F([string]$f) { if ($seen.Add($f)) { [void]$list.Add($f) } }
    Add-F '=RTD("crypto",,"CLOCK")'
    foreach ($sym in @('BTCUSDT','ETHUSDT','BNBUSDT','SOLUSDT','XRPUSDT','ADAUSDT')) {
      foreach ($fld in @('BID','ASK','LAST','HIGH','LOW','VOL','QUOTE_VOL','VWAP','SPREAD','BID_SIZE','ASK_SIZE','LAST_SIZE','OPEN','CLOSE','CLOSE_TIME','OPEN_TIME','TRADES','FIRST_ID','LAST_ID','PRICE_CHANGE')) {
        Add-F "=RTD(""crypto"",,""BINANCE"",""$sym"",""$fld"")"
      }
    }
    foreach ($sym in @('BTCUSDT','ETHUSDT')) {
      foreach ($fld in @('BID_DEPTH','ASK_DEPTH','BID_DEPTH_SIZE','ASK_DEPTH_SIZE')) { foreach ($d in 0..4) { Add-F "=RTD(""crypto"",,""BINANCE_DEPTH"",""$sym"",""$fld"",$d)" } }
    }
    foreach ($sym in @('BTCUSDT','ETHUSDT')) {
      foreach ($iv in 0..2) { foreach ($fld in @('OPEN','HIGH','LOW','CLOSE','VOL','QUOTE_VOL','TRADES','INTERVAL')) { Add-F "=RTD(""crypto"",,""BINANCE_CANDLE"",""$sym"",$iv,""$fld"")" } }
    }
    foreach ($sym in @('BTCUSDT','ETHUSDT')) {
      foreach ($fld in @('PRICE','QUANTITY','TRADE_TIME','TRADE_ID','SYMBOL','BUYER_IS_MAKER','FIRST_ID','LAST_ID')) { Add-F "=RTD(""crypto"",,""BINANCE_TRADE"",""$sym"",""$fld"")" }
    }
    foreach ($sym in @('BTCUSDT','ETHUSDT')) {
      foreach ($fld in @('LAST','HIGH','LOW','VOL','QUOTE_VOL','VWAP','PRICE_CHANGE','PRICE%','TRADES','FIRST_ID','LAST_ID','OPEN_TIME','CLOSE_TIME','SYMBOL','LAST_SIZE','OPEN')) { Add-F "=RTD(""crypto"",,""BINANCE_FUTURES"",""$sym"",""$fld"")" }
      foreach ($fld in @('BID','ASK','BID_SIZE','ASK_SIZE','SPREAD','MARK_PRICE','INDEX_PRICE','FUNDING_RATE','NEXT_FUNDING_TIME','SETTLE_PRICE')) { Add-F "=RTD(""crypto"",,""BINANCE_FUTURES"",""$sym"",""$fld"")" }
    }
    foreach ($sym in @('BTCUSDT','ETHUSDT')) {
      foreach ($fld in @('BID_DEPTH','ASK_DEPTH','BID_DEPTH_SIZE','ASK_DEPTH_SIZE')) { foreach ($d in 0..2) { Add-F "=RTD(""crypto"",,""BINANCE_FUTURES_DEPTH"",""$sym"",""$fld"",$d)" } }
    }
    foreach ($sym in @('BTCUSDT','ETHUSDT')) {
      foreach ($iv in 0..2) { foreach ($fld in @('OPEN','HIGH','LOW','CLOSE','VOL','INTERVAL')) { Add-F "=RTD(""crypto"",,""BINANCE_FUTURES_CANDLE"",""$sym"",$iv,""$fld"")" } }
    }
    foreach ($sym in @('BTCUSDT','ETHUSDT')) {
      foreach ($fld in @('PRICE','QUANTITY','TRADE_TIME','TRADE_ID','SYMBOL','BUYER_IS_MAKER','EVENT_TIME')) { Add-F "=RTD(""crypto"",,""BINANCE_FUTURES_TRADE"",""$sym"",""$fld"")" }
    }
    foreach ($prod in @('BTC-USD','ETH-USD')) {
      foreach ($fld in @('BID','BID_SIZE','ASK','ASK_SIZE','LAST','LAST_SIZE','SIDE','OPEN','HIGH','LOW','VOL','VOL_30D','TRADE_ID','TIME','SYMBOL')) { Add-F "=RTD(""crypto"",,""COINBASE"",""$prod"",""$fld"")" }
    }
    foreach ($fld in @('BID','ASK','BID_SIZE','ASK_SIZE','SPREAD','MARK_PRICE','INDEX_PRICE','SETTLE_PRICE')) { Add-F "=RTD(""crypto"",,""BINANCE_FUTURES_COIN"",""BTCUSD_PERP"",""$fld"")" }
    $formulas = $list.ToArray()
    if ($formulas.Count -gt 350) { $formulas = $formulas[0..349] }
    Add-Check 'fanout' 'unique formula/topic mix >= 300' ($formulas.Count -ge 300) ("cells=" + $formulas.Count)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Set-FormulaBlock $ws 'A1' $formulas
    $ready = 0; $errors = 0; $pending = 0
    while ($sw.ElapsedMilliseconds -lt 22000) {
      Start-Sleep -Milliseconds 250
      $vals = Get-ColumnValues $ws $formulas.Count
      $ready = 0; $errors = 0; $pending = 0
      foreach ($v in $vals) {
        if ($null -eq $v -or ($v -is [string] -and ($v.Trim() -eq '' -or $v -eq '<?>'))) { $pending++ }
        elseif (($v -is [string] -and ($v -match '^ERROR|^<!>|^#(N/A|VALUE|REF|NAME|NUM|DIV|SPILL)')) -or ($v -is [int] -and $v -lt 0 -and $v -gt -2147483648)) { $errors++ }
        else { $ready++ }
      }
      if ($pending -eq 0) { break }
    }
    $sw.Stop()
    $stats = Get-LogStats $env.LogFile
    Add-Check 'fanout' 'all 350 cells filled without ERROR' ($ready -eq $formulas.Count -and $errors -eq 0) ("ready=$ready/$($formulas.Count) errors=$errors pending=$pending ms=$($sw.ElapsedMilliseconds)")
    $warnAfter = $stats.Warn
    Start-Sleep -Milliseconds 1200
    $linesAfter = (Get-LogLines $env.LogFile).Count
    Add-Check 'fanout' 'no tick log growth while idle' ($linesAfter -eq $stats.Lines) ("before=$($stats.Lines) after=$linesAfter warnings=$warnAfter errors=$($stats.Error)")
    $res.formulas = $formulas.Count; $res.fillMs = $sw.ElapsedMilliseconds; $res.ready = $ready; $res.errors = $errors; $res.log = $stats
    Release-Com $ws; $ws = $null; [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    $res.close = Close-OwnExcel $ctx; $ctx = $null
    Add-Check 'fanout' 'fast close' ($res.close.CloseMs -lt 8000 -and -not $res.close.Killed -and -not $res.close.Phases.QuitError -and -not $res.close.Phases.CloseError) ("closeMs=$($res.close.CloseMs) killed=$($res.close.Killed) phases=$($res.close.Phases | ConvertTo-Json -Compress)")
  } finally { if ($ctx) { Close-OwnExcel $ctx | Out-Null } }
  return $res
}

function Run-AdversarialScenario {
  $env = New-ScenarioEnv 'adversarial' 10
  $ctx = $null; $res = [ordered]@{}
  try {
    $ctx = Start-OwnExcel $env
    $ws = Initialize-Sheet $ctx 'Adversarial'
    $valid = New-Object 'System.Collections.Generic.List[string]'
    $invalid = New-Object 'System.Collections.Generic.List[string]'
    $validSeen = New-Object 'System.Collections.Generic.HashSet[string]'
    $invalidSeen = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($f in @(
      '=RTD("crypto",,"BINANCE","BTCUSDT","BID")',
      '=RTD("crypto",,"BINANCE","BTCUSDT","LAST")',
      '=RTD("crypto",,"COINBASE","BTC-USD","BID")',
      '=RTD("crypto",,"COINBASE","BTC-USD","TIME")',
      '=RTD("crypto",,"BINANCE_FUTURES","BTCUSDT","BID")'
    )) { if ($validSeen.Add($f)) { [void]$valid.Add($f) } }
    function Add-Invalid([string]$f) { if ($invalidSeen.Add($f)) { [void]$invalid.Add($f) } }
    foreach ($bad in @('BTC/USDT','BTC..USDT','BTC-USDT','BTC USD','NOSUCHUSDT')) {
      foreach ($fld in @('BID','ASK','LAST','HIGH','LOW','VOL','QUOTE_VOL','VWAP','SPREAD')) {
        Add-Invalid "=RTD(""crypto"",,""BINANCE"",""$bad"",""$fld"")"
      }
    }
    foreach ($i in 0..11) { Add-Invalid "=RTD(""crypto"",,""BINANCE"",""NOSUCH${i}USDT"",""BID"")" }
    foreach ($fld in @('BID','ASK','LAST','OPEN','HIGH','LOW')) { Add-Invalid "=RTD(""crypto"",,""BINANCE"",""BTCUSDT"",""NOFIELD_$fld"")" }
    foreach ($f in @(
      '=RTD("crypto",,"BINANCE_CANDLE","BTCUSDT",99,"CLOSE")',
      '=RTD("crypto",,"BINANCE_CANDLE","BTCUSDT",-1,"CLOSE")',
      '=RTD("crypto",,"BINANCE_DEPTH","BTCUSDT","BID_DEPTH",10)',
      '=RTD("crypto",,"BINANCE_DEPTH","BTCUSDT","SYMBOL",0)',
      '=RTD("crypto",,"BINANCE_FUTURES","BTCUSDT","NOPE")',
      '=RTD("crypto",,"FOO","BTCUSDT","BID")',
      '=RTD("crypto",,"BINANCE","BTCUSDT","BID",0)',
      '=RTD("crypto",,"BINANCE_HISTORY","BTCUSDT","PRICE",2)',
      '=RTD("crypto",,"BINANCE_HISTORY","BTCUSDT",-1)',
      '=RTD("crypto",,"COINBASE","ETH-USD","FOO")',
      '=RTD("crypto",,"COINBASE","BTC-USD","BID",1)',
      '=RTD("crypto",,"CLOCK",1)',
      '=CRYPTORTD_HISTORY("BTC/USDT",10)',
      '=CRYPTORTD_HISTORY("BTCUSDT",0)'
    )) { Add-Invalid $f }
    Add-Invalid ('=RTD("crypto",,"BINANCE","BTCUSDT","' + ('F' * 80) + '")')
    foreach ($bad in @('BTCUSDT','BTC_USD','BTC/USD')) {
      foreach ($fld in @('BID','FOO','TIME')) { Add-Invalid "=RTD(""crypto"",,""COINBASE"",""$bad"",""$fld"")" }
    }
    foreach ($fld in @('BID','ASK','LAST')) { Add-Invalid "=RTD(""crypto"",,""BINANCE_FUTURES"",""NOSUCHFUT"",""$fld"")" }

    $maxTotal = 120
    if (($valid.Count + $invalid.Count) -gt $maxTotal) {
      $keepInvalid = [Math]::Max(1, $maxTotal - $valid.Count)
      if ($invalid.Count -gt $keepInvalid) { $invalid.RemoveRange($keepInvalid, $invalid.Count - $keepInvalid) }
    }
    $formulas = New-Object 'System.Collections.Generic.List[string]'
    $formulas.AddRange($valid)
    $formulas.AddRange($invalid)
    $validCount = $valid.Count
    $invalidCount = $invalid.Count
    $script:formulaBlockRejects = @()
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Set-FormulaBlock $ws 'A1' $formulas.ToArray()
    while ($sw.ElapsedMilliseconds -lt 25000) {
      Start-Sleep -Milliseconds 250
      $valsPoll = Get-ColumnValues $ws $formulas.Count
      $pendingPoll = 0
      foreach ($v in $valsPoll) {
        if ($null -eq $v -or ($v -is [string] -and ($v.Trim() -eq '' -or $v -eq '<?>'))) { $pendingPoll++ }
      }
      if ($pendingPoll -eq 0) { break }
    }
    $vals = Get-ColumnValues $ws $formulas.Count
    $sw.Stop()
    $rejectSet = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($r in @($script:formulaBlockRejects)) { if ($r) { [void]$rejectSet.Add([string]$r) } }
    $validOk = 0; $validBad = 0; $validEmpty = 0; $validPending = 0
    for ($i = 0; $i -lt $validCount; $i++) {
      $v = $vals[$i]
      if ($null -eq $v -or ($v -is [string] -and $v.Trim() -eq '')) { $validEmpty++; continue }
      if ($v -is [string] -and $v -eq '<?>') { $validPending++; continue }
      if (($v -is [string] -and $v.StartsWith('ERROR')) -or ($v -is [int] -and $v -lt 0 -and $v -gt -2147483648)) { $validBad++; continue }
      $validOk++
    }
    $errors = 0; $invalidEmpty = 0; $pending = 0; $wrong = 0; $long = 0; $multiline = 0; $rejects = 0
    for ($j = 0; $j -lt $invalidCount; $j++) {
      $idx = $validCount + $j
      $f = $invalid[$j]
      $v = $vals[$idx]
      $isEmpty = ($null -eq $v -or ($v -is [string] -and $v.Trim() -eq ''))
      if ($rejectSet.Contains($f) -and $isEmpty) { $rejects++; continue }
      if ($isEmpty) { $invalidEmpty++; continue }
      if ($v -is [string] -and $v -eq '<?>') { $pending++; continue }
      if ($v -is [string] -and $v.StartsWith('ERROR')) {
        $errors++
        if ($v.Length -gt 160) { $long++ }
        if ($v.Contains("`n") -or $v.Contains("`r")) { $multiline++ }
        continue
      }
      if ($v -is [int] -and $v -lt 0 -and $v -gt -2147483648) { $errors++; continue }
      $wrong++
    }
    $stats = Get-LogStats $env.LogFile
    Add-Check 'adversarial' 'valid cells resolve values; invalid cells resolve short ERROR (no pending)' (
      $validCount -ge 1 -and $invalidCount -ge 1 -and
      $validOk -eq $validCount -and $validBad -eq 0 -and $validEmpty -eq 0 -and $validPending -eq 0 -and
      ($errors + $rejects) -eq $invalidCount -and $pending -eq 0 -and $invalidEmpty -eq 0 -and
      $wrong -eq 0 -and $long -eq 0 -and $multiline -eq 0
    ) ("total=$($formulas.Count) valid=$validOk/$validCount invalidError=$errors excelRejected=$rejects invalidTotal=$invalidCount pending=$pending empty=$invalidEmpty wrong=$wrong ms=$($sw.ElapsedMilliseconds) rejected=$($script:formulaBlockRejects -join '|')")
    Add-Check 'adversarial' 'invalid-cell log storm throttled; no ERROR as First value' ($stats.Warn -le 35 -and $stats.FirstValueError -eq 0) ("warn=$($stats.Warn) lines=$($stats.Lines) firstError=$($stats.FirstValueError)")
    $res.cells = $formulas.Count; $res.valid = $validCount; $res.invalid = $invalidCount; $res.errors = $errors; $res.rejected = $rejects; $res.warn = $stats.Warn; $res.lines = $stats.Lines; $res.firstValueError = $stats.FirstValueError
    Release-Com $ws; $ws = $null; [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    $res.close = Close-OwnExcel $ctx; $ctx = $null
  } finally { if ($ctx) { Close-OwnExcel $ctx | Out-Null } }
  return $res
}

function Run-UdfScenario {
  $res = [ordered]@{ checks = @() }
  $ctx = $null; $ws = $null; $ws2 = $null; $ws3 = $null; $ws4 = $null; $wsCd = $null
  try {
    # Core UDF scenario uses an ample 60 s cooldown so rebuild assertions do
    # not depend on machine speed; the configured cooldown expiry is checked in
    # a small dedicated workbook below.
    $env = New-ScenarioEnv 'udf' 60 'Info' @{ HistoryUdf = 'Debug'; BinanceNet = 'Warn' }
    $ctx = Start-OwnExcel $env
    $ws = Initialize-Sheet $ctx 'UDF'
    Set-Formula2 $ws 'A1' '=CRYPTORTD_HISTORY("BTCUSDT",100)'
    $spillOk = $false
    for ($i = 0; $i -lt 40; $i++) {
      Start-Sleep -Milliseconds 250
      if ((Get-Cell $ws 'A1') -eq 'SYMBOL' -and (Get-Cell $ws 'A2') -eq 'BTCUSDT') { $spillOk = $true; break }
    }
    Add-Check 'udf' 'spill 100 trades header+rows' $spillOk ("A1=$(Get-Cell $ws 'A1') A2=$(Get-Cell $ws 'A2')")

    $ws2 = Add-Worksheet $ctx 'F9'
    Invoke-ComRetry { $ws2.Range('A5').Value2 = 'BTCUSDT' } | Out-Null
    Set-Formula2 $ws2 'D5' '=CRYPTORTD_HISTORY(A5,5)'
    for ($i = 0; $i -lt 40; $i++) { Start-Sleep -Milliseconds 200; if ((Get-Cell $ws2 'D5') -eq 'SYMBOL') { break } }
    $beforeCalc = Get-FetchCount $env.LogFile 'BTCUSDT' 5
    Start-Sleep -Milliseconds 1800
    $ctx.Excel.Calculate()
    Start-Sleep -Milliseconds 300
    $afterCalc = Get-FetchCount $env.LogFile 'BTCUSDT' 5
    $ctx.Excel.CalculateFull()
    $afterFull = Wait-FetchAtLeast $env.LogFile 'BTCUSDT' 5 ($afterCalc + 1) 6000
    Start-Sleep -Milliseconds 1800
    $ctx.Excel.CalculateFullRebuild()
    $afterRebuild = Wait-FetchAtLeast $env.LogFile 'BTCUSDT' 5 ($afterFull + 1) 6000
    Invoke-ComRetry { $ws2.Range('A5').Value2 = 'ETHUSDT' } | Out-Null
    $ctx.Excel.Calculate()
    $afterArg = Wait-FetchAtLeast $env.LogFile 'ETHUSDT' 5 1 6000
    Add-Check 'udf' 'nonvolatile: Calculate/Application.Calculate does not refresh clean cell' ($afterCalc -eq $beforeCalc) ("before=$beforeCalc afterCalc=$afterCalc")
    Add-Check 'udf' 'nonvolatile: CalculateFull refreshes' ($afterFull -ge $afterCalc + 1) ("afterCalc=$afterCalc afterFull=$afterFull")
    Add-Check 'udf' 'nonvolatile: CalculateFullRebuild refreshes' ($afterRebuild -ge $afterFull + 1) ("afterFull=$afterFull afterRebuild=$afterRebuild")
    Add-Check 'udf' 'nonvolatile: precedent change + Calculate refreshes' ($afterArg -ge 1) ("fetchEth=$afterArg")

    $ws3 = Add-Worksheet $ctx 'Cooldown'
    Set-Formula2 $ws3 'A1' '=CRYPTORTD_HISTORY_VOLATILE("SOLUSDT",5)'
    for ($i = 0; $i -lt 40; $i++) { Start-Sleep -Milliseconds 200; if ((Get-Cell $ws3 'A1') -eq 'SYMBOL') { break } }
    $beforeVol = Get-FetchCount $env.LogFile 'SOLUSDT' 5
    $ctx.Excel.CalculateFullRebuild()
    $afterVol = Get-FetchCount $env.LogFile 'SOLUSDT' 5
    Add-Check 'udf' 'volatile: rebuild inside 60s cooldown does not refetch' (($afterVol - $beforeVol) -eq 0) ("delta=$($afterVol-$beforeVol)")
    $statsCore = Get-LogStats $env.LogFile
    Add-Check 'udf' 'core UDF log has no WARN/ERROR (config level valid)' ($statsCore.Warn -eq 0 -and $statsCore.Error -eq 0) ("warn=$($statsCore.Warn) error=$($statsCore.Error) lines=$($statsCore.Lines)")
    $res.coreLog = $statsCore
    Release-Com $ws; Release-Com $ws2; Release-Com $ws3
    $ws = $null; $ws2 = $null; $ws3 = $null
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    $res.coreClose = Close-OwnExcel $ctx; $ctx = $null

    # Configured cooldown expiry check in a minimal single-cell workbook.
    $envCd = New-ScenarioEnv 'udf-cooldown' $HistoryRefreshSec 'Info' @{ HistoryUdf = 'Debug'; BinanceNet = 'Warn' }
    $ctx = Start-OwnExcel $envCd
    $wsCd = Initialize-Sheet $ctx 'Cooldown'
    Set-Formula2 $wsCd 'A1' '=CRYPTORTD_HISTORY_VOLATILE("SOLUSDT",5)'
    for ($i = 0; $i -lt 50; $i++) { Start-Sleep -Milliseconds 200; if ((Get-Cell $wsCd 'A1') -eq 'SYMBOL') { break } }
    $beforeCd = Get-FetchCount $envCd.LogFile 'SOLUSDT' 5
    Start-Sleep -Milliseconds (($HistoryRefreshSec * 1000) + 800)
    $ctx.Excel.CalculateFullRebuild()
    $afterCd = Wait-FetchAtLeast $envCd.LogFile 'SOLUSDT' 5 ($beforeCd + 1) 6000
    $statsCd = Get-LogStats $envCd.LogFile
    Add-Check 'udf' 'volatile after configured cooldown refetches' (($afterCd - $beforeCd) -ge 1 -and $statsCd.Warn -eq 0 -and $statsCd.Error -eq 0) ("cooldown=$HistoryRefreshSec before=$beforeCd after=$afterCd warn=$($statsCd.Warn) error=$($statsCd.Error)")
    $res.cooldownLog = $statsCd
    Release-Com $wsCd; $wsCd = $null; [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    $res.cooldownClose = Close-OwnExcel $ctx; $ctx = $null

    # 30 distinct keys: use a long cooldown (60 s) so the single-flight/no-cascade
    # assertion cannot depend on machine speed / network timing. The cooldown
    # itself is verified above with the configured value.
    $keysCooldown = [Math]::Max([int]$HistoryRefreshSec, 60)
    $envKeys = New-ScenarioEnv 'udf-keys' $keysCooldown 'Info' @{ HistoryUdf = 'Debug'; BinanceNet = 'Warn' }
    $ctx = Start-OwnExcel $envKeys
    $ws4 = Initialize-Sheet $ctx 'Keys30'
    $syms = @('BTCUSDT','ETHUSDT','BNBUSDT','SOLUSDT','XRPUSDT','ADAUSDT')
    $keyFormulas = @()
    foreach ($s in $syms) { foreach ($lim in 1..5) { $keyFormulas += "=CRYPTORTD_HISTORY_VOLATILE(""$s"",$lim)" } }
    $sw30 = [Diagnostics.Stopwatch]::StartNew()
    for ($i = 0; $i -lt $keyFormulas.Count; $i++) {
      Set-Formula2 $ws4 ("A" + (1 + ($i * 7))) $keyFormulas[$i]
    }
    $sw30.Stop()
    $ctx.Excel.CalculateFullRebuild()
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while ([DateTime]::UtcNow -lt $deadline) {
      $totalNow = 0
      foreach ($s in $syms) { foreach ($lim in 1..5) { $totalNow += Get-FetchCount $envKeys.LogFile $s $lim } }
      if ($totalNow -ge $keyFormulas.Count) { break }
      Start-Sleep -Milliseconds 250
    }
    $sumDelta = 0; $maxDelta = 0; $keysFetched = 0
    foreach ($s in $syms) { foreach ($lim in 1..5) {
      $d = Get-FetchCount $envKeys.LogFile $s $lim
      $sumDelta += $d
      if ($d -gt $maxDelta) { $maxDelta = $d }
      if ($d -ge 1) { $keysFetched++ }
    } }
    Add-Check 'udf' '30 keys single-flight (each key <=1 fetch; no rebuild cascade)' (
      $maxDelta -le 1 -and $keysFetched -ge 29 -and $sumDelta -eq $keysFetched) (
      "fetchedKeys=$keysFetched totalNew=$sumDelta maxPerKey=$maxDelta assignMs=$($sw30.ElapsedMilliseconds) cooldown=$keysCooldown")
    $metrics = Measure-IdleCpu $ctx.Pid 2
    $statsKeys = Get-LogStats $envKeys.LogFile
    Add-Check 'udf' 'keys30 UDF log has no WARN/ERROR (config level valid)' ($statsKeys.Warn -eq 0 -and $statsKeys.Error -eq 0) ("warn=$($statsKeys.Warn) error=$($statsKeys.Error) lines=$($statsKeys.Lines)")
    $res.metrics = $metrics; $res.keys30Ms = $sw30.ElapsedMilliseconds; $res.keys30Fetches = $sumDelta; $res.keys30MaxPerKey = $maxDelta
    $res.keysLog = $statsKeys
    Release-Com $ws4; $ws4 = $null; [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    $res.keysClose = Close-OwnExcel $ctx; $ctx = $null
  } finally {
    Release-Com $ws; Release-Com $ws2; Release-Com $ws3; Release-Com $ws4; Release-Com $wsCd
    if ($ctx) { Close-OwnExcel $ctx | Out-Null }
  }
  return $res
}

function Run-CpuScenario {
  $env = New-ScenarioEnv 'cpu' 10
  $ctx = $null; $res = [ordered]@{}
  try {
    $ctx = Start-OwnExcel $env
    $ws = Initialize-Sheet $ctx 'FuturesCPU'
    $seen = New-Object 'System.Collections.Generic.HashSet[string]'
    $list = New-Object 'System.Collections.Generic.List[string]'
    $tickerFields = @('LAST','HIGH','LOW','VOL','QUOTE_VOL','VWAP','PRICE_CHANGE','PRICE%','TRADES','FIRST_ID','LAST_ID','OPEN_TIME','CLOSE_TIME','SYMBOL','LAST_SIZE','OPEN')
    $bookFields = @('BID','ASK','BID_SIZE','ASK_SIZE','SPREAD')
    $markFields = @('MARK_PRICE','INDEX_PRICE','FUNDING_RATE','NEXT_FUNDING_TIME','SETTLE_PRICE')
    $fieldsCpu = switch ($CpuMode) {
      'ticker' { $tickerFields }
      'book' { $bookFields }
      'mark' { $markFields }
      default { $tickerFields + $bookFields + $markFields }
    }
    foreach ($sym in @('BTCUSDT','ETHUSDT','BNBUSDT','SOLUSDT','XRPUSDT','ADAUSDT')) {
      foreach ($fld in $fieldsCpu) {
        $f = "=RTD(""crypto"",,""BINANCE_FUTURES"",""$sym"",""$fld"")"
        if ($seen.Add($f)) { [void]$list.Add($f) }
      }
    }
    $formulas = $list.ToArray()
    Set-FormulaBlock $ws 'A1' $formulas
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    while ([DateTime]::UtcNow -lt $deadline) {
      Start-Sleep -Milliseconds 250
      $vals = Get-ColumnValues $ws $formulas.Count
      $pending = @($vals | Where-Object { $null -eq $_ -or ($_ -is [string] -and ($_.Trim() -eq '' -or $_ -eq '<?>')) }).Count
      if ($pending -eq 0) { break }
    }
    Start-Sleep -Milliseconds 1500
    $logBefore = (Get-LogLines $env.LogFile).Count
    $metrics = Measure-IdleCpu $ctx.Pid $IdleCpuSeconds
    $logAfter = (Get-LogLines $env.LogFile).Count
    $stats = Get-LogStats $env.LogFile
    Add-Check 'cpu' ("futures idle CPU measured ($CpuMode); no tick log growth") ($stats.Error -eq 0 -and $logAfter -eq $logBefore) ("cpu=$($metrics.CpuPct)% cells=$($formulas.Count) priv=$($metrics.PrivateMB)MB threads=$($metrics.Threads) logDelta=$($logAfter-$logBefore) warn=$($stats.Warn) error=$($stats.Error)")
    $res.cells = $formulas.Count; $res.metrics = $metrics; $res.log = $stats
    Release-Com $ws; $ws = $null; [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    $res.close = Close-OwnExcel $ctx; $ctx = $null
  } finally { if ($ctx) { Close-OwnExcel $ctx | Out-Null } }
  return $res
}

function Run-SampleScenario {
  $env = New-ScenarioEnv 'sample' 10
  $ctx = $null; $ws = $null; $wsU = $null; $wsC = $null; $wsF = $null; $res = [ordered]@{}
  $sample = Join-Path $repoRoot 'samples\CryptoRtd-Sample.xlsx'
  try {
    $ctx = Start-OwnExcel $env
    $ctx.Workbook = Invoke-ComRetry { $ctx.Excel.Workbooks.Open($sample) }
    $names = @(Get-WorksheetNames $ctx)
    $ws = Get-WorksheetByName $ctx 'Binance RTD'
    $wsU = Get-WorksheetByName $ctx 'Historico UDF'
    $wsC = Get-WorksheetByName $ctx 'Coinbase RTD'
    $wsF = Get-WorksheetByName $ctx 'Binance Futures RTD'
    $b7 = $null; $u = $null; $j10 = $null
    $pct = $null; $pctText = ''; $clockVal = $null; $clockText = ''
    $cbTime = $null; $cbText = ''; $futTime = $null; $futText = ''
    $udfC = $null; $udfCText = ''; $udfF = $null; $udfFText = ''
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    $asyncReady = $false
    while ([DateTime]::UtcNow -lt $deadline) {
      Start-Sleep -Milliseconds 300
      $b7 = Get-Cell $ws 'B7'
      $u = Get-Cell $wsU 'B10'
      $j10 = Get-Cell $wsU 'J10'
      $pct = Get-Cell $ws 'B20'
      $pctText = [string](Get-CellText $ws 'B20')
      $clockVal = Get-Cell $ws 'B29'
      $clockText = [string](Get-CellText $ws 'B29')
      $cbTime = Get-Cell $wsC 'B20'
      $cbText = [string](Get-CellText $wsC 'B20')
      $futTime = Get-Cell $wsF 'B11'
      $futText = [string](Get-CellText $wsF 'B11')
      $udfC = Get-Cell $wsU 'C11'
      $udfCText = [string](Get-CellText $wsU 'C11')
      $udfF = Get-Cell $wsU 'F11'
      $udfFText = [string](Get-CellText $wsU 'F11')
      $bOk = (Test-NumericCellValue $b7) -and ([double]$b7 -gt 100) -and -not (Test-CellErrorValue $b7)
      $uOk = $u -eq 'SYMBOL' -and $j10 -eq 'SYMBOL'
      $pctOk = (Test-NumericCellValue $pct) -and -not (Test-CellErrorValue $pct) -and ($pctText -match '%')
      $clockOk = (Test-NumericCellValue $clockVal) -and -not (Test-CellErrorValue $clockVal) -and ($clockText -match '[/:]')
      $cbOk = (Test-NumericCellValue $cbTime) -and -not (Test-CellErrorValue $cbTime) -and ($cbText -match '[/:]')
      $futOk = (Test-NumericCellValue $futTime) -and -not (Test-CellErrorValue $futTime) -and ($futText -match '[/:]')
      $udfCOk = ($null -ne $udfC) -and -not (Test-CellErrorValue $udfC) -and -not [string]::IsNullOrWhiteSpace($udfCText) -and $udfCText -notmatch '###'
      $udfFOk = (Test-NumericCellValue $udfF) -and -not (Test-CellErrorValue $udfF) -and ($udfFText -match '[/:]') -and $udfFText -notmatch '###'
      if ($bOk -and $uOk -and $pctOk -and $clockOk -and $cbOk -and $futOk -and $udfCOk -and $udfFOk) { $asyncReady = $true; break }
    }
    $sw.Stop()
    Add-Check 'sample' '4 real sheets + sample values (dynamic UDF spill)' (
      $names.Count -eq 4 -and ($names -join '|') -eq 'Binance RTD|Coinbase RTD|Binance Futures RTD|Historico UDF' -and
      (Test-NumericCellValue $b7) -and ([double]$b7 -gt 100) -and $u -eq 'SYMBOL' -and $j10 -eq 'SYMBOL'
    ) ("sheets=$($names -join ',') B7=$b7 UDF=$u UDFJ=$j10 ms=$($sw.ElapsedMilliseconds)")
    Add-Check 'sample' 'async RTD/Coinbase/Futures/UDF fields populated before visual checks' $asyncReady (
      "ms=$($sw.ElapsedMilliseconds) B20=$pct/$pctText B29=$clockVal/$clockText CoinbaseB20=$cbTime/$cbText FuturesB11=$futTime/$futText UDFC=$udfC/$udfCText UDFF=$udfF/$udfFText")

    $c7 = Get-Cell $ws 'C7'
    $a5 = Get-Cell $ws 'A5'
    $fmtPct = Get-CellFormat $ws 'B20'
    $textPct = Get-CellText $ws 'B20'
    $textClock = Get-CellText $ws 'B29'
    $textCbTime = Get-CellText $wsC 'B20'
    $textFutTime = Get-CellText $wsF 'B11'
    $fmtUdfC = Get-CellFormat $wsU 'C11'
    $fmtUdfF = Get-CellFormat $wsU 'F11'
    $textUdfC = Get-CellText $wsU 'C11'
    $textUdfF = Get-CellText $wsU 'F11'
    $widthC = Get-ColumnWidth $wsU 'C'
    $widthF = Get-ColumnWidth $wsU 'F'
    $widthK = Get-ColumnWidth $wsU 'K'
    $visualOk = ($c7 -is [string] -and $c7.StartsWith('=RTD("crypto"')) -and
      ($a5 -is [string] -and $a5 -match 'Modo de Exibi' -and $a5 -match 'Habilitar Edi') -and
      ($fmtPct -match '%') -and ($textPct -match '%') -and
      ($textClock -match '[/:]') -and ($textCbTime -match '[/:]') -and ($textFutTime -match '[/:]') -and
      ($fmtUdfC -eq '0' -or $fmtUdfC -eq 'General') -and ($fmtUdfF -match '[dmyah]') -and
      ($textUdfC -notmatch 'E\+' -and $textUdfC -notmatch '###') -and
      ($textUdfF -match '[/:]' -and $textUdfF -notmatch '###') -and
      ($widthC -ge 12 -and $widthF -ge 18 -and $widthK -ge 12)
    Add-Check 'sample' 'visual formats/literal formula text/protected-view note/readable widths' $visualOk (
      "C7=$c7 A5ok=$($a5 -match 'Habilitar Edi') fmtPct=$fmtPct textPct=$textPct clock=$textClock cbTime=$textCbTime futTime=$textFutTime udfC=$textUdfC/$fmtUdfC udfF=$textUdfF/$fmtUdfF widths=$widthC/$widthF/$widthK")

    # Dynamic array spill: change limit 1/5/10/20 and verify both tables resize exactly.
    $limitsOk = $true; $limitDetail = ''
    foreach ($lim in @(1, 5, 10, 20)) {
      Invoke-ComRetry { $wsU.Range('B7').Value2 = $lim } | Out-Null
      Invoke-ComRetry { $ctx.Excel.CalculateFullRebuild() } | Out-Null
      $deadline = [DateTime]::UtcNow.AddSeconds(12)
      $limitOk = $false; $lastDetail = ''
      while ([DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 250
        $b10 = Get-Cell $wsU 'B10'
        $bLast = Get-Cell $wsU ("B" + (10 + $lim))
        $bNext = Get-Cell $wsU ("B" + (11 + $lim))
        $j10v = Get-Cell $wsU 'J10'
        $jLast = Get-Cell $wsU ("J" + (10 + $lim))
        $jNext = Get-Cell $wsU ("J" + (11 + $lim))
        $lastDetail = "B10=$b10 BLast=$bLast BNext=$bNext J10=$j10v JLast=$jLast JNext=$jNext"
        if ($b10 -eq 'SYMBOL' -and $bLast -eq 'BTCUSDT' -and [string]::IsNullOrEmpty([string]$bNext) -and
            $j10v -eq 'SYMBOL' -and $jLast -eq 'BTCUSDT' -and [string]::IsNullOrEmpty([string]$jNext)) {
          $limitOk = $true; break
        }
      }
      $valsB = Get-RangeValues $wsU ("B10:H" + (10 + $lim))
      $valsJ = Get-RangeValues $wsU ("J10:P" + (10 + $lim))
      $errB = @($valsB | Where-Object { ($_ -is [int] -and $_ -lt -2147483648) -or ($_ -is [string] -and ($_.StartsWith('ERROR') -or $_ -eq '<?>' -or $_ -eq '<!>' -or $_.StartsWith('#'))) }).Count
      $errJ = @($valsJ | Where-Object { ($_ -is [int] -and $_ -lt -2147483648) -or ($_ -is [string] -and ($_.StartsWith('ERROR') -or $_ -eq '<?>' -or $_ -eq '<!>' -or $_.StartsWith('#'))) }).Count
      $shapeOk = ($valsB.Count -eq ((1 + $lim) * 7)) -and ($valsJ.Count -eq ((1 + $lim) * 7))
      if (-not $limitOk -or $errB -ne 0 -or $errJ -ne 0 -or -not $shapeOk) {
        $limitsOk = $false
        $limitDetail += "lim=$lim ok=$limitOk errB=$errB errJ=$errJ countB=$($valsB.Count) countJ=$($valsJ.Count) [$lastDetail]; "
      }
    }
    Add-Check 'sample' 'dynamic UDF spill resizes exactly for limits 1/5/10/20 without errors' $limitsOk $limitDetail

    $stats = Get-LogStats $env.LogFile
    Add-Check 'sample' 'sample log clean' ($stats.Error -eq 0) ("warn=$($stats.Warn) error=$($stats.Error) lines=$($stats.Lines)")
    $res.sheets = $names; $res.b7 = $b7; $res.log = $stats
    Release-Com $ws; Release-Com $wsU; Release-Com $wsC; Release-Com $wsF
    $ws = $null; $wsU = $null; $wsC = $null; $wsF = $null
    [GC]::Collect(); [GC]::WaitForPendingFinalizers(); [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    $res.close = Close-OwnExcel $ctx; $ctx = $null
    Add-Check 'sample' 'close clean without Killed (all worksheet RCWs released)' (
      -not $res.close.Killed -and $res.close.CloseMs -lt 8000
    ) ("closeMs=$($res.close.CloseMs) killed=$($res.close.Killed) phases=$($res.close.Phases | ConvertTo-Json -Compress)")
  } finally {
    Release-Com $ws; Release-Com $wsU; Release-Com $wsC; Release-Com $wsF
    if ($ctx) { Close-OwnExcel $ctx | Out-Null }
  }
  return $res
}

function Run-MultiScenario {
  $env = New-ScenarioEnv 'multi' 10
  $ctxA = $null; $ctxB = $null; $res = [ordered]@{}
  try {
    $ctxA = Start-OwnExcel $env
    $ctxB = Start-OwnExcel $env
    $wsA = Initialize-Sheet $ctxA 'A'
    Set-Formula2 $wsA 'A1' '=RTD("crypto",,"CLOCK")'
    Set-Formula2 $wsA 'A2' '=RTD("crypto",,"BINANCE","BTCUSDT","BID")'
    $wsB = Initialize-Sheet $ctxB 'B'
    Set-Formula2 $wsB 'A1' '=RTD("crypto",,"CLOCK")'
    Set-Formula2 $wsB 'A2' '=RTD("crypto",,"BINANCE","ETHUSDT","BID")'
    $bBefore = $null; $aBefore = $null
    for ($i = 0; $i -lt 40; $i++) {
      Start-Sleep -Milliseconds 250
      $bBefore = Get-Cell $wsB 'A2'
      $aBefore = Get-Cell $wsA 'A2'
      if ($bBefore -is [double] -and $aBefore -is [double]) { break }
    }
    Release-Com $wsA; $wsA = $null; [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    $closeA = Close-OwnExcel $ctxA; $ctxA = $null
    Start-Sleep -Milliseconds 2000
    $bAfter = Get-Cell $wsB 'A2'
    $stats = Get-LogStats $env.LogFile
    $lines = Get-LogLines $env.LogFile
    $pidsInLog = @($lines | ForEach-Object { if ($_ -match 'pid=(\d+)') { $Matches[1] } } | Sort-Object -Unique).Count
    Add-Check 'multi' '2 Excel share log, close A does not break B' ($aBefore -is [double] -and $bBefore -is [double] -and $bAfter -is [double] -and $stats.Error -eq 0 -and $pidsInLog -ge 2) ("A=$aBefore B=$bBefore->$bAfter pids=$pidsInLog warn=$($stats.Warn) error=$($stats.Error)")
    $res.closeA = $closeA; $res.log = $stats
    Release-Com $wsB; $wsB = $null; [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    $res.closeB = Close-OwnExcel $ctxB; $ctxB = $null
  } finally {
    if ($ctxA) { Close-OwnExcel $ctxA | Out-Null }
    if ($ctxB) { Close-OwnExcel $ctxB | Out-Null }
  }
  return $res
}

function Run-IlliquidScenario {
  $env = New-ScenarioEnv 'illiquid' 10
  $ctx = $null; $ws = $null; $res = [ordered]@{}
  try {
    $ctx = Start-OwnExcel $env
    $ws = Initialize-Sheet $ctx 'Illiquid'
    Set-Formula2 $ws 'A1' '=RTD("crypto",,"BINANCE","SEUR","BID")'
    Set-Formula2 $ws 'A2' '=RTD("crypto",,"BINANCE_FUTURES_COIN_TRADE","XRPUSD_270326","TRADE_ID")'
    Set-Formula2 $ws 'A3' '=RTD("crypto",,"BINANCE","NOSUCH11USDT","BID")'
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $seur = $null; $xrp = $null; $nosuch = $null; $nosuchErrorSeen = $false
    while ($sw.ElapsedMilliseconds -lt 20000) {
      Start-Sleep -Milliseconds 500
      $seur = Get-Cell $ws 'A1'; $xrp = Get-Cell $ws 'A2'; $nosuch = Get-Cell $ws 'A3'
      if ($nosuch -is [string] -and $nosuch.StartsWith('ERROR')) { $nosuchErrorSeen = $true }
      if ($sw.ElapsedMilliseconds -ge 10500 -and $nosuchErrorSeen) { break }
    }
    while ($sw.ElapsedMilliseconds -lt 10500) {
      Start-Sleep -Milliseconds 250
      $seur = Get-Cell $ws 'A1'; $xrp = Get-Cell $ws 'A2'; $nosuch = Get-Cell $ws 'A3'
      if ($nosuch -is [string] -and $nosuch.StartsWith('ERROR')) { $nosuchErrorSeen = $true }
    }
    $seur = Get-Cell $ws 'A1'; $xrp = Get-Cell $ws 'A2'; $nosuch = Get-Cell $ws 'A3'
    $seurOk = ($seur -eq '<?>') -or ($seur -is [double] -or $seur -is [decimal] -or $seur -is [int])
    $xrpOk = ($xrp -eq '<?>') -or ($xrp -is [double] -or $xrp -is [decimal] -or $xrp -is [int])
    $nosuchOk = ($nosuch -is [string] -and $nosuch.StartsWith('ERROR: subscribe failed'))
    $lines = Get-LogLines $env.LogFile
    $falseWatchdog = @($lines | Where-Object { $_ -match 'produced no data|stream produced no data' }).Count
    $stats = Get-LogStats $env.LogFile
    Add-Check 'illiquid' 'SEUR and XRPUSD_270326 silent/valid streams have no false ERROR (pending or value)' ($seurOk -and $xrpOk) ("SEUR=$seur XRP=$xrp ms=$($sw.ElapsedMilliseconds)")
    Add-Check 'illiquid' 'NOSUCH11USDT still returns short ERROR' $nosuchOk ("nosuch=$nosuch")
    Add-Check 'illiquid' 'no false first-value watchdog warning/error in log' ($falseWatchdog -eq 0 -and $stats.Error -eq 0) ("watchdogWarn=$falseWatchdog error=$($stats.Error) warn=$($stats.Warn) lines=$($stats.Lines)")
    $res.seur = $seur; $res.xrp = $xrp; $res.nosuch = $nosuch; $res.log = $stats
    Release-Com $ws; $ws = $null; [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    $res.close = Close-OwnExcel $ctx; $ctx = $null
  } finally {
    Release-Com $ws
    if ($ctx) { Close-OwnExcel $ctx | Out-Null }
  }
  return $res
}

function Test-CellErrorValue($v) {
  if ($null -eq $v) { return $false }
  if ($v -is [int] -and $v -lt 0 -and $v -gt -2147483648) { return $true }
  if ($v -is [string] -and ($v -match '^(ERROR|#(N/A|VALUE|REF|NAME|NUM|DIV|SPILL|NULL))' -or $v -eq '<?>' -or $v -eq '<!>')) { return $true }
  return $false
}

function Test-NumericCellValue($v) {
  if ($null -eq $v) { return $false }
  if ($v -is [double] -or $v -is [decimal] -or $v -is [datetime]) { return $true }
  if ($v -is [int]) { return ($v -ge 0) }
  if ($v -is [long]) { return ($v -ge 0) }
  return $false
}

function Wait-NumericCell($ws, [string]$addr, [int]$timeoutMs = 10000) {
  $deadline = [DateTime]::UtcNow.AddMilliseconds($timeoutMs)
  $v = $null
  while ([DateTime]::UtcNow -lt $deadline) {
    Start-Sleep -Milliseconds 200
    $v = Get-Cell $ws $addr
    if ($v -is [double] -or $v -is [decimal]) { return $v }
    if ($v -is [int] -and $v -gt -2147483648) { return $v }
  }
  return $null
}

function Run-OpsScenario {
  $env = New-ScenarioEnv 'ops' 10
  $ctx = $null; $ws = $null; $ws2 = $null; $res = [ordered]@{}
  try {
    $ctx = Start-OwnExcel $env
    $ws = Initialize-Sheet $ctx 'Ops'
    Set-Formula2 $ws 'A2' '=RTD("crypto",,"BINANCE","BTCUSDT","BID")'
    Set-Formula2 $ws 'A3' '=RTD("crypto",,"BINANCE","BTCUSDT","ASK")'
    Set-Formula2 $ws 'A4' '=RTD("crypto",,"BINANCE","ETHUSDT","BID")'
    Set-Formula2 $ws 'A5' '=RTD("crypto",,"COINBASE","BTC-USD","BID")'
    $a2 = Wait-NumericCell $ws 'A2'; $a3 = Wait-NumericCell $ws 'A3'
    $a4 = Wait-NumericCell $ws 'A4'; $a5 = Wait-NumericCell $ws 'A5'
    Add-Check 'ops' 'initial spot/futures/coinbase cells numeric' (
      $null -ne $a2 -and $null -ne $a3 -and $null -ne $a4 -and $null -ne $a5
    ) ("A2=$a2 A3=$a3 A4=$a4 A5=$a5")

    # Copy identical formula to B2; clearing A2 must keep B2 alive; clear both and restore A2.
    Invoke-ComRetry { $ws.Range('B2').Formula = $ws.Range('A2').Formula } | Out-Null
    $b2 = Wait-NumericCell $ws 'B2'
    Invoke-ComRetry { $ws.Range('A2').ClearContents() } | Out-Null
    Start-Sleep -Milliseconds 1200
    $b2Still = Get-Cell $ws 'B2'
    Invoke-ComRetry { $ws.Range('B2').ClearContents() } | Out-Null
    Invoke-ComRetry { $ws.Range('A3').ClearContents() } | Out-Null
    Start-Sleep -Milliseconds 800
    Set-Formula2 $ws 'A2' '=RTD("crypto",,"BINANCE","BTCUSDT","BID")'
    $a2Restored = Wait-NumericCell $ws 'A2'
    Add-Check 'ops' 'copy formula/partial clear keeps value; full clear + readd recovers' (
      $null -ne $b2 -and ($b2Still -is [double] -or $b2Still -is [decimal]) -and $null -ne $a2Restored
    ) ("B2=$b2 B2AfterClearA2=$b2Still A2Restored=$a2Restored")

    # Cut/move ETH formula A4 -> C4.
    Invoke-ComRetry { $ws.Range('A4').Cut($ws.Range('C4')) } | Out-Null
    $c4 = Wait-NumericCell $ws 'C4'
    $a4After = Get-Cell $ws 'A4'
    Add-Check 'ops' 'cut/move formula updates moved cell' (
      $null -ne $c4 -and ($null -eq $a4After -or [string]::IsNullOrEmpty([string]$a4After))
    ) ("C4=$c4 A4=[$a4After]")

    # Clear Coinbase A5 then Undo restores formula/value.
    Invoke-ComRetry { $ws.Range('A5').ClearContents() } | Out-Null
    Start-Sleep -Milliseconds 500
    try { Invoke-ComRetry { $ctx.Excel.Undo() } | Out-Null } catch {}
    $a5Undo = Wait-NumericCell $ws 'A5' 8000
    Add-Check 'ops' 'clear + Undo restores Coinbase formula value' ($null -ne $a5Undo) ("A5Undo=$a5Undo")

    # In-place symbol edit + second worksheet formula.
    Set-Formula2 $ws 'A2' '=RTD("crypto",,"BINANCE","SOLUSDT","BID")'
    $sol = Wait-NumericCell $ws 'A2'
    $ws2 = Add-Worksheet $ctx 'Ops2'
    Set-Formula2 $ws2 'A2' '=RTD("crypto",,"BINANCE","BTCUSDT","BID")'
    $ws2b = Wait-NumericCell $ws2 'A2'
    $stats = Get-LogStats $env.LogFile
    Add-Check 'ops' 'formula edit + second worksheet update; log has no ERROR' (
      $null -ne $sol -and $null -ne $ws2b -and $stats.Error -eq 0
    ) ("SOL=$sol ws2=$ws2b warn=$($stats.Warn) error=$($stats.Error) lines=$($stats.Lines)")
    $res.log = $stats
    Release-Com $ws2; Release-Com $ws
    $ws2 = $null; $ws = $null; [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    $res.close = Close-OwnExcel $ctx; $ctx = $null
  } finally {
    Release-Com $ws; Release-Com $ws2
    if ($ctx) { Close-OwnExcel $ctx | Out-Null }
  }
  return $res
}

$scenarios = if ($Scenario -eq 'all') { @('lazy','adversarial','fanout','udf','cpu','sample','multi','illiquid','ops') } else { @($Scenario) }
try {
  foreach ($s in $scenarios) {
    Write-Host "=== Excel COM scenario: $s ==="
    $r = switch ($s) {
      'lazy' { Run-LazyScenario }
      'adversarial' { Run-AdversarialScenario }
      'fanout' { Run-FanoutScenario }
      'udf' { Run-UdfScenario }
      'cpu' { Run-CpuScenario }
      'sample' { Run-SampleScenario }
      'multi' { Run-MultiScenario }
      'illiquid' { Run-IlliquidScenario }
      'ops' { Run-OpsScenario }
      default { throw "unknown scenario: $s" }
    }
    $allResults.scenarios[$s] = $r
  }
} catch {
  Add-Check 'harness' 'unhandled harness exception' $false ($_.Exception.Message + " line=" + $_.InvocationInfo.ScriptLineNumber)
} finally {
  Restore-ComRegistryState
  Write-HarnessRegistryState $true
  $allResults.registryState = $statePath
  $allResults.inprocRestored = @{}; foreach ($k in $inprocKeys) { $allResults.inprocRestored[$k] = Get-InprocPath $k }
}

$failed = @($allChecks | Where-Object { -not $_.pass })
$allResults.checks = $allChecks
$allResults.summary = [pscustomobject]@{ pass = ($allChecks.Count - $failed.Count); fail = $failed.Count }
$outJson = Join-Path $baseDir 'excel-com-results.json'
$allResults | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $outJson -Encoding UTF8
Write-Host ("EXCEL_COM_SUMMARY PASS={0} FAIL={1} OUT={2}" -f ($allChecks.Count - $failed.Count), $failed.Count, $outJson)
if ($failed.Count -gt 0) { exit 1 }
exit 0
