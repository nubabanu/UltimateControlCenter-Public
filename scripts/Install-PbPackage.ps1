<#
Install-PbPackage.ps1 - puts OptiScaler (with its bundled fakenvapi) next to a game's exe, for the Playbook rules
optiscaler-dlss-input, optiscaler-fsr-xess-input and fakenvapi-reflex-only. Called by Optimize-Game.ps1; can be run by hand.

Same method as the proven installs of 29/30 Nov 2026 (HITMAN, Atomic Heart, Hi-Fi RUSH, Lies of P, RDR, Supraland ...):
  - files come only from the verified package packages\<package>\ (every file checked against its SHA-256 before and after copying)
  - OptiScaler.dll is written under the first FREE proxy name (dxgi, winmm, d3d12, version, dbghelp, wininet, winhttp); nothing is
    ever overwritten: a file the game already ships (e.g. its own libxess.dll or amd_fidelityfx_dx12.dll) is left alone and skipped
  - only the freshly copied OptiScaler.ini is edited (keys that are 'auto' in the package)
  - any error rolls back everything this run added
  - the install is appended to Documents\GameTools\optiscaler-installs.json (Remove-OptiScaler.ps1 knows it); the Playbook
    records the change in changes.jsonl, so Undo-PlaybookChanges.ps1 removes it again
  -Feed dlss   : the game's DLSS option becomes FSR 4.1.2 (GPU spoofing on, OptiScaler default)
  -Feed fsr / xess : the game's older FSR 2 / 3.0 or XeSS option becomes FSR 4.1.2 (Spoofing Dxgi=false: no NVIDIA code paths)
  -Feed reflex : only Reflex -> AMD Anti-Lag 2 through fakenvapi; the game's own FSR stays untouched ([Inputs] EnableFfxInputs=false)
Nothing from the package is executed. No registry, no admin rights, no game start.

  .\Install-PbPackage.ps1 -ExeDir "D:\Games\X\Binaries\Win64" -Exe "X-Win64-Shipping.exe" -Root "D:\Games\X" -Name X -Feed dlss -WhatIf
Works in Windows PowerShell 5.1 and PowerShell 7. Writes one JSON object (the result) to the output.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)][string]$ExeDir,
    [Parameter(Mandatory = $true)][string]$Exe,
    [Parameter(Mandatory = $true)][string]$Root,
    [string]$Name,
    [string]$GameId,
    [ValidateSet('dlss', 'fsr', 'xess', 'reflex')][string]$Feed = 'dlss',
    [string]$Package = 'optiscaler-0.9.5',
    [string[]]$Proxies = @('dxgi', 'winmm', 'd3d12', 'version', 'dbghelp', 'wininet', 'winhttp')
)
$ErrorActionPreference = 'Stop'
$DryRun = [bool]$WhatIfPreference
$Utf8 = New-Object System.Text.UTF8Encoding($false)
$pkgDir = Join-Path (Join-Path $PSScriptRoot 'packages') $Package
$toolLog = Join-Path (Split-Path -Parent $PSScriptRoot) 'optiscaler-installs.json'
$res = [ordered]@{ ok = $false; dryRun = $DryRun; game = $Name; exeDir = $ExeDir; input = $Feed; package = $Package; proxy = $null; files = @(); dirs = @(); skipped = @(); ini = @(); renamed = $null; message = '' }
function Done([string]$msg, [bool]$ok = $false) { $res.message = $msg; $res.ok = $ok; [pscustomobject]$res | ConvertTo-Json -Depth 6 -Compress; exit 0 }
function Sha([string]$p) { $h = [Security.Cryptography.SHA256]::Create(); $s = [IO.File]::Open($p, 'Open', 'Read', 'ReadWrite'); try { ([BitConverter]::ToString($h.ComputeHash($s)) -replace '-', '').ToLowerInvariant() } finally { $s.Dispose(); $h.Dispose() } }
function PeMachine([string]$p) { $fs = [IO.File]::Open($p, 'Open', 'Read', 'ReadWrite'); try { $br = New-Object IO.BinaryReader($fs); $fs.Position = 0x3C; $pe = $br.ReadInt32(); $fs.Position = $pe + 4; $br.ReadUInt16() } finally { $fs.Dispose() } }
function Set-IniAuto([string]$text, [string]$section, [string]$key, [string]$value) {
    $sec = [regex]::Matches($text, '(?m)^\[' + [regex]::Escape($section) + '\][ \t]*\r?$')
    if ($sec.Count -ne 1) { throw "OptiScaler.ini: section [$section] found $($sec.Count) times" }
    $start = $sec[0].Index + $sec[0].Length
    $next = [regex]::Match($text.Substring($start), '(?m)^\[[^\]\r\n]+\][ \t]*\r?$')
    $end = if ($next.Success) { $start + $next.Index } else { $text.Length }
    $body = $text.Substring($start, $end - $start)
    $k = [regex]::Matches($body, '(?m)^' + [regex]::Escape($key) + '=(?<v>[^\r\n]*)')
    if ($k.Count -ne 1) { throw "OptiScaler.ini: $key found $($k.Count) times in [$section]" }
    if ($k[0].Groups['v'].Value -ne 'auto') { throw "OptiScaler.ini: [$section] $key is '$($k[0].Groups['v'].Value)', expected 'auto'" }
    $text.Substring(0, $start) + $body.Substring(0, $k[0].Index) + "$key=$value" + $body.Substring($k[0].Index + $k[0].Length) + $text.Substring($end)
}

# ---- preconditions
try {
    $ExeDir = $ExeDir.TrimEnd('\'); $Root = $Root.TrimEnd('\')
    $exePath = if ([IO.Path]::IsPathRooted($Exe)) { $Exe } else { Join-Path $ExeDir $Exe }
    if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) { Done "exe not found: $exePath" }
    if ((PeMachine $exePath) -ne 0x8664) { Done 'exe is not 64-bit: OptiScaler is x64 only' }
    if (-not $ExeDir.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase)) { Done "exe folder is not inside the game folder ($Root)" }
    $winEsc = [regex]::Escape($env:SystemRoot)
    $pfEsc  = [regex]::Escape($env:ProgramFiles)
    if ($ExeDir -match "^(?i)($winEsc|$pfEsc\\(?!.*steamapps))") { Done "refused: system folder $ExeDir" }
    $running = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($Root + '\', [StringComparison]::OrdinalIgnoreCase) })
    if ($running.Count) { Done "game is running ($(($running | ForEach-Object ProcessName) -join ', ')): nothing installed" }
    foreach ($n in 'OptiScaler.ini', 'OptiScaler.dll', 'OptiScaler.asi', 'fakenvapi.dll', 'fakenvapi.ini', 'nvapi64.dll', 'nvngx.dll') {
        if (Test-Path -LiteralPath (Join-Path $ExeDir $n)) { Done "already present in the exe folder: $n (OptiScaler / fakenvapi installed before?)" }
    }
    foreach ($p in $Proxies) { $pp = Join-Path $ExeDir "$p.dll"; if (Test-Path -LiteralPath $pp) { $vi = (Get-Item -LiteralPath $pp).VersionInfo; if ("$($vi.ProductName) $($vi.FileDescription)" -match 'OptiScaler') { Done "OptiScaler is already installed as $p.dll" } } }

    $man = Get-Content -LiteralPath (Join-Path $pkgDir 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $skipAlways = @('setup_linux.sh', 'setup_windows.bat', '!! README_EXTRACT ALL FILES TO GAME FOLDER !!.txt')
    $reshadeMove = $null
    $dx = Join-Path $ExeDir 'dxgi.dll'
    if ((Test-Path -LiteralPath $dx) -and -not (Test-Path -LiteralPath (Join-Path $ExeDir 'ReShade64.dll'))) { $vi = (Get-Item -LiteralPath $dx).VersionInfo; if ("$($vi.ProductName) $($vi.FileDescription)" -match 'ReShade') { $reshadeMove = @{ from = $dx; to = (Join-Path $ExeDir 'ReShade64.dll'); sha256 = (Sha $dx) } } }
    $proxy = $null; $taken = @()
    if ($reshadeMove) { $proxy = 'dxgi.dll'; $taken += 'dxgi.dll (ReShade - moved to ReShade64.dll, OptiScaler loads it: LoadReshade=true)' }
    else { foreach ($p in $Proxies) { if (Test-Path -LiteralPath (Join-Path $ExeDir "$p.dll")) { $taken += "$p.dll" } else { $proxy = "$p.dll"; break } } }
    if (-not $proxy) { Done "no free proxy name: $($taken -join ', ') are all taken" }
    $res.proxy = $proxy
    $copy = @(); $skipped = @()
    foreach ($f in $man.files) {
        if ($skipAlways -contains $f.rel) { continue }
        $src = Join-Path (Join-Path $pkgDir 'files') $f.rel
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { Done "package file missing: $($f.rel)" }
        if ((Sha $src) -ne $f.sha256) { Done "package file changed since it was verified: $($f.rel)" }
        $rel = if ($f.rel -ieq 'OptiScaler.dll') { $proxy } else { $f.rel }
        $dst = Join-Path $ExeDir $rel
        if ((Test-Path -LiteralPath $dst) -and -not ($reshadeMove -and $dst -ieq $reshadeMove.from)) { $skipped += "$rel (the game's own file, left alone)"; continue }
        $copy += [pscustomobject]@{ rel = $f.rel; src = $src; dst = $dst; sha256 = $f.sha256 }
    }
    $res.skipped = $skipped
    $dirsWanted = @($copy | ForEach-Object { Split-Path -Parent $_.dst } | Where-Object { $_ -ine $ExeDir } | Sort-Object -Unique)
    foreach ($d in $dirsWanted) { if (Test-Path -LiteralPath $d) { Done "folder already exists: $d (leftover of an earlier install?)" } }
    $ini = @(
        @('Upscalers', 'Dx12Upscaler', 'fsr31'), @('Upscalers', 'Dx11Upscaler', 'fsr31_12'),
        @('FSR', 'Fsr4Update', 'true'), @('FSR', 'Fsr4EnableWatermark', 'false'),
        @('Log', 'LogToFile', 'true'), @('Log', 'LogLevel', '2'), @('Hotfix', 'CheckForUpdate', 'false'))
    if ($Feed -in 'fsr', 'xess') { $ini += , @('Spoofing', 'Dxgi', 'false') }
    if ($Feed -eq 'reflex') { $ini += , @('Inputs', 'EnableFfxInputs', 'false') }
    if ($reshadeMove) { $ini += , @('Plugins', 'LoadReshade', 'true') }
    $res.ini = @($ini | ForEach-Object { "[$($_[0])] $($_[1])=$($_[2])" })
} catch { Done "check failed: $($_.Exception.Message)" }

if ($DryRun) { $res.files = @($copy | ForEach-Object { [ordered]@{ path = $_.dst } }); Done ("DRY RUN: would copy {0} files under proxy {1}" -f $copy.Count, $proxy) $true }

# ---- copy, verify, edit ini; roll back on any error
$added = New-Object System.Collections.Generic.List[string]; $dirsAdded = New-Object System.Collections.Generic.List[string]
try {
    if ($reshadeMove) { [IO.File]::Move($reshadeMove.from, $reshadeMove.to); $res.renamed = $reshadeMove }
    foreach ($d in $dirsWanted) { [void][IO.Directory]::CreateDirectory($d); $dirsAdded.Add($d) }
    foreach ($c in $copy) { [IO.File]::Copy($c.src, $c.dst, $false); $added.Add($c.dst); if ((Sha $c.dst) -ne $c.sha256) { throw "copy check failed: $($c.dst)" } }
    $iniPath = Join-Path $ExeDir 'OptiScaler.ini'
    $text = [IO.File]::ReadAllText($iniPath, $Utf8)
    foreach ($s in $ini) { $text = Set-IniAuto $text $s[0] $s[1] $s[2] }
    [IO.File]::WriteAllText($iniPath, $text, $Utf8)
} catch {
    foreach ($f in $added) { if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Force -ErrorAction SilentlyContinue } }
    foreach ($d in $dirsAdded) { if ((Test-Path -LiteralPath $d) -and -not (Get-ChildItem -LiteralPath $d -Force)) { Remove-Item -LiteralPath $d -Force -ErrorAction SilentlyContinue } }
    if ($res.renamed -and (Test-Path -LiteralPath $res.renamed.to) -and -not (Test-Path -LiteralPath $res.renamed.from)) { [IO.File]::Move($res.renamed.to, $res.renamed.from) }
    Done "install failed and was rolled back: $($_.Exception.Message)"
}
$res.files = @($added | ForEach-Object { [ordered]@{ path = $_; sha256 = $(if ((Split-Path -Leaf $_) -ieq 'OptiScaler.ini') { $null } else { Sha $_ }) } })
$res.dirs = @($dirsAdded)
# record for Remove-OptiScaler.ps1 (one JSON line per install)
try {
    $rec = [ordered]@{ game = $Name; gameId = $GameId; installed_by = 'Playbook Install-PbPackage.ps1'; tool = "OptiScaler $($man.version) with bundled fakenvapi $($man.fakenvapi) (sha256 $($man.archive_sha256))"; source_url = $man.source_url; installed = $true; installed_at = (Get-Date).ToString('s'); exe_dir = $ExeDir; exe = (Split-Path -Leaf $exePath); exe_bitness = 'x64'; proxy_dll = $proxy; proxy_dll_path = (Join-Path $ExeDir $proxy); proxy_names_already_taken = $taken; upscaler_input_to_select_in_game = $Feed; files_added = @($added); dirs_added = @($dirsAdded); archive_files_not_copied = $skipped; ini_file = (Join-Path $ExeDir 'OptiScaler.ini'); ini_settings_written = $res.ini; generated_at_runtime = @('OptiScaler.log', 'fakenvapi.log', 'dlssg_to_fsr3.log' | ForEach-Object { Join-Path $ExeDir $_ }); if_something_is_wrong = "Delete or rename `"$(Join-Path $ExeDir $proxy)`": the game then starts exactly as before."; how_to_remove = 'Undo-PlaybookChanges.ps1 -GameId <id> (or Remove-OptiScaler.ps1 -Game <name>)' }
    $json = $rec | ConvertTo-Json -Depth 6 -Compress
    $prefix = ''; if ((Test-Path -LiteralPath $toolLog) -and -not ([IO.File]::ReadAllText($toolLog, $Utf8)).EndsWith("`n")) { $prefix = "`n" }
    [IO.File]::AppendAllText($toolLog, $prefix + $json + "`n", $Utf8)
} catch { }
Done ("installed: {0} files, proxy {1}, input {2}" -f $added.Count, $proxy, $Feed) $true
