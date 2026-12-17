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
