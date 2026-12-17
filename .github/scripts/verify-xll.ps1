param(
  [Parameter(Mandatory = $true)][string]$Path,
  [Parameter(Mandatory = $true)][int]$ExpectedMachine,
  [string[]]$RequiredAssemblies = @(
    'CRYPTORTDXLL', 'BINANCE.NET', 'CRYPTOEXCHANGE.NET', 'NEWTONSOFT.JSON',
    'WEBSOCKET4NET', 'SUPERSOCKET.CLIENTENGINE', 'NLOG',
    'EXCELDNA.INTEGRATION', 'EXCELDNA.LOADER'
  )
)

$ErrorActionPreference = 'Stop'

function Read-U16([int]$offset) {
  return [int][BitConverter]::ToUInt16($bytes, $offset)
}
function Read-U32([int]$offset) {
  return [uint32][BitConverter]::ToUInt32($bytes, $offset)
}

if (-not (Test-Path -LiteralPath $Path)) { throw "missing file: $Path" }
$bytes = [IO.File]::ReadAllBytes($Path)
if ($bytes.Length -lt 0x100 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) {
  throw "not an MZ/PE file: $Path"
}
$pe = [int](Read-U32 0x3C)
if ($pe -lt 0 -or $pe + 0x18 -ge $bytes.Length) { throw "invalid PE header offset: $Path" }
if ($bytes[$pe] -ne 0x50 -or $bytes[$pe + 1] -ne 0x45 -or $bytes[$pe + 2] -ne 0 -or $bytes[$pe + 3] -ne 0) {
  throw "missing PE signature: $Path"
}
$machine = Read-U16 ($pe + 4)
if ($machine -ne $ExpectedMachine) {
  throw ("unexpected PE machine 0x{0:X} for {1} (expected 0x{2:X})" -f $machine, $Path, $ExpectedMachine)
}

$numSections = Read-U16 ($pe + 6)
$optSize = Read-U16 ($pe + 20)
$optional = $pe + 24
$magic = Read-U16 $optional
if ($magic -eq 0x20b) { $dataDirStart = $optional + 112 }
elseif ($magic -eq 0x10b) { $dataDirStart = $optional + 96 }
else { throw ("unsupported PE optional header magic 0x{0:X}" -f $magic) }

$resourceRva = Read-U32 ($dataDirStart + 16)
$resourceSize = Read-U32 ($dataDirStart + 20)
if ($resourceRva -eq 0 -or $resourceSize -eq 0) { throw "PE has no resource directory: $Path" }

$sectionsStart = $optional + $optSize
$sections = @()
for ($i = 0; $i -lt $numSections; $i++) {
  $off = $sectionsStart + 40 * $i
  if ($off + 40 -gt $bytes.Length) { throw "truncated section table: $Path" }
  $sections += [pscustomobject]@{
    VirtualAddress = Read-U32 ($off + 12)
    VirtualSize    = Read-U32 ($off + 8)
    RawSize        = Read-U32 ($off + 16)
    RawPointer     = Read-U32 ($off + 20)
  }
}

function Rva-ToFileOffset([uint32]$rva) {
  foreach ($s in $sections) {
    $span = [Math]::Max([uint32]$s.VirtualSize, [uint32]$s.RawSize)
    if ($rva -ge $s.VirtualAddress -and $rva -lt ($s.VirtualAddress + $span)) {
      return [int]($s.RawPointer + ($rva - $s.VirtualAddress))
    }
  }
  throw ("RVA 0x{0:X} not mapped by any section" -f $rva)
}

$resBase = Rva-ToFileOffset $resourceRva

function Read-ResourceName([uint32]$nameField) {
  $strOff = $resBase + [int]($nameField -band 0x7FFFFFFF)
  $len = Read-U16 $strOff
  $sb = New-Object System.Text.StringBuilder
  for ($i = 0; $i -lt $len; $i++) {
    [void]$sb.Append([char](Read-U16 ($strOff + 2 + 2 * $i)))
  }
  return $sb.ToString()
}

$types = @{}
$rootCount = (Read-U16 ($resBase + 12)) + (Read-U16 ($resBase + 14))
for ($i = 0; $i -lt $rootCount; $i++) {
  $entry = $resBase + 16 + 8 * $i
  $nameField = Read-U32 $entry
  $dataField = Read-U32 ($entry + 4)
  $typeName = if (($nameField -band 0x80000000) -ne 0) { Read-ResourceName $nameField } else { [string]($nameField -band 0xFFFF) }
  $names = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
  if (($dataField -band 0x80000000) -ne 0) {
    $subDir = $resBase + [int]($dataField -band 0x7FFFFFFF)
    $subCount = (Read-U16 ($subDir + 12)) + (Read-U16 ($subDir + 14))
    for ($j = 0; $j -lt $subCount; $j++) {
      $subEntry = $subDir + 16 + 8 * $j
      $subNameField = Read-U32 $subEntry
      $subName = if (($subNameField -band 0x80000000) -ne 0) { Read-ResourceName $subNameField } else { [string]($subNameField -band 0xFFFF) }
      [void]$names.Add($subName)
    }
  }
  $types[$typeName] = $names
}

$missing = @()
foreach ($asm in $RequiredAssemblies) {
  if (-not $types.ContainsKey('ASSEMBLY_LZMA') -or -not $types['ASSEMBLY_LZMA'].Contains($asm)) {
    $missing += "ASSEMBLY_LZMA/$asm"
  }
}
if (-not $types.ContainsKey('ASSEMBLY') -or -not $types['ASSEMBLY'].Contains('EXCELDNA.MANAGEDHOST')) {
  $missing += 'ASSEMBLY/EXCELDNA.MANAGEDHOST'
}
if (-not $types.ContainsKey('DNA') -or -not $types['DNA'].Contains('__MAIN__')) {
  $missing += 'DNA/__MAIN__'
}
if ($missing.Count -gt 0) {
  throw ("missing PE resources in {0}: {1}" -f $Path, ($missing -join ', '))
}

$lzmaNames = @($types['ASSEMBLY_LZMA']) | Sort-Object
Write-Host ("OK {0} PE machine=0x{1:X} size={2} resources: ASSEMBLY_LZMA=[{3}] ASSEMBLY=[{4}] DNA=[{5}]" -f `
  $Path, $machine, $bytes.Length, ($lzmaNames -join ','), (@($types['ASSEMBLY']) -join ','), (@($types['DNA']) -join ','))
