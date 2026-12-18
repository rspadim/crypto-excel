param(
  [switch]$SkipXllBuild,
  [switch]$NoRestore,
  [switch]$Live
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$xllProj = Join-Path $repoRoot 'src\CryptoRtdXll\CryptoRtdXll.csproj'
$testProj = Join-Path $PSScriptRoot 'CryptoRtd.Tests\CryptoRtd.Tests.csproj'
$testExe = Join-Path $PSScriptRoot 'CryptoRtd.Tests\bin\Release\net48\CryptoRtd.Tests.exe'

$hygiene = Join-Path $PSScriptRoot 'Test-RepoHygiene.ps1'
Write-Host 'Checking repository text hygiene (no BOM/CRLF/NUL)...'
& $hygiene
if ($LASTEXITCODE -ne 0) { throw "repository hygiene check failed (exit $LASTEXITCODE)" }

$installerStatic = Join-Path $PSScriptRoot 'Test-InstallerStatic.ps1'
Write-Host 'Checking installer script static invariants...'
& $installerStatic
if ($LASTEXITCODE -ne 0) { throw "installer static check failed (exit $LASTEXITCODE)" }

$sampleStructure = Join-Path $PSScriptRoot 'Test-SampleStructure.py'
$pythonExe = $null; $pythonPrefix = @()
foreach ($cand in @('python', 'py')) {
  $cmd = Get-Command $cand -ErrorAction SilentlyContinue
  if (-not $cmd) { continue }
  $candArgs = @()
  if ($cand -eq 'py') { $candArgs = @('-3') }
  try {
    $verText = (& $cmd.Source @candArgs --version 2>&1 | Out-String).Trim()
    if ($verText -match 'Python 3\.') {
      $pythonExe = $cmd.Source; $pythonPrefix = $candArgs; break
    }
  } catch {}
}
if (-not $pythonExe) {
  throw 'Python 3 is required for Test-SampleStructure.py (stdlib only; openpyxl is NOT required). Install Python 3.x and ensure "python" or "py -3" is on PATH. To run only the C# console tests without Python: tests\CryptoRtd.Tests\bin\Release\net48\CryptoRtd.Tests.exe --offline'
}
Write-Host "Checking sample workbook OOXML structure/visual invariants (Python: $pythonExe $($pythonPrefix -join ' '))..."
& $pythonExe @pythonPrefix $sampleStructure
if ($LASTEXITCODE -ne 0) { throw "sample structure check failed (exit $LASTEXITCODE)" }

if (-not $SkipXllBuild) {
  Write-Host "Building XLL (Release)..."
  & dotnet build $xllProj -c Release --nologo
  if ($LASTEXITCODE -ne 0) { throw "XLL build failed with exit code $LASTEXITCODE" }
}

$buildArgs = @('build', $testProj, '-c', 'Release', '--nologo')
if ($NoRestore) { $buildArgs += '--no-restore' }
Write-Host "Building tests..."
& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) { throw "test build failed with exit code $LASTEXITCODE" }

if (-not (Test-Path -LiteralPath $testExe)) { throw "test executable not found: $testExe" }
$testArgs = @('--offline')
if ($Live) { $testArgs += '--live' }
Write-Host "Running CryptoRtd.Tests $($testArgs -join ' ')"
& $testExe @testArgs
$code = $LASTEXITCODE
Write-Host "Tests exit code: $code"
exit $code
