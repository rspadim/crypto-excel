param(
  [string]$SamplePath = '',
  [switch]$SkipExcel,
  [switch]$KeepTemp
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $SamplePath) { $SamplePath = Join-Path $repoRoot 'samples\CryptoRtd-Sample.xlsx' }
if (-not (Test-Path -LiteralPath $SamplePath)) { throw "Sample not found: $SamplePath" }
$SamplePath = (Resolve-Path -LiteralPath $SamplePath).Path
$sampleHashBefore = (Get-FileHash -LiteralPath $SamplePath -Algorithm SHA256).Hash
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

$script:passes = 0
$script:failures = New-Object System.Collections.Generic.List[string]
$script:skips = 0
function Check([string]$name, [bool]$cond, [string]$detail = '') {
  if ($cond) {
    $script:passes++
    Write-Host ("PASS " + $name + $(if ($detail) { " :: " + $detail } else { "" }))
  } else {
    $script:failures.Add($name + $(if ($detail) { " :: " + $detail } else { "" }))
    Write-Host ("FAIL " + $name + $(if ($detail) { " :: " + $detail } else { "" }))
  }
}
function Skip([string]$name, [string]$reason) {
  $script:skips++
  Write-Host ("SKIP " + $name + $(if ($reason) { " :: " + $reason } else { "" }))
}

$tmpRoot = Join-Path ([IO.Path]::GetTempPath()) ('CryptoRtdProtectedView-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $tmpRoot | Out-Null
$copy = Join-Path $tmpRoot 'CryptoRtd-Sample-MOTW.xlsx'
Copy-Item -LiteralPath $SamplePath -Destination $copy
$hashBefore = (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash
Set-Content -LiteralPath $copy -Stream 'Zone.Identifier' -Value "[ZoneTransfer]`r`nZoneId=3`r`nHostUrl=https://github.com/rspadim/crypto-excel/releases/download/v1.2.5/CryptoRtd-Sample.xlsx" -Encoding ASCII

function Show-ManualSteps {
  Write-Host 'Manual Protected View check (when COM/policy blocks automation):'
  Write-Host '  1. Copy samples\CryptoRtd-Sample.xlsx to a local NTFS folder (or download it again) so it keeps Mark-of-the-Web (Zone.Identifier).'
  Write-Host '  2. Open it in Excel; confirm the window is in Protected View (Modo de Exibicao Protegido), with no RTD values calculated.'
  Write-Host '  3. Confirm the visible guidance in A5/A4 says Habilitar Edicao and the static Formula usada column is readable.'
  Write-Host '  4. Click Habilitar Edicao; fullCalcOnLoad=1 reloads the XLL and recalculates the sample (Binance/Coinbase/Futures/UDF).'
}

try {
  # ---- Static OOXML/MOTW checks (do not require Excel) ----
  Check 'MOTW Zone.Identifier ADS created with ZoneId=3' (
    (Test-Path -LiteralPath $copy -PathType Leaf)) ""
  $streams = @(Get-Item -LiteralPath $copy -Stream * -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Stream)
  Check 'copy has Zone.Identifier alternate data stream' ($streams -contains 'Zone.Identifier') ($streams -join ', ')
  $zone = ''
  try { $zone = (Get-Content -LiteralPath $copy -Stream 'Zone.Identifier' -Raw -ErrorAction Stop) } catch { }
  Check 'Zone.Identifier marks ZoneId=3' ($zone -match 'ZoneId=3') ($zone.Trim() -replace "`r?`n", '; ')

  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $zip = [IO.Compression.ZipFile]::OpenRead($copy)
  try {
    $entries = @($zip.Entries | ForEach-Object { $_.FullName })
    function Read-ZipText([string]$entryName) {
      $e = $zip.GetEntry($entryName)
      if ($null -eq $e) { return '' }
      $sr = New-Object IO.StreamReader($e.Open(), [Text.Encoding]::UTF8)
      try { return $sr.ReadToEnd() } finally { $sr.Dispose() }
    }
    $wbXml = Read-ZipText 'xl/workbook.xml'
    $sheetNames = @('xl/worksheets/sheet1.xml', 'xl/worksheets/sheet2.xml', 'xl/worksheets/sheet3.xml', 'xl/worksheets/sheet4.xml')
    $allSheetsHaveGuidance = $true
    $cachedFormulaValues = 0
    $formulaCells = 0
    foreach ($sn in $sheetNames) {
      $xml = Read-ZipText $sn
      if ($xml -notmatch 'Habilitar Edi') { $allSheetsHaveGuidance = $false }
      $cellMatches = [regex]::Matches($xml, '(?s)<c\b[^>]*?(?:/>|>.*?</c>)')
      foreach ($cm in $cellMatches) {
        $cell = $cm.Value
        if ($cell -match '<f\b') {
          $formulaCells++
          $vm = [regex]::Match($cell, '<v>(.*?)</v>')
          if ($vm.Success -and $vm.Groups[1].Value.Length -gt 0) { $cachedFormulaValues++ }
        }
        if ($cell -match 't="e"') { $cachedFormulaValues++ }
      }
    }
    Check 'workbook fullCalcOnLoad=1' ($wbXml -match 'fullCalcOnLoad="1"') ''
    Check 'all four sheets contain visible Habilitar Edicao guidance' $allSheetsHaveGuidance ''
    Check 'formula cells have no cached values and no error cells' ($formulaCells -ge 60 -and $cachedFormulaValues -eq 0) ("formulas=" + $formulaCells + " cachedOrError=" + $cachedFormulaValues)
    Check 'no externalLinks or external relationships' (-not ($entries -match '^xl/externalLinks/')) ''
    $hasExternalTarget = $false
    foreach ($e in $zip.Entries) {
      if ($e.FullName -like '*.rels') {
        $sr = New-Object IO.StreamReader($e.Open(), [Text.Encoding]::UTF8)
        try {
          $relXml = $sr.ReadToEnd()
          if ($relXml -match 'TargetMode="External"') { $hasExternalTarget = $true }
        } finally { $sr.Dispose() }
      }
    }
    Check 'no TargetMode=External in package relationships' (-not $hasExternalTarget) ''
  } finally {
    $zip.Dispose()
  }

  # ---- Optional Excel COM Protected View check ----
  if ($SkipExcel) {
    Skip 'Protected View COM open' 'requested -SkipExcel'
    Show-ManualSteps
  } else {
    $before = @(Get-Process -Name EXCEL -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
    if ($before.Count -gt 0) {
      Skip 'Protected View COM open' ("Excel already running (pids=" + ($before -join ',') + "); close Excel first to protect user work")
      Show-ManualSteps
    } else {
      Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class Win32ProtectedViewTests {
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    public static int FromHwnd(IntPtr hWnd) { uint pid; GetWindowThreadProcessId(hWnd, out pid); return (int)pid; }
}
"@
      $excel = $null
      $pvWin = $null
      $ownPid = 0
      $opened = $false
      try {
        try {
          $excel = New-Object -ComObject Excel.Application
        } catch {
          Skip 'Protected View COM open' ('Excel COM unavailable: ' + $_.Exception.Message)
          Show-ManualSteps
        }
        if ($null -ne $excel) {
          $ownPid = [Win32ProtectedViewTests]::FromHwnd([IntPtr]$excel.Hwnd)
          if ($before -contains $ownPid) {
            # Never close/quit an Excel process that was already running.
            try { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($excel) } catch { }
            $excel = $null
            Skip 'Protected View COM open' ("COM reused existing Excel PID " + $ownPid + "; refusing to touch user instance")
            Show-ManualSteps
          } else {
            $excel.Visible = $false
            $excel.DisplayAlerts = $false
            $excel.EnableEvents = $false
            $excel.ScreenUpdating = $false
            try { $excel.AutomationSecurity = 3 } catch { }
            try {
              $pvWin = $excel.ProtectedViewWindows.Open($copy)
            } catch {
              Skip 'Protected View COM open' ('ProtectedViewWindows.Open blocked: ' + $_.Exception.Message)
              Show-ManualSteps
            }
            if ($null -ne $pvWin -or $excel.ProtectedViewWindows.Count -gt 0) {
              $opened = $true
            } elseif ($excel.Workbooks.Count -gt 0) {
              # Policy disabled Protected View and Excel opened the workbook normally:
              # close immediately without enabling editing or running add-ins.
              try { $excel.Workbooks.Item(1).Close($false) } catch { }
              Skip 'Protected View COM open' 'Protected View disabled by policy; workbook opened normally and was closed immediately'
              Show-ManualSteps
            } else {
              Skip 'Protected View COM open' 'ProtectedViewWindows.Open returned no window'
              Show-ManualSteps
            }
          }
        }
      } finally {
        if ($opened -and $null -ne $excel) {
          try {
            Check 'Excel opened copy in Protected View (not in Workbooks collection)' (
              $excel.ProtectedViewWindows.Count -eq 1 -and $excel.Workbooks.Count -eq 0) (
              "pv=" + $excel.ProtectedViewWindows.Count + " workbooks=" + $excel.Workbooks.Count)
            $apv = $excel.ActiveProtectedViewWindow
            $wb = $apv.Workbook
            Check 'Protected View workbook name/path/ReadOnly' (
              $wb.Name -eq [IO.Path]::GetFileName($copy) -and
              [string]::Equals([IO.Path]::GetFullPath($wb.FullName), [IO.Path]::GetFullPath($copy), [StringComparison]::OrdinalIgnoreCase) -and
              $wb.ReadOnly -and $wb.Saved) ("name=" + $wb.Name + " readOnly=" + $wb.ReadOnly + " saved=" + $wb.Saved)
            $ws = $wb.Worksheets.Item('Binance RTD')
            $a5Range = $ws.Range('A5')
            $a5 = [string]$a5Range.Value2
            $a5Wrap = [bool]$a5Range.WrapText
            Check 'Protected View guidance A5 visible and wrapped' ($a5 -match 'Habilitar Edi' -and $a5 -match 'Modo de Exibi' -and $a5Wrap) $a5.Substring(0, [Math]::Min(90, $a5.Length))
            $udf = $wb.Worksheets.Item('Historico UDF')
            $a4 = [string]$udf.Range('A4').Value2
            Check 'Protected View UDF guidance A4 visible' ($a4 -match 'Habilitar Edi') $a4.Substring(0, [Math]::Min(90, $a4.Length))
            $c7 = [string]$ws.Range('C7').Value2
            Check 'static Formula usada column readable in Protected View' ($c7 -match '^=RTD\("crypto",,"BINANCE"') $c7
            $b7 = $ws.Range('B7')
            $b7Formula = [string]$b7.Formula
            $b7Value = [string]$b7.Value2
            $b10 = [string]$udf.Range('B10').Formula
            $j10 = [string]$udf.Range('J10').Formula
            Check 'live RTD/UDF formulas present and not calculated before Habilitar Edicao' (
              $b7Formula -match '^=RTD\("crypto",,"BINANCE"' -and [string]::IsNullOrEmpty($b7Value) -and
              $b10 -match '^=CRYPTORTD_HISTORY\(' -and $j10 -match '^=CRYPTORTD_HISTORY_VOLATILE\(') (
              "B7=" + $b7Formula + " value=[" + $b7Value + "] B10=" + $b10 + " J10=" + $j10)
            try { [void]$apv.Close() } catch { }
            $pvWin = $null
            Start-Sleep -Milliseconds 200
            Check 'Protected View window closed without editing/saving' ($excel.ProtectedViewWindows.Count -eq 0 -and $excel.Workbooks.Count -eq 0) ''
          } catch {
            $msg = $_.Exception.Message
            Check 'Protected View COM assertions completed' $false $msg
          }
        }
        if ($null -ne $excel) {
          try {
            $pvCount = $excel.ProtectedViewWindows.Count
            for ($i = $pvCount; $i -ge 1; $i--) { [void]$excel.ProtectedViewWindows.Item($i).Close() }
          } catch { }
          try {
            $wbCount = $excel.Workbooks.Count
            for ($i = 1; $i -le $wbCount; $i++) { [void]$excel.Workbooks.Item($i).Close($false) }
          } catch { }
          try { [void]$excel.Quit() } catch { }
        }
        foreach ($comName in @('apv', 'wb', 'ws', 'udf', 'a5Range', 'b7', 'pvWin')) {
          try {
            $comObj = Get-Variable -Name $comName -ValueOnly -ErrorAction SilentlyContinue
            if ($null -ne $comObj) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($comObj) }
          } catch { }
          try { Set-Variable -Name $comName -Value $null -ErrorAction SilentlyContinue } catch { }
        }
        if ($null -ne $excel) {
          try { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($excel) } catch { }
          $excel = $null
        }
        [GC]::Collect(); [GC]::WaitForPendingFinalizers(); [GC]::Collect()
        if ($ownPid -gt 0 -and $before -notcontains $ownPid) {
          $deadline = [DateTime]::UtcNow.AddSeconds(8)
          $alive = $true
          while ($alive -and [DateTime]::UtcNow -lt $deadline) {
            $p = Get-Process -Id $ownPid -ErrorAction SilentlyContinue
            if ($null -eq $p) { $alive = $false } else { Start-Sleep -Milliseconds 200 }
          }
          $forced = $false
          if ($alive) {
            $forced = $true
            try { Stop-Process -Id $ownPid -Force -ErrorAction SilentlyContinue } catch { }
            $deadline2 = [DateTime]::UtcNow.AddSeconds(5)
            while ($null -ne (Get-Process -Id $ownPid -ErrorAction SilentlyContinue) -and [DateTime]::UtcNow -lt $deadline2) {
              Start-Sleep -Milliseconds 100
            }
          }
          $still = Get-Process -Id $ownPid -ErrorAction SilentlyContinue
          Check 'own Excel PID cleaned up after Quit' ($null -eq $still) ("pid=" + $ownPid + " forced=" + $forced)
        }
      }
    }
  }

  Check 'Protected View did not modify the workbook copy' (
    (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -eq $hashBefore) ''
  Check 'original sample unchanged' (
    (Get-FileHash -LiteralPath $SamplePath -Algorithm SHA256).Hash -eq $sampleHashBefore) ''

  Write-Host ("SUMMARY PASS=" + $script:passes + " FAIL=" + $script:failures.Count + " SKIP=" + $script:skips)
  if ($script:failures.Count -gt 0) {
    foreach ($f in $script:failures) { Write-Host ("FAILED: " + $f) }
    exit 1
  }
  exit 0
}
finally {
  if (-not $KeepTemp -and (Test-Path -LiteralPath $tmpRoot)) {
    try { Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue } catch { }
  } elseif ($KeepTemp) {
    Write-Host ("Kept Protected View work dir: " + $tmpRoot)
  }
}
