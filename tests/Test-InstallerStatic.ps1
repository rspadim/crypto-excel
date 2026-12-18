$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$issPath = Join-Path $repoRoot 'installer\CryptoRtd.iss'
$iss = [IO.File]::ReadAllText($issPath)
$csproj = [IO.File]::ReadAllText((Join-Path $repoRoot 'src\CryptoRtdXll\CryptoRtdXll.csproj'))
$failed = New-Object System.Collections.Generic.List[string]

$vm = [regex]::Match($csproj, '<Version>([^<]+)</Version>')
$im = [regex]::Match($iss, '#define AppVersion "([^"]+)"')
if (-not $vm.Success -or -not $im.Success -or $vm.Groups[1].Value -ne $im.Groups[1].Value) {
  $failed.Add("default AppVersion does not match csproj Version ($($vm.Groups[1].Value) vs $($im.Groups[1].Value))")
}
if ($iss -match '(?m)^[^\[]*?[^e]MsgBox\(' -and [regex]::IsMatch($iss, '(?<!Suppressible)MsgBox\(')) {
  $failed.Add('raw blocking MsgBox( found in installer script (use SuppressibleMsgBox)')
}
if ($iss -notmatch "CustomMessage\('BitnessUndetected'\)" -or $iss -notmatch 'SuppressibleMsgBox\(WarningText') {
  $failed.Add('BitnessUndetected message is not surfaced through SuppressibleMsgBox')
}
$icons = [regex]::Match($iss, '(?s)\[Icons\](.*?)(?=\r?\n\[)').Groups[1].Value
if ($icons -notmatch 'Name:\s*"\{group\}\\Desinstalar \{#AppName\}"\s*;\s*Filename:\s*"\{uninstallexe\}"') {
  $failed.Add('uninstaller shortcut is not clearly named "Desinstalar CryptoRtd"')
}
$cleanup = [regex]::Match($iss, '(?s)procedure CleanupLegacySharedInstall.*?end;').Value
if ($cleanup -notmatch "'config\.example\.json'") {
  $failed.Add('legacy shared cleanup list does not include config.example.json')
}
if ($cleanup -match "'config\.json'" -or $cleanup -match "'logs'") {
  $failed.Add('legacy shared cleanup must not remove user config.json/logs')
}
if ($iss -notmatch "DestName:\s*""LEIA-ME\.md""" -or $iss -notmatch [regex]::Escape('config.example.json') -or
    $iss -notmatch [regex]::Escape('samples\CryptoRtd-Sample.xlsx')) {
  $failed.Add('installer [Files] is missing sample/README/config.example')
}
if ($failed.Count -gt 0) {
  foreach ($f in $failed) { Write-Host "FAIL installer static: $f" }
  exit 1
}
Write-Host "PASS installer static checks: version=$($vm.Groups[1].Value), SuppressibleMsgBox, shortcut name, legacy cleanup config.example.json, files"
exit 0
