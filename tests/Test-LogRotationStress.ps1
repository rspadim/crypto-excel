param(
  [int]$Workers = 3,
  [int]$Lines = 12000,
  [int]$PadBytes = 1000,
  [int]$SoakSeconds = 0,
  [int]$TimeoutSec = 240,
  [switch]$SkipBuild,
  [switch]$NoRestore,
  [switch]$SkipRetentionPhase,
  [switch]$KeepWorkDir
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$testProj = Join-Path $PSScriptRoot 'CryptoRtd.Tests\CryptoRtd.Tests.csproj'
$testExe = Join-Path $PSScriptRoot 'CryptoRtd.Tests\bin\Release\net48\CryptoRtd.Tests.exe'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

if ($Workers -lt 2 -or $Workers -gt 8) { throw "Workers must be 2..8" }
if ($Lines -lt 1 -or $PadBytes -lt 1 -or $PadBytes -gt 2000) { throw "Invalid Lines/PadBytes" }
if ($SoakSeconds -lt 0) { throw "SoakSeconds must be >= 0" }

if (-not $SkipBuild) {
  $buildArgs = @('build', $testProj, '-c', 'Release', '--nologo')
  if ($NoRestore) { $buildArgs += '--no-restore' }
  Write-Host "Building test console (Release) for log stress worker..."
  & dotnet @buildArgs | Out-Host
  if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }
}
if (-not (Test-Path -LiteralPath $testExe)) { throw "Test executable not found: $testExe" }

$script:passes = 0
$script:failures = New-Object System.Collections.Generic.List[string]
function Check([string]$name, [bool]$cond, [string]$detail = '') {
  if ($cond) {
    $script:passes++
    Write-Host ("PASS " + $name + $(if ($detail) { " :: " + $detail } else { "" }))
  } else {
    $script:failures.Add($name + $(if ($detail) { " :: " + $detail } else { "" }))
    Write-Host ("FAIL " + $name + $(if ($detail) { " :: " + $detail } else { "" }))
  }
}

$workRoot = Join-Path ([IO.Path]::GetTempPath()) ('CryptoRtdLogStress-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $workRoot | Out-Null
$liveProcesses = New-Object System.Collections.Generic.List[object]
$lineRegex = [regex]'^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d+)\|(TRACE|DEBUG|INFO|WARN|ERROR|FATAL)\|pid=(\d+)\|t=(\d+)\|CryptoRtd\.([^|]+)\|(.*)$'
$stressRegex = [regex]'^STRESS\|w=(\d+)\|seq=(\d{6})\|pad=([A-Z]+)$'

function Write-IsolatedConfig([string]$path, [string]$logDir, [string]$nlogConfig = '') {
  $log = [ordered]@{ level = 'Info'; directory = $logDir }
  if ($nlogConfig) { $log['nlogConfig'] = $nlogConfig }
  $cfg = [ordered]@{
    log = $log
    binance = [ordered]@{ apiKey = ''; secret = '' }
    historyRefreshSec = 10
  }
  [IO.File]::WriteAllText($path, ($cfg | ConvertTo-Json -Depth 6), $utf8NoBom)
}

function Start-StressWorkers([string]$phaseDir, [string]$configPath, [int]$lineCap, [int]$pad, [int]$soakSec) {
  $list = New-Object System.Collections.Generic.List[object]
  for ($id = 0; $id -lt $script:Workers; $id++) {
    $out = Join-Path $phaseDir ("worker-$id.out")
    $err = Join-Path $phaseDir ("worker-$id.err")
    $argString = '--log-stress-worker "' + $configPath + '" ' + $id + ' ' + $lineCap + ' ' + $pad
    if ($soakSec -gt 0) { $argString += ' ' + $soakSec }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $testExe
    $psi.Arguments = $argString
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.WorkingDirectory = $phaseDir
    $p = New-Object System.Diagnostics.Process
    $p.StartInfo = $psi
    if (-not $p.Start()) { throw "Failed to start stress worker $id" }
    $outTask = $p.StandardOutput.ReadToEndAsync()
    $errTask = $p.StandardError.ReadToEndAsync()
    $obj = [pscustomobject]@{
      WorkerId = $id; Process = $p; Pid = $p.Id; Stdout = $out; Stderr = $err
      OutTask = $outTask; ErrTask = $errTask
      MaxSampledWs = 0; MaxSampledHandles = 0; Samples = 0
    }
    $list.Add($obj)
    $script:liveProcesses.Add($p)
  }
  return $list
}

function Wait-StressWorkers($workers, [int]$timeoutSec) {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $timedOut = $false
  while ($true) {
    $running = @($workers | Where-Object { -not $_.Process.HasExited })
    if ($running.Count -eq 0) { break }
    if ($sw.ElapsedMilliseconds -ge ($timeoutSec * 1000L)) { $timedOut = $true; break }
    foreach ($w in $running) {
      try {
        $w.Process.Refresh()
        if ($w.Process.WorkingSet64 -gt $w.MaxSampledWs) { $w.MaxSampledWs = $w.Process.WorkingSet64 }
        if ($w.Process.HandleCount -gt $w.MaxSampledHandles) { $w.MaxSampledHandles = $w.Process.HandleCount }
        $w.Samples++
      } catch { }
    }
    Start-Sleep -Milliseconds 1000
  }
  if ($timedOut) {
    foreach ($w in $workers) {
      try { if (-not $w.Process.HasExited) { $w.Process.Kill() } } catch { }
    }
  }
  foreach ($w in $workers) {
    try {
      if (-not $w.Process.WaitForExit(15000)) {
        $w.Process.Kill()
        [void]$w.Process.WaitForExit(5000)
      }
    } catch { }
    $exitCode = $null
    try { $exitCode = $w.Process.ExitCode } catch { $exitCode = 'ERR:' + $_.Exception.Message }
    $outText = ''
    $errText = ''
    try { if ($w.OutTask.Wait(5000)) { $outText = $w.OutTask.Result } } catch { }
    try { if ($w.ErrTask.Wait(5000)) { $errText = $w.ErrTask.Result } } catch { }
    try { [IO.File]::WriteAllText($w.Stdout, $outText, $utf8NoBom) } catch { }
    try { [IO.File]::WriteAllText($w.Stderr, $errText, $utf8NoBom) } catch { }
    $m = [regex]::Match($outText, '(?m)^LOG_STRESS_WORKER w=(\d+) lines=(\d+) pad=(\d+) ms=(\d+) pid=(\d+) log=(.+?) peakws=(\d+) ws=(\d+) handles=(\d+)\s*$')
    $parsed = $null
    if ($m.Success) {
      $parsed = [pscustomobject]@{
        WorkerId = [int]$m.Groups[1].Value
        Lines = [int]$m.Groups[2].Value
        Pad = [int]$m.Groups[3].Value
        Ms = [int]$m.Groups[4].Value
        Pid = [int]$m.Groups[5].Value
        Log = $m.Groups[6].Value
        PeakWs = [long]$m.Groups[7].Value
        Ws = [long]$m.Groups[8].Value
        Handles = [int]$m.Groups[9].Value
      }
    }
    $w | Add-Member -NotePropertyName ExitCode -NotePropertyValue $exitCode -Force
    $w | Add-Member -NotePropertyName StdoutText -NotePropertyValue $outText -Force
    $w | Add-Member -NotePropertyName StderrText -NotePropertyValue $errText -Force
    $w | Add-Member -NotePropertyName Summary -NotePropertyValue $parsed -Force
  }
  return [pscustomobject]@{ TimedOut = $timedOut; ElapsedMs = $sw.ElapsedMilliseconds }
}

function Test-WorkerResults($phaseDir, $workers, [int]$expectedLines, [int]$pad, [int]$soakSeconds) {
  $results = New-Object System.Collections.Generic.List[object]
  foreach ($w in $workers) {
    Check ("worker " + $w.WorkerId + " exit code 0") ($w.ExitCode -eq 0) ("exit=" + $w.ExitCode)
    Check ("worker " + $w.WorkerId + " stderr empty") ([string]::IsNullOrWhiteSpace($w.StderrText)) ($w.StderrText.Trim())
    Check ("worker " + $w.WorkerId + " summary present") ($null -ne $w.Summary) $w.StdoutText.Trim()
    if ($null -eq $w.Summary) { continue }
    $s = $w.Summary
    Check ("worker " + $w.WorkerId + " summary pid/worker/pad") ($s.WorkerId -eq $w.WorkerId -and $s.Pid -eq $w.Pid -and $s.Pad -eq $pad) ("summary=" + $s.WorkerId + "/" + $s.Pid + " proc=" + $w.Pid + " pad=" + $s.Pad)
    Check ("worker " + $w.WorkerId + " log path isolated") ($s.Log.StartsWith($phaseDir, [StringComparison]::OrdinalIgnoreCase)) $s.Log
    if ($soakSeconds -gt 0) {
      Check ("worker " + $w.WorkerId + " soak wrote lines") ($s.Lines -gt 0) ("lines=" + $s.Lines + " ms=" + $s.Ms)
    } else {
      Check ("worker " + $w.WorkerId + " wrote requested lines") ($s.Lines -eq $expectedLines) ("lines=" + $s.Lines)
    }
    $results.Add([pscustomobject]@{
      WorkerId = $s.WorkerId; Pid = $s.Pid; Lines = $s.Lines; Pad = $s.Pad; Ms = $s.Ms
      Log = $s.Log; SummaryWs = $s.Ws; SummaryPeakWs = $s.PeakWs; Handles = $s.Handles
      MaxSampledWs = $w.MaxSampledWs; MaxSampledHandles = $w.MaxSampledHandles
      Samples = $w.Samples; Process = $w.Process
    })
  }
  return $results
}

function Test-LogPhase {
  param(
    [string]$Phase,
    [string]$LogDir,
    $Results,
    [int]$PadBytes,
    [int]$MaxArchiveFiles,
    [long]$MaxFileBytes,
    [switch]$AllowRetentionDrop,
    [switch]$Soak,
    [switch]$RequireStartup
  )
  $current = Join-Path $LogDir 'cryptortd.log'
  $currentExists = Test-Path -LiteralPath $current
  Check ($Phase + ": current log exists") $currentExists $current
  if (-not $currentExists) { return }

  $allLogs = @(Get-ChildItem -LiteralPath $LogDir -Recurse -File -Force -ErrorAction SilentlyContinue | Where-Object { $_.Extension -eq '.log' })
  $currentFull = [IO.Path]::GetFullPath($current)
  $archives = @($allLogs | Where-Object { -not [string]::Equals([IO.Path]::GetFullPath($_.FullName), $currentFull, [StringComparison]::OrdinalIgnoreCase) })
  $unexpected = @($archives | Where-Object { $_.Name -notmatch '^cryptortd\.\d+\.log$' -or $_.DirectoryName -notmatch '(\\|/)archive$' })
  Check ($Phase + ": no unexpected log files") ($unexpected.Count -eq 0) (($unexpected | ForEach-Object { $_.FullName }) -join '; ')
  $validArchives = @($archives | Where-Object { $_.Name -match '^cryptortd\.\d+\.log$' })
  Check ($Phase + ": archive count <= $MaxArchiveFiles") ($archives.Count -le $MaxArchiveFiles) ("archives=" + $archives.Count)
  $estimatedBytes = [long](($Results | Measure-Object -Property Lines -Sum).Sum) * ($PadBytes + 120L)
  $rotationExpected = (-not $Soak) -or ($estimatedBytes -gt $MaxFileBytes)
  if ($rotationExpected) {
    Check ($Phase + ": rotation produced archives") ($archives.Count -ge 1) ("archives=" + $archives.Count)
  } else {
    Write-Host ("INFO phase=" + $Phase + " rotation not expected yet (estimatedBytes=" + $estimatedBytes + ")")
  }

  $tolerance = [long](4096 + $PadBytes * 2 * $script:Workers)
  $allFiles = @(Get-Item -LiteralPath $current) + $validArchives
  $maxSize = [long]0
  foreach ($f in $allFiles) {
    if ($f.Length -gt $maxSize) { $maxSize = $f.Length }
    $fileOk = ($f.Length -gt 0 -and $f.Length -le ($MaxFileBytes + $tolerance))
    Check ($Phase + ": " + $f.Name + " size bounded") $fileOk ("bytes=" + $f.Length + " max=" + $MaxFileBytes)
  }

  $resultsByWorker = @{}
  $resultsByPid = @{}
  foreach ($r in $Results) {
    $resultsByWorker[[int]$r.WorkerId] = $r
    $resultsByPid[[int]$r.Pid] = $r
  }
  $seqs = @{}
  $counts = @{}
  $maxSeq = @{}
  $startupByPid = @{}
  $detail = @()
  $malformed = New-Object System.Collections.Generic.List[string]
  $duplicates = New-Object System.Collections.Generic.List[string]
  $unexpectedLines = New-Object System.Collections.Generic.List[string]
  $totalLines = 0
  $stressLines = 0

  $orderedFiles = @($validArchives | Sort-Object Name) + @(Get-Item -LiteralPath $current)
  foreach ($f in $orderedFiles) {
    $bytes = [IO.File]::ReadAllBytes($f.FullName)
    if ($bytes.Length -eq 0) { $malformed.Add($f.Name + ": empty file"); continue }
    if ($bytes[0] -eq 0xEF) { $malformed.Add($f.Name + ": UTF-8 BOM") }
    if ($bytes[$bytes.Length - 1] -ne 10) { $malformed.Add($f.Name + ": missing final LF (truncated?)") }
    if ([Array]::IndexOf($bytes, [byte]0) -ge 0) { $malformed.Add($f.Name + ": NUL byte") }
    $text = [Text.Encoding]::UTF8.GetString($bytes)
    $text = $text.Replace("`r`n", "`n")
    if ($text.Contains("`r")) { $malformed.Add($f.Name + ": stray CR") }
    $lines = $text.Split([char]10)
    $lineCount = $lines.Length
    if ($lineCount -gt 0 -and $lines[$lineCount - 1] -eq '') { $lineCount-- }
    for ($i = 0; $i -lt $lineCount; $i++) {
      $line = $lines[$i]
      $totalLines++
      if ($line.Length -eq 0) { $malformed.Add($f.Name + ":" + ($i + 1) + ": empty line"); continue }
      $m = $lineRegex.Match($line)
      if (-not $m.Success) {
        if ($malformed.Count -lt 20) { $malformed.Add($f.Name + ":" + ($i + 1) + ": " + $line.Substring(0, [Math]::Min(120, $line.Length))) }
        continue
      }
      $pidVal = [int]$m.Groups[3].Value
      $logger = $m.Groups[5].Value
      $msg = $m.Groups[6].Value
      if ($logger -eq 'Startup' -and $msg.StartsWith('Log initialized')) {
        if (-not $startupByPid.ContainsKey($pidVal)) { $startupByPid[$pidVal] = 0 }
        $startupByPid[$pidVal] = $startupByPid[$pidVal] + 1
        continue
      }
      if ($logger -ne 'Stress') {
        if ($unexpectedLines.Count -lt 10) { $unexpectedLines.Add($f.Name + ":" + ($i + 1) + " logger=" + $logger + " msg=" + $msg.Substring(0, [Math]::Min(80, $msg.Length))) }
        continue
      }
      $sm = $stressRegex.Match($msg)
      if (-not $sm.Success) {
        if ($malformed.Count -lt 20) { $malformed.Add($f.Name + ":" + ($i + 1) + " malformed STRESS: " + $msg.Substring(0, [Math]::Min(100, $msg.Length))) }
        continue
      }
      $w = [int]$sm.Groups[1].Value
      $seq = [int]$sm.Groups[2].Value
      $padVal = $sm.Groups[3].Value
      $expectedPadChar = [char]([int][char]'A' + ($w % 26))
      $padOk = ($w -ge 0 -and $w -lt $script:Workers -and $padVal.Length -eq $PadBytes -and $padVal[0] -eq $expectedPadChar)
      if (-not $padOk) {
        if ($malformed.Count -lt 20) { $malformed.Add($f.Name + ":" + ($i + 1) + " bad pad/worker w=" + $w + " padLen=" + $padVal.Length) }
        continue
      }
      if (-not $resultsByPid.ContainsKey($pidVal) -or [int]$resultsByPid[$pidVal].WorkerId -ne $w) {
        if ($malformed.Count -lt 20) { $malformed.Add($f.Name + ":" + ($i + 1) + " pid/worker mismatch pid=" + $pidVal + " w=" + $w) }
        continue
      }
      $maxAllowed = $resultsByWorker[$w].Lines
      if ($seq -lt 1 -or $seq -gt $maxAllowed) {
        if ($malformed.Count -lt 20) { $malformed.Add($f.Name + ":" + ($i + 1) + " seq out of range w=" + $w + " seq=" + $seq) }
        continue
      }
      if (-not $seqs.ContainsKey($w)) {
        $seqs[$w] = New-Object 'System.Collections.Generic.HashSet[int]'
        $counts[$w] = 0
        $maxSeq[$w] = 0
      }
      if (-not $seqs[$w].Add($seq)) {
        if ($duplicates.Count -lt 20) { $duplicates.Add("w=" + $w + " seq=" + $seq + " in " + $f.Name) }
      } else {
        $counts[$w] = $counts[$w] + 1
        if ($seq -gt $maxSeq[$w]) { $maxSeq[$w] = $seq }
      }
      $stressLines++
    }
  }

  Check ($Phase + ": no malformed/truncated lines") ($malformed.Count -eq 0) (($malformed | Select-Object -First 5) -join ' ; ')
  Check ($Phase + ": no duplicate STRESS lines") ($duplicates.Count -eq 0) (($duplicates | Select-Object -First 5) -join ' ; ')
  Check ($Phase + ": no unexpected log lines") ($unexpectedLines.Count -eq 0) (($unexpectedLines | Select-Object -First 5) -join ' ; ')

  $allWritten = 0
  foreach ($r in $Results) { $allWritten += $r.Lines }
  $allowDrop = [bool]$AllowRetentionDrop
  if ($Soak -and -not $allowDrop -and $stressLines -lt $allWritten -and $validArchives.Count -ge $MaxArchiveFiles) {
    $allowDrop = $true
  }
  $startupMissing = @()
  foreach ($r in $Results) {
    $n = if ($startupByPid.ContainsKey([int]$r.Pid)) { $startupByPid[[int]$r.Pid] } else { 0 }
    if ($RequireStartup -and -not $allowDrop -and $n -ne 1) { $startupMissing += ("pid=" + $r.Pid + " startup=" + $n) }
  }
  if ($RequireStartup -and -not $allowDrop) { Check ($Phase + ": one startup line per worker pid") ($startupMissing.Count -eq 0) ($startupMissing -join '; ') }
  if (-not $allowDrop) {
    Check ($Phase + ": every worker pid appears in layout") (@($Results | Where-Object { -not $maxSeq.ContainsKey([int]$_.WorkerId) }).Count -eq 0) ""
  } else {
    Check ($Phase + ": retention kept at least one worker") (@($Results | Where-Object { $maxSeq.ContainsKey([int]$_.WorkerId) }).Count -ge 1) ""
  }

  if ($allowDrop) {
    Check ($Phase + ": retention dropped old lines") ($stressLines -lt $allWritten) ("retained=" + $stressLines + " written=" + $allWritten)
    $maxDetail = @()
    $suffixOk = $true
    foreach ($r in $Results) {
      $w = [int]$r.WorkerId
      $mx = if ($maxSeq.ContainsKey($w)) { $maxSeq[$w] } else { 0 }
      $cnt = if ($counts.ContainsKey($w)) { $counts[$w] } else { 0 }
      $maxDetail += ("w=" + $w + " retained=" + $cnt + "/" + $r.Lines + " maxSeq=" + $mx)
      if ($cnt -gt 0) {
        $suffixStart = $r.Lines - $cnt + 1
        if ($mx -ne $r.Lines -or $cnt -gt $r.Lines) { $suffixOk = $false }
        if ($suffixOk -and $seqs.ContainsKey($w)) {
          for ($seq = $suffixStart; $seq -le $r.Lines; $seq++) {
            if (-not $seqs[$w].Contains($seq)) { $suffixOk = $false; break }
          }
        } else { $suffixOk = $false }
      }
    }
    Check ($Phase + ": retained lines are a contiguous suffix ending at final seq") $suffixOk ($maxDetail -join '; ')
    # NLog's cross-process mutex is not fair: one worker may finish its whole
    # batch while others keep writing, so retention can legitimately drop all
    # lines of early-finishing workers. The newest retained line overall must
    # still be the final line of its worker (proves rotation keeps newest data).
    $lastKeptOk = $false
    $lastKeptDetail = ''
    foreach ($f in $orderedFiles) {
      foreach ($line in ([IO.File]::ReadAllLines($f.FullName))) {
        $m = $lineRegex.Match($line)
        if (-not $m.Success) { continue }
        $sm = $stressRegex.Match($m.Groups[6].Value)
        if ($sm.Success) {
          $lw = [int]$sm.Groups[1].Value
          $lseq = [int]$sm.Groups[2].Value
          $lastKeptDetail = "w=" + $lw + " seq=" + $lseq
          $lastKeptOk = ($resultsByWorker.ContainsKey($lw) -and $lseq -eq [int]$resultsByWorker[$lw].Lines)
        }
      }
    }
    Check ($Phase + ": newest retained line is a worker final line") $lastKeptOk ($lastKeptDetail + " | " + ($maxDetail -join '; '))
  } else {
    $missing = @()
    $allOk = $true
    $detail = @()
    foreach ($r in $Results) {
      $w = [int]$r.WorkerId
      $cnt = if ($counts.ContainsKey($w)) { $counts[$w] } else { 0 }
      $detail += ("w=" + $w + "=" + $cnt + "/" + $r.Lines)
      if ($cnt -ne $r.Lines) { $allOk = $false }
      if ($r.Lines -le 200000) {
        for ($seq = 1; $seq -le $r.Lines; $seq++) {
          if (-not $seqs.ContainsKey($w) -or -not $seqs[$w].Contains($seq)) {
            $missing += ("w=" + $w + " seq=" + $seq)
            if ($missing.Count -ge 10) { break }
          }
        }
      }
    }
    Check ($Phase + ": every written STRESS line present once") $allOk ($detail -join ', ')
    if (-not $allOk) { Check ($Phase + ": sample missing sequences") ($missing.Count -eq 0) (($missing | Select-Object -First 10) -join ', ') }
    Check ($Phase + ": total stress lines exact") ($stressLines -eq (($Results | Measure-Object -Property Lines -Sum).Sum)) ("stress=" + $stressLines)
  }

  $totalBytes = 0; foreach ($f in $allFiles) { $totalBytes += $f.Length }
  $msList = @($Results | ForEach-Object { $_.Ms })
  Write-Host ("INFO phase=" + $Phase + " workers=" + $Results.Count + " files=" + $allFiles.Count + " archives=" + $validArchives.Count +
    " maxFileBytes=" + $maxSize + " totalBytes=" + $totalBytes + " totalLines=" + $totalLines + " stressLines=" + $stressLines +
    " workerMs=" + ($msList -join ',') + " perWorker=" + $detail)
}

function ConvertTo-Mb([long]$bytes) { return [Math]::Round($bytes / 1MB, 2) }

try {
  # ---- Quick built-in rotation phase (real RtdLog defaults: 10 MB / 10 archive files) ----
  if ($SoakSeconds -eq 0) {
    $phaseDir = Join-Path $workRoot 'builtin-rotation'
    $logDir = Join-Path $phaseDir 'logs'
    $cfgDir = Join-Path $phaseDir 'config'
    New-Item -ItemType Directory -Force -Path $logDir, $cfgDir | Out-Null
    $cfgPath = Join-Path $cfgDir 'config.json'
    Write-IsolatedConfig $cfgPath $logDir
    Write-Host ("=== Phase built-in 10MB: workers=" + $Workers + " lines=" + $Lines + " pad=" + $PadBytes + " expected~" + (ConvertTo-Mb ([long]$Workers * $Lines * ($PadBytes + 110))) + " MB ===")
    $phaseWorkers = Start-StressWorkers $phaseDir $cfgPath $Lines $PadBytes 0
    $waited = Wait-StressWorkers $phaseWorkers $TimeoutSec
    Check "builtin phase finished before timeout" (-not $waited.TimedOut) ("ms=" + $waited.ElapsedMs)
    $results = Test-WorkerResults $phaseDir $phaseWorkers $Lines $PadBytes 0
    Test-LogPhase -Phase 'builtin-10mb' -LogDir $logDir -Results $results -PadBytes $PadBytes -MaxArchiveFiles 10 -MaxFileBytes (10L * 1024L * 1024L) -RequireStartup
    $script:liveProcesses.Clear()
  }

  # ---- Retention cap phase (external NLog config: 64 KB / 3 archive files) ----
  if (-not $SkipRetentionPhase) {
    $phaseDir = Join-Path $workRoot 'retention-cap'
    $logDir = Join-Path $phaseDir 'logs'
    $cfgDir = Join-Path $phaseDir 'config'
    New-Item -ItemType Directory -Force -Path $logDir, $cfgDir | Out-Null
    $nlogPath = Join-Path $cfgDir 'NLog.config'
    $xml = '<nlog xmlns="http://www.nlog-project.org/schemas/NLog.xsd" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">' +
      '<targets><target name="f" xsi:type="File" fileName="${var:logDir}/cryptortd.log" archiveFileName="${var:logDir}/archive/cryptortd.{#}.log" ' +
      'archiveAboveSize="65536" maxArchiveFiles="3" keepFileOpen="true" concurrentWrites="true" ' +
      'layout="${longdate}|${level:uppercase=true}|pid=${processid}|t=${threadid}|${logger}|${message}" /></targets>' +
      '<rules><logger name="*" minlevel="Trace" writeTo="f" /></rules></nlog>'
    [IO.File]::WriteAllText($nlogPath, $xml, $utf8NoBom)
    $cfgPath = Join-Path $cfgDir 'config.json'
    Write-IsolatedConfig $cfgPath $logDir $nlogPath
    $retLines = 3000
    $retPad = 300
    Write-Host ("=== Phase retention-cap (64KB/3 archives): workers=" + $Workers + " lines=" + $retLines + " pad=" + $retPad + " ===")
    $phaseWorkers = Start-StressWorkers $phaseDir $cfgPath $retLines $retPad 0
    $waited = Wait-StressWorkers $phaseWorkers $TimeoutSec
    Check "retention phase finished before timeout" (-not $waited.TimedOut) ("ms=" + $waited.ElapsedMs)
    $results = Test-WorkerResults $phaseDir $phaseWorkers $retLines $retPad 0
    Test-LogPhase -Phase 'retention-cap' -LogDir $logDir -Results $results -PadBytes $retPad -MaxArchiveFiles 3 -MaxFileBytes 65536 -AllowRetentionDrop
    $script:liveProcesses.Clear()
  }

  # ---- Optional soak phase (multi-process rotation for SoakSeconds) ----
  if ($SoakSeconds -gt 0) {
    $phaseDir = Join-Path $workRoot ('soak-' + $SoakSeconds + 's')
    $logDir = Join-Path $phaseDir 'logs'
    $cfgDir = Join-Path $phaseDir 'config'
    New-Item -ItemType Directory -Force -Path $logDir, $cfgDir | Out-Null
    $cfgPath = Join-Path $cfgDir 'config.json'
    Write-IsolatedConfig $cfgPath $logDir
    $soakPad = 400
    $lineCap = 200000000
    Write-Host ("=== Phase soak: workers=" + $Workers + " seconds=" + $SoakSeconds + " pad=" + $soakPad + " ===")
    $phaseWorkers = Start-StressWorkers $phaseDir $cfgPath $lineCap $soakPad $SoakSeconds
    $waited = Wait-StressWorkers $phaseWorkers ($SoakSeconds + 60)
    Check "soak phase finished before timeout" (-not $waited.TimedOut) ("ms=" + $waited.ElapsedMs)
    $results = Test-WorkerResults $phaseDir $phaseWorkers 0 $soakPad $SoakSeconds
    $totalWritten = 0
    foreach ($r in $results) {
      $totalWritten += $r.Lines
      Check ("soak worker " + $r.WorkerId + " ran ~" + $SoakSeconds + "s") ($r.Ms -ge ($SoakSeconds * 1000 - 500)) ("ms=" + $r.Ms + " lines=" + $r.Lines)
    }
    foreach ($r in $results) {
      Write-Host ("INFO soak w=" + $r.WorkerId + " pid=" + $r.Pid + " lines=" + $r.Lines + " ms=" + $r.Ms +
        " summaryPeakWsMB=" + (ConvertTo-Mb $r.SummaryPeakWs) + " summaryHandles=" + $r.Handles +
        " sampledMaxWsMB=" + (ConvertTo-Mb $r.MaxSampledWs) + " sampledMaxHandles=" + $r.MaxSampledHandles + " samples=" + $r.Samples)
    }
    Test-LogPhase -Phase 'soak' -LogDir $logDir -Results $results -PadBytes $soakPad -MaxArchiveFiles 10 -MaxFileBytes (10L * 1024L * 1024L) -Soak -RequireStartup
    $script:liveProcesses.Clear()
  }

  Write-Host ("SUMMARY PASS=" + $script:passes + " FAIL=" + $script:failures.Count + " SOAK_SECONDS=" + $SoakSeconds + " LINES=" + $Lines + " WORKERS=" + $Workers)
  if ($script:failures.Count -gt 0) {
    foreach ($f in $script:failures) { Write-Host ("FAILED: " + $f) }
    exit 1
  }
  exit 0
}
finally {
  foreach ($p in $script:liveProcesses) {
    try { if ($null -ne $p -and -not $p.HasExited) { $p.Kill() } } catch { }
  }
  if (-not $KeepWorkDir -and (Test-Path -LiteralPath $workRoot)) {
    try { Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue } catch { }
  } elseif ($KeepWorkDir) {
    Write-Host ("Kept stress work dir: " + $workRoot)
  }
}
