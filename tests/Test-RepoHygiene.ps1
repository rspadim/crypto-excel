$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$files = @(& git -C $repoRoot ls-files)
$badBom = New-Object System.Collections.Generic.List[string]
$badCrlf = New-Object System.Collections.Generic.List[string]
$badNul = New-Object System.Collections.Generic.List[string]
$badCtrl = New-Object System.Collections.Generic.List[string]
$checked = 0
foreach ($f in $files) {
  if ($f -match '\.(xlsx|snk|png|jpg|jpeg|gif|dll|exe|pdb|zip|gz|7z|ico|pdf)$') { continue }
  $path = Join-Path $repoRoot ($f -replace '/', '\')
  if (-not (Test-Path -LiteralPath $path)) { continue }
  $checked++
  $bytes = [IO.File]::ReadAllBytes($path)
  if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
    $badBom.Add($f)
  }
  $hasCrlf = $false; $hasNul = $false; $hasCtrl = $false
  for ($i = 0; $i -lt $bytes.Length; $i++) {
    $b = $bytes[$i]
    if ($b -eq 0) { $hasNul = $true }
    if ($b -eq 13 -and ($i + 1) -lt $bytes.Length -and $bytes[$i + 1] -eq 10) { $hasCrlf = $true }
    if ($b -lt 32 -and $b -ne 9 -and $b -ne 10 -and $b -ne 13) { $hasCtrl = $true }
  }
  if ($hasCrlf) { $badCrlf.Add($f) }
  if ($hasNul) { $badNul.Add($f) }
  if ($hasCtrl) { $badCtrl.Add($f) }
}
$problems = @()
if ($badBom.Count -gt 0) { $problems += "UTF-8 BOM in $($badBom.Count) file(s): $($badBom -join ', ')" }
if ($badCrlf.Count -gt 0) { $problems += "CRLF line endings in $($badCrlf.Count) file(s): $($badCrlf -join ', ')" }
if ($badNul.Count -gt 0) { $problems += "NUL bytes in $($badNul.Count) file(s): $($badNul -join ', ')" }
if ($badCtrl.Count -gt 0) { $problems += "Control characters in $($badCtrl.Count) file(s): $($badCtrl -join ', ')" }
if ($problems.Count -gt 0) {
  foreach ($p in $problems) { Write-Host "FAIL repo hygiene: $p" }
  exit 1
}
Write-Host "PASS repo hygiene: $checked tracked text files (UTF-8 no BOM, LF, no NUL/control)"
exit 0
