param(
  [Parameter(Mandatory = $true)]
  [string]$Directory
)

$ErrorActionPreference = 'Stop'
$dir = (Resolve-Path -LiteralPath $Directory).Path
$sumsPath = Join-Path $dir 'SHA256SUMS.txt'
if (-not (Test-Path -LiteralPath $sumsPath)) { throw "SHA256SUMS.txt not found in $dir" }
$bytes = [IO.File]::ReadAllBytes($sumsPath)
if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
  throw 'SHA256SUMS.txt has UTF-8 BOM'
}
if (@($bytes | Where-Object { $_ -eq 13 }).Count -gt 0) {
  throw 'SHA256SUMS.txt contains CR (expected LF-only)'
}
if ($bytes.Length -eq 0 -or $bytes[$bytes.Length - 1] -ne 10) {
  throw 'SHA256SUMS.txt must end with LF'
}
if (@($bytes | Where-Object { $_ -eq 0 -or $_ -gt 127 }).Count -gt 0) {
  throw 'SHA256SUMS.txt must be pure ASCII without NUL'
}
$lines = [Text.Encoding]::ASCII.GetString($bytes).Split([char]10) | Where-Object { $_ -ne '' }
$count = 0
foreach ($line in $lines) {
  if ($line -notmatch '^([0-9a-fA-F]{64})  (.+)$') { throw "Invalid SHA256SUMS line: $line" }
  $expected = $Matches[1].ToLowerInvariant()
  $name = $Matches[2]
  $file = Join-Path $dir $name
  if (-not (Test-Path -LiteralPath $file)) { throw "Missing artifact for checksum: $name" }
  $actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
  if ($actual -ne $expected) { throw "SHA256 mismatch for $name (expected $expected got $actual)" }
  $count++
}
if ($count -lt 1) { throw 'SHA256SUMS.txt has no entries' }

$sha256sum = $null
$cmd = Get-Command sha256sum -ErrorAction SilentlyContinue
if ($cmd) { $sha256sum = $cmd.Source }
if (-not $sha256sum) {
  foreach ($candidate in @(
    (Join-Path $env:ProgramFiles 'Git\usr\bin\sha256sum.exe'),
    (Join-Path $env:ProgramFiles 'Git\bin\sha256sum.exe')
  )) {
    if (Test-Path -LiteralPath $candidate) { $sha256sum = $candidate; break }
  }
}
if ($sha256sum) {
  Push-Location -LiteralPath $dir
  try {
    $out = & $sha256sum -c 'SHA256SUMS.txt' 2>&1
    if ($LASTEXITCODE -ne 0) { throw ("sha256sum -c failed:`n" + ($out -join "`n")) }
  } finally {
    Pop-Location
  }
  Write-Host "PASS SHA256SUMS.txt: LF/no BOM, $count hashes verified (Get-FileHash + sha256sum -c)"
} else {
  Write-Host "PASS SHA256SUMS.txt: LF/no BOM, $count hashes verified (Get-FileHash; sha256sum not installed)"
}
exit 0
