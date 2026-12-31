<#
Scan-Game.ps1 - looks at a game folder (read only) and writes a "profile": what engine and version the game uses,
which graphics API (DirectX 8/9/11/12, Vulkan, OpenGL, DirectDraw), 32 or 64 bit, which store copy it is, anti-cheat,
mod loaders already present, upscalers (DLSS / FSR / XeSS), Reflex, where its settings files are, intro videos,
"run as administrator" flags and more. The Optimize-Game.ps1 script uses these profiles to decide which fixes apply.

It never changes anything in the game folder, the registry or Playnite. It does not start the game.

Examples (PowerShell):
  .\Scan-Game.ps1 -Path "D:\Games\Supraland"                 # one folder, profile saved in profiles\
  .\Scan-Game.ps1 -Path "D:\Games\Supraland" -WhatIf         # only show the profile, save nothing
  .\Scan-Game.ps1 -All                                       # every installed game (Playnite export + Steam/Epic/GOG + D:\Games, D:\Spiele)
  .\Scan-Game.ps1 -All -OnlyNew                              # only games that have no profile yet
Works in Windows PowerShell 5.1 and PowerShell 7. No administrator rights needed.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$Path,
    [string]$Id,
    [string]$Name,
    [switch]$All,
    [switch]$OnlyNew,
    [switch]$Research,
    [switch]$Quiet
)
$ErrorActionPreference = 'Continue'
Import-Module (Join-Path $PSScriptRoot 'PlaybookCommon.psm1') -Force -DisableNameChecking
Initialize-PbNative

# ---------------------------------------------------------------- knowledge used by the scan (overridden by rules.json "globals")
$PbGlobals = $null   # (not $G: PowerShell names ignore case and the game loop below uses $g)
try { $PbGlobals = (Get-PbRules).globals } catch { }
function GOr($name, $default) { if ($PbGlobals -and ($PbGlobals.PSObject.Properties.Name -contains $name)) { return $PbGlobals.$name } ; $default }

$loaderNames = @(GOr 'loaderDllNames' @('dxgi', 'd3d8', 'd3d9', 'd3d10', 'd3d11', 'd3d12', 'ddraw', 'dinput', 'dinput8', 'winmm', 'version', 'winhttp', 'wininet', 'dbghelp', 'xinput1_3', 'xinput1_4', 'xinput9_1_0', 'dsound', 'opengl32'))
$antiCheatRx = GOr 'antiCheatPattern' '(?i)^(easyanticheat.*|battleye|beservice.*|eaanticheat.*|start_protected_game\.exe|installanticheat\.bat|equ8.*|xigncode.*|gameguard|npgamemon.*|pnkbstrb.*|mhyprot.*|anticheatexpert|ace-base.*|vgk.*|faceit.*)$'
$onlineNames = @(GOr 'onlineRankedNames' @())
$onlineAppIds = @(GOr 'onlineRankedSteamAppIds' @())
$bannable = @(GOr 'bannableSteamNames' @())
$introLogoRx = GOr 'introLogoPattern' '(?i)(logo|splash|legal|disclaimer|warning|copyright|publisher|studio|presents|startup|esrb|pegi|rating|nvidia|amd|intel|epic|unreal|ue4|ue5|havok|bink|wwise|fmod|dolby|physx|denuvo)'
$introStoryRx = GOr 'introStoryPattern' '(?i)(^intro$|^intro[_\- ]?\d*$|opening|cinematic|cutscene|story|prologue|ending|credits|loading|load_|menu|background|^bg|trailer|tutorial|chapter|level|mission|^cs_|cine|outro|attract)'
$movieExtRx = '(?i)\.(bik|bk2|mp4|webm|wmv|avi|usm|ogv|mkv|mov)$'
$introPathRx = GOr 'introPathExclude' '(?i)\\(cineractive|cinematics?|cutscenes?|ps4|ps5|xbox|switch)\\'

# ---------------------------------------------------------------- helpers

function Get-Norm([string]$t) {
    if (-not $t) { return '' }
    $t = $t.ToLowerInvariant() -replace '\biii\b', '3' -replace '\bii\b', '2' -replace '\biv\b', '4'
    ($t -replace '[^a-z0-9]', '')
}
function Test-NameMatch([string]$a, [string]$b) {
    $x = Get-Norm $a; $y = Get-Norm $b
    if ($x.Length -lt 4 -or $y.Length -lt 4) { return $false }
    if ($x -eq $y) { return $true }
    $n = [math]::Min(8, [math]::Min($x.Length, $y.Length))
    return ($x.StartsWith($y) -or $y.StartsWith($x) -or ($n -ge 6 -and $x.Substring(0, $n) -eq $y.Substring(0, $n)))
}

function Test-ListedName([string]$game, [string]$listed) {
    # exact name, or the listed name followed by more words ("ELDEN RING (standalone copy)"); "Grand Theft Auto IV" is not "Grand Theft Auto V"
    $a = (($game.ToLowerInvariant() -replace '[^a-z0-9]+', ' ').Trim()); $b = (($listed.ToLowerInvariant() -replace '[^a-z0-9]+', ' ').Trim())
    if (-not $b) { return $false }
    return ($a -eq $b -or $a.StartsWith($b + ' '))
}
function Test-SourceGameInfo([string]$p) {
    # a real Source / Source 2 gameinfo has Valve KeyValues with SearchPaths (HITMAN ships an unrelated Retail\gameinfo.txt)
    try { $x = [IO.File]::ReadAllText($p); return ($x -match '(?i)SearchPaths' -and $x -match '(?i)FileSystem') } catch { return $false }
}
function Get-SourceAutoexec([string]$main) {
    # The autoexec.cfg the engine really runs: "exec autoexec.cfg" takes the first cfg\autoexec.cfg along the
    # gameinfo.txt SearchPaths (Portal Stories: Mel has none in portal_stories, so portal2\cfg\autoexec.cfg runs).
    # No file anywhere -> the mod's own cfg\autoexec.cfg (created there). Source 2 (gameinfo.gi) keeps the mod's own path.
    $own = Join-Path $main 'cfg\autoexec.cfg'
    $gi = Join-Path $main 'gameinfo.txt'
    if (-not (Test-Path -LiteralPath $gi)) { return $own }
    $root = Split-Path -Parent $main
    $order = New-Object System.Collections.Generic.List[string]
    try {
        $sp = [regex]::Match([IO.File]::ReadAllText($gi), '(?is)SearchPaths\s*\{(.*?)\}')
        if ($sp.Success) {
            foreach ($ln in ($sp.Groups[1].Value -split "`r?`n")) {
                $l = ($ln -replace '//.*$', '').Trim(); if (-not $l) { continue }
                $mm = [regex]::Match($l, '^"?([A-Za-z_+]+)"?\s+"?([^"]+?)"?$'); if (-not $mm.Success) { continue }
                $tokens = $mm.Groups[1].Value.ToLowerInvariant() -split '\+'
                if (-not ($tokens -contains 'game' -or $tokens -contains 'mod')) { continue }
                $v = $mm.Groups[2].Value.Trim()
                if ($v -match '(?i)\.vpk$|\*') { continue }
                if ($v -match '(?i)^\|gameinfo_path\|\.?$') { $v = $main }
                $v = $v -replace '(?i)\|gameinfo_path\|', ($main.TrimEnd('\') + '\') -replace '(?i)\|all_source_engine_paths\|', ($root.TrimEnd('\') + '\')
                $v = $v -replace '/', '\'
                if (-not [IO.Path]::IsPathRooted($v)) { $v = Join-Path $root $v }
                try { $v = [IO.Path]::GetFullPath($v).TrimEnd('\') } catch { continue }
                if ((Test-Path -LiteralPath $v -PathType Container) -and -not $order.Contains($v)) { $order.Add($v) }
            }
        }
    } catch { }
    if (-not $order.Contains($main.TrimEnd('\'))) { $order.Insert(0, $main.TrimEnd('\')) }
    foreach ($d in $order) { $c = Join-Path $d 'cfg\autoexec.cfg'; if (Test-Path -LiteralPath $c) { return $c } }
    $own
}
function Get-FileTree([string]$Root, [int]$MaxDepth = 6, [int]$MaxFiles = 60000) {
    # breadth-first walk, skipping redistributable / installer folders; returns files and folders (relative)
    $files = New-Object System.Collections.ArrayList; $dirs = New-Object System.Collections.ArrayList
    $skip = '(?i)^(_commonredist|commonredist|redist|redistributables?|directx|vcredist|__installer|support|prerequisites|_redist|dotnet|\.git|shadercache|logs?|screenshots|crashes|crashdumps)$'
    $queue = New-Object System.Collections.Queue; $queue.Enqueue(@($Root, 0))
    while ($queue.Count -and $files.Count -lt $MaxFiles) {
        $item = $queue.Dequeue(); $d = $item[0]; $depth = $item[1]
        try { foreach ($f in [IO.Directory]::GetFiles($d)) { [void]$files.Add($f); if ($files.Count -ge $MaxFiles) { break } } } catch { }
        if ($depth -ge $MaxDepth) { continue }
        try {
            foreach ($sd in [IO.Directory]::GetDirectories($d)) {
                $leaf = [IO.Path]::GetFileName($sd)
                [void]$dirs.Add($sd)
                if ($leaf -match $skip) { continue }
                # reparse points (junctions / links) are listed but not followed
                try { if (([IO.File]::GetAttributes($sd) -band [IO.FileAttributes]::ReparsePoint)) { continue } } catch { }
                $queue.Enqueue(@($sd, ($depth + 1)))
            }
        } catch { }
    }
    @{ files = $files; dirs = $dirs }
}

function Get-VerInfo([string]$p) {
    try { $v = [Diagnostics.FileVersionInfo]::GetVersionInfo($p); return $v } catch { return $null }
}

function Get-LoaderOwner([string]$dllPath) {
    $dir = Split-Path -Parent $dllPath; $leaf = [IO.Path]::GetFileNameWithoutExtension($dllPath).ToLowerInvariant()
    $v = Get-VerInfo $dllPath
    $txt = ''; if ($v) { $txt = "$($v.ProductName) $($v.FileDescription) $($v.CompanyName) $($v.InternalName)" }
    if ($txt -match '(?i)reshade') {
        $addons = @(Get-ChildItem -LiteralPath $dir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '(?i)\.addon(32|64)?$' } | ForEach-Object { $_.Name })
        if (@($addons | Where-Object { $_ -match '(?i)renodx' }).Count) { return 'ReShade+RenoDX' }
        if (@($addons | Where-Object { $_ -match '(?i)luma' }).Count) { return 'ReShade+Luma' }
        return 'ReShade'
    }
    if ($txt -match '(?i)special k') { return 'SpecialK' }
    if (Test-Path -LiteralPath (Join-Path $dir 'OptiScaler.ini')) {
        if ($txt -match '(?i)optiscaler' -or $leaf -ne 'dxgi' -or -not (Test-Path -LiteralPath (Join-Path $dir 'ReShade.ini'))) {
            # OptiScaler is renamed to a proxy name; the ini sits beside it. If ReShade also sits there, ReShade usually owns dxgi.
            if ($txt -notmatch '(?i)reshade|special k') { return 'OptiScaler' }
        }
    }
    if ($txt -match '(?i)optiscaler') { return 'OptiScaler' }
    if ($txt -match '(?i)dgvoodoo|dege' -or (Test-Path -LiteralPath (Join-Path $dir 'dgVoodoo.conf'))) { if ($leaf -match '^(d3d9|d3d8|ddraw|d3dimm|glide)') { return 'dgVoodoo' } }
    if ($leaf -eq 'ddraw' -and ($txt -match '(?i)cnc-ddraw' -or (Test-Path -LiteralPath (Join-Path $dir 'ddraw.ini')))) { return 'cnc-ddraw' }
    if ($txt -match '(?i)d3d8to9') { return 'd3d8to9' }
    if ($txt -match '(?i)ultimate asi loader' -or @(Get-ChildItem -LiteralPath $dir -Filter '*.asi' -File -ErrorAction SilentlyContinue).Count -or (Test-Path -LiteralPath (Join-Path $dir 'scripts')) -or (Test-Path -LiteralPath (Join-Path $dir 'plugins'))) {
        if ($leaf -match '^(dinput8|winmm|version|d3d9|d3d8|dsound|dinput|xinput1_3|wininet|winhttp|d3d11|dxgi)$' -and ($txt -match '(?i)asi' -or @(Get-ChildItem -LiteralPath $dir -Filter '*.asi' -File -Recurse -Depth 1 -ErrorAction SilentlyContinue).Count)) { return 'ASI loader' }
    }
    if ((Test-Path -LiteralPath (Join-Path $dir 'doorstop_config.ini'))) { if ($leaf -match '^(winhttp|version|winmm)$') { return 'Doorstop/BepInEx' } }
    if ($leaf -eq 'dinput8' -and (Test-Path -LiteralPath (Join-Path $dir 'reframework'))) { return 'REFramework' }
    if ($leaf -match '^(d3d9|d3d11|dxgi|d3d10core|d3d8)$') {
        if ((Test-Path -LiteralPath (Join-Path $dir 'dxvk.conf'))) { return 'DXVK' }
        $h = Test-PbFileContains $dllPath @('DXVK_', 'dxvk') 16MB
        if ($h['DXVK_'] -or $h['dxvk']) { return 'DXVK' }
    }
    if ($txt -match '(?i)microsoft') { return 'Microsoft (shipped with the game)' }
    'unknown'
}

function Get-SteamLaunchOptions([string]$AppId) {
    if (-not $AppId) { return $null }
    $regStm = (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    $stmBase = if ($regStm) { $regStm -replace '/', '\' } else { Join-Path ${env:ProgramFiles(x86)} 'Steam' }
    $ud = Join-Path $stmBase 'userdata'
    foreach ($u in @(Get-ChildItem -LiteralPath $ud -Directory -ErrorAction SilentlyContinue)) {
        $lc = Join-Path $u.FullName 'config\localconfig.vdf'
        if (-not (Test-Path -LiteralPath $lc)) { continue }
        if (-not $script:lcCache) { $script:lcCache = @{} }
        if (-not $script:lcCache.ContainsKey($lc)) { $script:lcCache[$lc] = [IO.File]::ReadAllText($lc) }
        $t = $script:lcCache[$lc]
        $m = [regex]::Match($t, '"' + $AppId + '"\s*\{(?:(?!\n\t{5}\}).)*?"LaunchOptions"\s+"((?:[^"\\]|\\.)*)"', 'Singleline')
        if ($m.Success) { return ($m.Groups[1].Value -replace '\\"', '"' -replace '\\\\', '\') }
    }
    $null
}

# display tool and RTSS tables (read only), for "already has a resolution / frame cap entry"
$pbGtRoot = if ($env:UCC_GAMETOOLS_DIR -and (Test-Path -LiteralPath $env:UCC_GAMETOOLS_DIR)) { $env:UCC_GAMETOOLS_DIR } else { Split-Path -Parent $PSScriptRoot }
$dispEntries = @(); try { $dispEntries = @((Read-PbJson (Join-Path $pbGtRoot 'display_profiles.json')).entries) } catch { }
$sysRtssJson = Join-Path $pbGtRoot 'SystemState\rtss\rtss-caps.json'
if (-not (Test-Path -LiteralPath $sysRtssJson)) { $sysRtssJson = Join-Path ([Environment]::GetFolderPath('CommonDocuments')) 'GameTools-System\rtss-caps.json' }
$rtssFiles = @(); try { $rtssFiles = @((Read-PbJson $sysRtssJson).caps | ForEach-Object { "$($_.file)".ToLowerInvariant() }) } catch { }
$sysFpsJson = Join-Path $pbGtRoot 'SystemState\GameTools-Tune\fpswatch\fps-watch.json'
if (-not (Test-Path -LiteralPath $sysFpsJson)) { $sysFpsJson = Join-Path $env:ProgramFiles 'GameTools-Tune\fpswatch\fps-watch.json' }
$fpsWatchNames = @(); try { $fw = Read-PbJson $sysFpsJson; foreach ($g in @($fw.games)) { if ($g.process) { $fpsWatchNames += "$($g.process)".ToLowerInvariant() -replace '\.exe$', '' } } } catch { }
$sessions = @(); try { $sessions = @(Import-Csv -LiteralPath (Join-Path $pbGtRoot 'logs\game-sessions.csv')) } catch { }

# ---------------------------------------------------------------- one game

function Invoke-ScanOne($game) {
    $root = $game.dir
    $t0 = Get-Date
    $tree = Get-FileTree $root
    $files = $tree.files; $dirs = $tree.dirs
    $byLeaf = @{}
    foreach ($f in $files) { $l = [IO.Path]::GetFileName($f).ToLowerInvariant(); if (-not $byLeaf.ContainsKey($l)) { $byLeaf[$l] = New-Object System.Collections.ArrayList }; [void]$byLeaf[$l].Add($f) }
    function Has([string]$leaf) { $byLeaf.ContainsKey($leaf.ToLowerInvariant()) }
    function First([string]$leaf) { if ($byLeaf.ContainsKey($leaf.ToLowerInvariant())) { return $byLeaf[$leaf.ToLowerInvariant()][0] }; $null }
    function Like([string]$rx) { @($files | Where-Object { [IO.Path]::GetFileName($_) -match $rx }) }
    $dirLeaves = @($dirs | ForEach-Object { [IO.Path]::GetFileName($_) })
    $notes = New-Object System.Collections.ArrayList
    $flags = [ordered]@{}

    # ---- exes and the start / render exe
    $exeSkip = '(?i)(unins|setup|install|vcredist|vc_redist|dxsetup|dxwebsetup|crashreport|crashhandler|crashpad|crashsender|bugsplat|prereq|redist|launcher-installer|easyanticheat|battleye|beservice|eaanticheat|dotnet|directx|oalinst|physx|ffmpeg|7z|unitycrashhandler|cefprocess|cefsharp|helper|benchmark|updater|patcher|touchup|notification|steamerrorreporter|qtwebengine|vrmonitor|uploader|reporter|dumper|activation|register|start_protected_game|editor|server|dedicated|unrealcefsubprocess|zfgamebrowser|gamemon|dxwebsetup|epicwebhelper|binkplay|winrar|unzip|python|pythonw|node|java|javaw|wscript|cmd)'
    $exes = @($files | Where-Object { $_ -match '(?i)\.exe$' } | ForEach-Object { $fi = New-Object IO.FileInfo $_; [pscustomobject]@{ path = $_; name = $fi.Name; size = $fi.Length; depth = ($_.Substring($root.Length).Split('\').Count - 2) } })
    # helper programs, installers and bundled runtimes are never the game: by name and by folder (python\lib\distutils\wininst-*.exe was picked for GoldenEye: Source)
    $exePathSkip = '(?i)\\(python\d*|lib|libs|distutils|redist|redistributables?|_commonredist|commonredist|directx|vcredist|support|tools?|utils?|md5|update|updates|patch|__installer|installers?|prereq\w*|dotnet|crashreporter|easyanticheat|battleye)\\'
    $exeNameSkip2 = '(?i)^(wininst.*|quicksfv|patch|update|setup.*|install.*|.*\.part\d+|.*installer.*|.*_setup)\.exe$'
    $gameExes = @($exes | Where-Object { $_.name -notmatch $exeSkip -and $_.name -notmatch $exeNameSkip2 -and ('\' + $_.path.Substring($root.Length).TrimStart('\')) -notmatch $exePathSkip })
    $startExe = $null; $startArgs = ''
    foreach ($a in @($game.actions)) {
        if (-not $a -or -not $a.Path) { continue }
        if ($a.PSObject.Properties.Name -contains 'IsPlayAction' -and -not $a.IsPlayAction) { continue }
        $p = $a.Path -replace '\{InstallDir\}', $root
        if (-not [IO.Path]::IsPathRooted($p)) { $p = Join-Path $root $p }
        if (Test-Path -LiteralPath $p) { $startExe = $p; $startArgs = "$($a.Arguments)"; break }
    }
    if (($game.PSObject.Properties.Name -contains 'exe') -and $game.exe -and (Test-Path -LiteralPath $game.exe)) { $startExe = $game.exe }
    # Source mods (steamapps\sourcemods\<mod>): started by the Source SDK Base hl2.exe with -game "<mod folder>"
    if ($root -match '(?i)\\steamapps\\sourcemods\\') {
        $gi = Join-Path $root 'gameinfo.txt'; $base = '243750'
        if (Test-Path -LiteralPath $gi) { $mm = [regex]::Match([IO.File]::ReadAllText($gi), '(?i)SteamAppId\s+(\d+)'); if ($mm.Success) { $base = $mm.Groups[1].Value } }
        $bm = @(Get-PbSteamManifests | Where-Object { $_.appid -eq $base }) | Select-Object -First 1
        if ($bm -and (Test-Path -LiteralPath (Join-Path $bm.dir 'hl2.exe'))) { $startExe = Join-Path $bm.dir 'hl2.exe'; $startArgs = '-game "' + $root + '" -steam' } else { $startExe = $null }
        $flags['sourcemod'] = $true; $notes.Add("Source mod: started by the Source SDK Base (app $base) hl2.exe -game <mod folder>") | Out-Null
    }
    $shipping = @($gameExes | Where-Object { $_.name -match '(?i)-Win(64|32)-(Shipping|Test|DebugGame)\.exe$' } | Sort-Object @{ e = { if ($_.name -match 'Shipping') { 0 } else { 1 } } }, @{ e = { - $_.size } })
    if (-not $startExe -and -not $flags['sourcemod']) {
        $folderNorm = Get-Norm ([IO.Path]::GetFileName($root)); $nameNorm = Get-Norm $game.name
        $best = $gameExes | Sort-Object @{ e = {
                $s = 0
                $n = Get-Norm ([IO.Path]::GetFileNameWithoutExtension($_.name))
                if ($n -and ($nameNorm.StartsWith($n) -or $n.StartsWith($nameNorm) -or $folderNorm.StartsWith($n) -or ($n.Length -ge 4 -and $nameNorm.Contains($n)))) { $s -= 50 }
                if ($_.name -match '(?i)launcher|config|settings|setup') { $s += 30 }
                $s += 8 * $_.depth
                $s -= [math]::Min(30, [math]::Log([math]::Max(1, $_.size)) * 1.5)
                $s } } | Select-Object -First 1
        if ($best) { $startExe = $best.path }
    }
    $renderExe = $startExe
    if ($shipping.Count) { $renderExe = $shipping[0].path }
    $pe = $null; if ($renderExe) { $pe = Get-PbPeInfo $renderExe }
    $startPe = $null; if ($startExe -and $startExe -match '(?i)\.exe$') { $startPe = Get-PbPeInfo $startExe }
    $gfxRx = '^(d3d8|d3d9|d3d10|d3d10_1|d3d11|d3d12|dxgi|vulkan-1|opengl32|ddraw|glide2x|glide3x|glide|d3dim|d3dim700|d3drm|unityplayer)\.dll$'
    # a small start exe that imports no graphics DLL usually hands over to the real game exe (The Witness, some launchers)
    if ($pe -and $pe.Ok -and -not $shipping.Count) {
        $imp = @($pe.Imports + $pe.DelayImports)
        if (-not @($imp | Where-Object { $_ -match $gfxRx }).Count) {
            $cand = $null
            foreach ($e in @($gameExes | Where-Object { $_.path -ne $renderExe } | Sort-Object size -Descending | Select-Object -First 8)) {
                $pi = Get-PbPeInfo $e.path
                if ($pi.Ok -and @(@($pi.Imports + $pi.DelayImports) | Where-Object { $_ -match $gfxRx }).Count) { $cand = $e.path; break }
            }
            if ($cand) { $notes.Add("start exe $([IO.Path]::GetFileName($renderExe)) imports no graphics DLL; the game picture comes from $([IO.Path]::GetFileName($cand)) (loader DLLs belong beside that one)") | Out-Null; $renderExe = $cand; $pe = Get-PbPeInfo $renderExe; $flags['stubExe'] = $true }
        }
    }
    $bits = 0; if ($pe -and $pe.Ok) { $bits = $pe.Bits }
    $imports = @(); if ($pe -and $pe.Ok) { $imports = @($pe.Imports + $pe.DelayImports) }
    $renderDir = $null; if ($renderExe) { $renderDir = Split-Path -Parent $renderExe }

    # ---- engine
    $engine = [ordered]@{ family = 'unknown'; version = ''; evidence = '' }
    $unityPlayer = $null; if ($renderDir) { $up = Join-Path $renderDir 'UnityPlayer.dll'; if (Test-Path -LiteralPath $up) { $unityPlayer = $up } }
    if (-not $unityPlayer -and (Has 'unityplayer.dll')) { $unityPlayer = First 'unityplayer.dll' }
    $dataDir = $null
    if ($renderExe) { $dd = Join-Path $renderDir ([IO.Path]::GetFileNameWithoutExtension($renderExe) + '_Data'); if (Test-Path -LiteralPath $dd) { $dataDir = $dd } }
    if (-not $dataDir) { $gg = First 'globalgamemanagers'; if (-not $gg) { $gg = First 'maindata' }; if ($gg) { $dataDir = Split-Path -Parent $gg } }
    if (Has 're_chunk_000.pak') { $engine.family = 're-engine'; $engine.evidence = 're_chunk_000.pak' }
    elseif ($shipping.Count -or ($dirLeaves -contains 'Engine' -and (Test-Path -LiteralPath (Join-Path $root 'Engine\Binaries')))) {
        $engine.family = 'unreal'
        $ue = $null
        if ($renderExe) {
            $vi = Get-VerInfo $renderExe
            if ($vi -and "$($vi.FileVersion)" -match '^(4|5)\.(\d+)') { $ue = "$($Matches[1]).$($Matches[2])"; $engine.evidence = "file version $($vi.FileVersion)" }
            if (-not $ue) {
                foreach ($mk in @('++UE5+Release-', '++UE4+Release-')) {
                    $t = Get-PbTextAfter $renderExe $mk 8
                    if ($t -and $t -match '^(\d)\.(\d+)') { $ue = "$($Matches[1]).$($Matches[2])"; $engine.evidence = "'$mk' text in the exe"; break }
                }
            }
        }
        if (-not $ue) { $engine.evidence = 'Unreal folder layout (version not found)' }
        $engine.version = "$ue"
    }
    elseif ($unityPlayer -or $dataDir -or (Has 'globalgamemanagers')) {
        $engine.family = 'unity'
        $uv = ''
        if ($unityPlayer) { $vi = Get-VerInfo $unityPlayer; if ($vi) { if ("$($vi.ProductVersion)" -match '(\d{1,4}\.\d+\.\d+[abfp]?\d*)') { $uv = $Matches[1] } elseif ("$($vi.FileVersion)" -match '^(\d{1,4}\.\d+\.\d+)') { $uv = $Matches[1] } } }
        if (-not $uv -and $dataDir) {
            foreach ($cand in @('globalgamemanagers', 'mainData', 'data.unity3d')) {
                $fp = Join-Path $dataDir $cand
                if (Test-Path -LiteralPath $fp) {
                    try { $fs = [IO.File]::Open($fp, 'Open', 'Read', 'ReadWrite'); $buf = New-Object byte[] 256; [void]$fs.Read($buf, 0, 256); $fs.Close(); $txt = [Text.Encoding]::ASCII.GetString($buf); if ($txt -match '(\d{1,4}\.\d+\.\d+[abfp]\d+)') { $uv = $Matches[1]; break } } catch { }
                }
            }
        }
        if (-not $uv -and $renderExe) { $vi = Get-VerInfo $renderExe; if ($vi -and "$($vi.FileVersion)" -match '^(\d\.\d+\.\d+)') { $uv = $Matches[1] } }
        $engine.version = $uv; $engine.evidence = $(if ($unityPlayer) { 'UnityPlayer.dll' } else { '*_Data folder' })
    }
    elseif ((Has 'hl.exe') -and @($files | Where-Object { [IO.Path]::GetFileName($_) -ieq 'liblist.gam' }).Count) { $engine.family = 'goldsrc'; $engine.evidence = 'hl.exe + liblist.gam (GoldSrc)' }
    elseif (@($files | Where-Object { [IO.Path]::GetFileName($_) -ieq 'gameinfo.gi' }).Count) { $engine.family = 'source2'; $engine.evidence = 'gameinfo.gi' }
    elseif (@($files | Where-Object { [IO.Path]::GetFileName($_) -ieq 'gameinfo.txt' -and (Test-SourceGameInfo $_) }).Count) { $engine.family = 'source'; $engine.evidence = 'gameinfo.txt (Valve SearchPaths)' }
    elseif ((Has 'cam.cfg') -and ((Has 'dark.cfg') -or (Has 'user.cfg') -or @(Like '(?i)^(thief|ss2|shock).*\.exe$').Count)) { $engine.family = 'newdark'; $engine.evidence = 'cam.cfg (Dark Engine / NewDark)' }
    elseif ((Has 'crysystem.dll') -or (Has 'whgame.dll') -or ((Has 'system.cfg') -and @($dirLeaves | Where-Object { $_ -match '(?i)^(bin64|gamesdk)$' }).Count)) { $engine.family = 'cryengine'; $engine.evidence = 'CrySystem.dll / system.cfg' }
    elseif (@(Like '(?i)\.resources$').Count -and @(Like '(?i)^doom.*\.exe$|^wolf.*\.exe$|^rage.*\.exe$').Count) { $engine.family = 'idtech'; $engine.version = '6+'; $engine.evidence = '*.resources' }
    elseif (@(Like '(?i)\.pk4$').Count) { $engine.family = 'idtech'; $engine.version = '4'; $engine.evidence = '*.pk4' }
    elseif (@(Like '(?i)\.(pk3|iwd|ff)$').Count) { $engine.family = 'idtech'; $engine.version = '3'; $engine.evidence = '*.pk3 / *.iwd / *.ff (id Tech 3 family, Call of Duty)' }
    elseif ((Has 'data.win') -or (Has 'game.win')) { $engine.family = 'gamemaker'; $engine.evidence = 'data.win' }
    elseif (Has 'fna.dll') { $engine.family = 'fna'; $engine.evidence = 'FNA.dll' }
    elseif (Has 'monogame.framework.dll') { $engine.family = 'monogame'; $engine.evidence = 'MonoGame.Framework.dll' }
    elseif (@(Like '(?i)^microsoft\.xna\.framework.*\.dll$').Count -or @(Like '(?i)\.xnb$').Count) { $engine.family = 'xna'; $engine.evidence = 'XNA files' }
    elseif ($renderExe -and (Test-Path -LiteralPath ([IO.Path]::ChangeExtension($renderExe, '.pck')))) { $engine.family = 'godot'; $engine.evidence = '<exe>.pck' }
    elseif ($dirLeaves -contains 'renpy') { $engine.family = 'renpy'; $engine.evidence = 'renpy folder' }
    elseif (@(Like '(?i)\.rgss[23]?a$|^rgss.*\.dll$').Count -or (Has 'rpg_core.js') -or (Has 'rmmz_core.js')) { $engine.family = 'rpgmaker'; $engine.evidence = 'RPG Maker files' }
    elseif (@(Like '(?i)\.esm$').Count) { $engine.family = 'creation'; $engine.evidence = '*.esm (Gamebryo / Creation Engine)' }
    elseif (@(Like '(?i)\.toc$').Count -and @(Like '(?i)\.sb$').Count) { $engine.family = 'frostbite'; $engine.evidence = '*.toc / *.sb' }
    elseif (@(Like '(?i)\.asr$').Count) { $engine.family = 'asura'; $engine.evidence = '*.asr (Rebellion Asura)' }
    elseif ((Has 'ogremain.dll')) { $engine.family = 'ogre'; $engine.evidence = 'OgreMain.dll' }
    elseif ((Has 'love.dll')) { $engine.family = 'love'; $engine.evidence = 'love.dll' }
    elseif ((Has 'nw.exe') -or (Has 'nw.dll') -or (Has 'app.asar')) { $engine.family = 'html5'; $engine.evidence = 'nw.js / Electron' }
    elseif (@(Like '(?i)\.grp$').Count) { $engine.family = 'build'; $engine.evidence = '*.grp (Build engine)' }
    elseif (@($dirs | Where-Object { $_ -match '(?i)\\System$' }).Count -and @(Like '(?i)\.u$').Count) { $engine.family = 'unreal2'; $engine.evidence = 'System\*.u (Unreal Engine 1/2)' }
    elseif (@(Like '(?i)\.upk$').Count -or @($dirs | Where-Object { $_ -match '(?i)\\CookedPC' }).Count) { $engine.family = 'unreal3'; $engine.evidence = '*.upk / CookedPC (Unreal Engine 3)' }
    # emulators and players (a separate family: their settings are their own)
    foreach ($em in @(@('rpcs3.exe', 'emulator-rpcs3'), @('cemu.exe', 'emulator-cemu'), @('yuzu.exe', 'emulator-yuzu'), @('ryujinx.exe', 'emulator-ryujinx'), @('dolphin.exe', 'emulator-dolphin'), @('pcsx2-qt.exe', 'emulator-pcsx2'), @('pcsx2.exe', 'emulator-pcsx2'), @('duckstation-qt-x64-releaseltcg.exe', 'emulator-duckstation'), @('scummvm.exe', 'emulator-scummvm'), @('dosbox.exe', 'emulator-dosbox'))) {
        if (Has $em[0]) { $engine.family = $em[1]; $engine.evidence = $em[0]; break }
    }

    # ---- graphics API
    $apis = New-Object System.Collections.ArrayList
    $impAll = @($imports)
    if ($unityPlayer) { $upe = Get-PbPeInfo $unityPlayer; if ($upe.Ok) { $impAll += @($upe.Imports + $upe.DelayImports) } }
    $map = [ordered]@{ 'd3d8.dll' = 'd3d8'; 'd3d9.dll' = 'd3d9'; 'd3d10.dll' = 'd3d10'; 'd3d10_1.dll' = 'd3d10'; 'd3d11.dll' = 'd3d11'; 'd3d12.dll' = 'd3d12'; 'vulkan-1.dll' = 'vulkan'; 'opengl32.dll' = 'opengl'; 'ddraw.dll' = 'ddraw'; 'glide2x.dll' = 'glide'; 'glide3x.dll' = 'glide'; 'glide.dll' = 'glide'; 'd3dim.dll' = 'd3d7'; 'd3dim700.dll' = 'd3d7'; 'd3drm.dll' = 'd3d7' }
    foreach ($k in $map.Keys) { if ($impAll -contains $k -and -not $apis.Contains($map[$k])) { [void]$apis.Add($map[$k]) } }
    if (-not $apis.Count -and ($impAll -contains 'dxgi.dll')) { [void]$apis.Add('d3d11') }
    if ($engine.family -eq 'unreal' -and $engine.version -match '^5' -and -not $apis.Contains('d3d12')) { [void]$apis.Add('d3d12') }
    $apiPrimary = ''
    if ($engine.family -eq 'unreal') { $apiPrimary = $(if ($engine.version -match '^5') { 'd3d12' } else { 'd3d11' }) }
    elseif ($engine.family -eq 'unity') { $apiPrimary = $(if ($apis.Contains('d3d11')) { 'd3d11' } else { "$($apis | Select-Object -First 1)" }) }
    else { foreach ($a in @('d3d12', 'vulkan', 'd3d11', 'd3d10', 'd3d9', 'd3d8', 'd3d7', 'ddraw', 'glide', 'opengl')) { if ($apis.Contains($a)) { $apiPrimary = $a; break } } }
    if ($startArgs -match '(?i)-(dx12|d3d12|force-d3d12)') { $apiPrimary = 'd3d12' } elseif ($startArgs -match '(?i)-(dx11|d3d11|force-d3d11)') { $apiPrimary = 'd3d11' } elseif ($startArgs -match '(?i)-vulkan|-force-vulkan') { $apiPrimary = 'vulkan' }

    # ---- store copy
    $store = [ordered]@{ kind = 'other'; markers = @(); repack = $false; steamAppId = $game.steamAppId }
    $mk = New-Object System.Collections.ArrayList
    if ($dirLeaves -contains '.egstore') { [void]$mk.Add('.egstore') }
    foreach ($gf in @(Like '(?i)^goggame-\d+\.info$')) { [void]$mk.Add([IO.Path]::GetFileName($gf)) }
    $repackRx = '(?i)^(steam_emu\.ini|tenoke\.ini|onlinefix\.ini|onlinefix64\.dll|cream_api\.ini|steam_api64_o\.dll|steam_api_o\.dll|codex\.ini|cpy\.ini|steam_interfaces\.txt|configs\.user\.ini|smartsteamemu\.ini|ali213\.ini|3dmgame\.ini|valve\.ini|rld\.ini|skidrow\.ini|empress\.ini|goldberg.*)$'
    foreach ($f in @(Like $repackRx)) { [void]$mk.Add([IO.Path]::GetFileName($f)) }
    if ($dirLeaves -contains 'steam_settings') { [void]$mk.Add('steam_settings\') }
    if ($root -match '(?i)repack|steamrip|steamgg|fitgirl|dodi|elamigos|gog-games|insaneramzes|\[by |codex|plaza|tenoke|flt|rune|empress|razor1911|skidrow|reloaded|prophet|kaos|darksiders|chronos|tinyiso|gog\.?rip|\.v\d') { [void]$mk.Add('release-style folder name') }
    $store.markers = @($mk)
    $store.repack = [bool](@($mk | Where-Object { $_ -notmatch '^(\.egstore|goggame-)' }).Count)
    if ($game.steamAppId -or ($root -match '(?i)\\steamapps\\common\\')) { $store.kind = 'steam' }
    elseif ($dirLeaves -contains '.egstore' -or $game.source -eq 'Epic') { $store.kind = 'epic' }
    elseif (@($mk | Where-Object { $_ -match '^goggame-' }).Count -or $game.source -eq 'GOG') { $store.kind = 'gog' }
    elseif ($game.source -match '(?i)ubisoft') { $store.kind = 'ubisoft' }
    elseif ($game.source -match '(?i)^ea|origin') { $store.kind = 'ea' }
    elseif ($game.source -match '(?i)xbox') { $store.kind = 'xbox' }
    $steamDrm = $false; if ($pe -and $pe.Ok -and ($pe.Sections -contains '.bind')) { $steamDrm = $true }
    if ($startPe -and $startPe.Ok -and ($startPe.Sections -contains '.bind')) { $steamDrm = $true }

    # ---- anti-cheat / online ranked / copies that can be banned
    $ac = New-Object System.Collections.ArrayList
    foreach ($d in $dirLeaves) { if ($d -match $antiCheatRx) { [void]$ac.Add($d + '\') } }
    foreach ($f in $files) { $l = [IO.Path]::GetFileName($f); if ($l -match $antiCheatRx) { [void]$ac.Add($l) } }
    $ac = @($ac | Sort-Object -Unique)
    $online = $null
    foreach ($n in $onlineNames) { if ($n -and (Test-ListedName $game.name $n)) { $online = "listed as online / ranked: $n"; break } }
    if (-not $online -and $game.steamAppId -and ($onlineAppIds -contains "$($game.steamAppId)")) { $online = "Steam app $($game.steamAppId) is on the online / ranked list" }
    $ban = $null
    if ($store.kind -eq 'steam' -and -not $store.repack) { foreach ($n in $bannable) { if ($n -and (Test-ListedName $game.name $n)) { $ban = "Steam copy that can be banned for modified files: $n"; break } } }
    if (-not $exes.Count) { $notes.Add('no exe found in the folder (download not finished, or the game lives elsewhere)') | Out-Null; $flags['noExe'] = $true }

    # ---- loaders and mods already present (exe folder, start folder, game root)
    $loaderDirs = @($renderDir, $(if ($startExe) { Split-Path -Parent $startExe }), $root) | Where-Object { $_ } | Sort-Object -Unique
    $loaders = New-Object System.Collections.ArrayList
    foreach ($ld in $loaderDirs) {
        foreach ($n in $loaderNames) {
            $p = Join-Path $ld ($n + '.dll')
            if (Test-Path -LiteralPath $p) { $lpe = Get-PbPeInfo $p; [void]$loaders.Add([pscustomobject]@{ name = "$n.dll"; dir = $ld; owner = (Get-LoaderOwner $p); bits = $lpe.Bits }) }
        }
    }
    $mods = New-Object System.Collections.ArrayList
    if (@(Like '(?i)\.asi$').Count) { [void]$mods.Add('ASI plugins (*.asi)') }
    if (Has 'doorstop_config.ini') { [void]$mods.Add('BepInEx / Doorstop') }
    if ($dirLeaves -contains 'reframework') { [void]$mods.Add('REFramework') }
    if (@(Like '(?i)^renodx.*\.addon(32|64)?$').Count) { [void]$mods.Add('RenoDX add-on') }
    if (@(Like '(?i)^luma.*\.addon(32|64)?$').Count) { [void]$mods.Add('Luma add-on') }
    if (Has 'optiscaler.ini') { [void]$mods.Add('OptiScaler') }
    if (Has 'fakenvapi.ini' -or (Has 'fakenvapi.dll')) { [void]$mods.Add('fakenvapi') }
    if ((Has 'default_dxgi.ini') -or (Has 'dxgi.ini' -and @($loaders | Where-Object { $_.owner -eq 'SpecialK' }).Count)) { [void]$mods.Add('Special K') }
    if (Has 'skse64_loader.exe') { [void]$mods.Add('SKSE64') }
    if (Has 'dxvk.conf') { [void]$mods.Add('DXVK config') }
    if (Has 'dgvoodoo.conf') { [void]$mods.Add('dgVoodoo config') }
    $offFiles = @($files | Where-Object { $_ -match '\.off(-[0-9a-z\-]+)?$|\.bak-20\d\d' } | ForEach-Object { $_.Substring($root.Length + 1) })

    # ---- upscalers / latency
    $up = New-Object System.Collections.ArrayList
    if (@(Like '(?i)^nvngx_dlss\.dll$').Count) { [void]$up.Add('dlss') }
    if (@(Like '(?i)^nvngx_dlssg\.dll$').Count) { [void]$up.Add('dlss-fg') }
    if (@(Like '(?i)^nvngx_dlssd\.dll$').Count) { [void]$up.Add('dlss-rr') }
    if (@(Like '(?i)^sl\.(interposer|common|dlss.*)\.dll$').Count) { [void]$up.Add('streamline') }
    if (@(Like '(?i)^(amd_fidelityfx_.*|ffx_fsr.*|ffx_.*_x64.*|fsr2.*|.*_fsr[23].*)\.dll$').Count) { [void]$up.Add('fsr') }
    if (@($dirs | Where-Object { $_ -match '(?i)\\Plugins\\.*(FSR|FidelityFX)' }).Count) { if (-not $up.Contains('fsr')) { [void]$up.Add('fsr') } }
    if (@(Like '(?i)^libxess.*\.dll$').Count) { [void]$up.Add('xess') }
    if (@($dirs | Where-Object { $_ -match '(?i)\\Plugins\\.*DLSS' }).Count -and -not $up.Contains('dlss')) { [void]$up.Add('dlss') }
    $reflex = [bool](@(Like '(?i)^(sl\.reflex\.dll|nvlowlatencyvk\.dll|reflexlatencymarker.*)$').Count -or @($dirs | Where-Object { $_ -match '(?i)\\Plugins\\.*Reflex' }).Count)
    $antilag2 = [bool](@(Like '(?i)^(amd_antilag.*|antilag2.*|amd_ags_x64\.dll)$' | Where-Object { $_ -match '(?i)antilag' }).Count)
    # FSR 3.1+ through AMD's FidelityFX API DLL (the game's own, not OptiScaler's): AMD Software 26.10.1+ ("AMD FSR Upscaling" on)
    # upgrades it to FSR 4.1.2 on RX 6000 when FSR is chosen in the game - no mod needed (research 30 Nov 2026)
    $ffxApi = ([bool]@(Like '(?i)^amd_fidelityfx_(dx12|upscaler_dx12)\.dll$').Count) -and -not (Has 'optiscaler.ini')
    # AMD's Unreal FSR plugins load the DLL from Plugins\FSR*\Source\fidelityfx-sdk\Kits\FidelityFX\signedbin (8-9 folders deep, below
    # the tree depth): look inside the FSR / FidelityFX plugin folders themselves (Dead as Disco, Mortal Shell II: upscaler 4.0.3, SDK 2.0)
    if (-not $ffxApi -and -not (Has 'optiscaler.ini')) { foreach ($pd in @($dirs | Where-Object { $_ -match '(?i)\\Plugins\\(Marketplace\\|Runtime\\)?[^\\]*(FSR|FidelityFX)[^\\]*$' })) { if (@(Get-ChildItem -LiteralPath $pd -Recurse -File -Filter 'amd_fidelityfx_*.dll' -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '(?i)^amd_fidelityfx_(dx12|upscaler_dx12)\.dll$' }).Count) { $ffxApi = $true; $notes.Add("FSR via the FidelityFX API DLL inside $(Split-Path -Leaf $pd) (driver upgrades it to FSR 4.1.2)") | Out-Null; break } } }

    # ---- settings files
    $cfg = [ordered]@{}
    $project = $null
    if ($engine.family -eq 'unreal' -and $renderExe -and $renderExe -match '(?i)\\([^\\]+)\\Binaries\\Win(64|32)\\[^\\]+$') { $project = $Matches[1] }
    if ($engine.family -eq 'unreal') {
        $cands = New-Object System.Collections.ArrayList
        $names = @($project, $(if ($renderExe) { ([IO.Path]::GetFileNameWithoutExtension($renderExe) -replace '(?i)-Win(64|32)-(Shipping|Test|DebugGame)$', '') })) | Where-Object { $_ } | Sort-Object -Unique
        foreach ($pn in $names) {
            foreach ($base in @((Join-Path $env:LOCALAPPDATA $pn), (Join-Path (Join-Path $env:USERPROFILE 'Documents\My Games') $pn), (Join-Path $root $pn))) {
                foreach ($plat in @('WindowsNoEditor', 'Windows', 'WinGDK', 'WindowsClient')) { [void]$cands.Add((Join-Path $base "Saved\Config\$plat")) }
            }
        }
        # Saved Games\<Studio>\<Game>\Saved\Config (Hi-Fi RUSH style)
        foreach ($sg in @(Get-ChildItem -LiteralPath (Join-Path $env:USERPROFILE 'Saved Games') -Directory -ErrorAction SilentlyContinue)) {
            foreach ($sub in @(Get-ChildItem -LiteralPath $sg.FullName -Directory -ErrorAction SilentlyContinue)) {
                if ((Test-NameMatch $sub.Name $game.name) -or (Test-NameMatch $sub.Name "$project")) { foreach ($plat in @('WindowsNoEditor', 'Windows', 'WinGDK')) { [void]$cands.Add((Join-Path $sub.FullName "Saved\Config\$plat")) } }
            }
        }
        $found = @($cands | Sort-Object -Unique | Where-Object { Test-Path -LiteralPath $_ })
        $cfg['ue.userConfigDirs'] = $found
        $cfg['ue.engineIni'] = @($found | ForEach-Object { Join-Path $_ 'Engine.ini' } | Where-Object { Test-Path -LiteralPath $_ })
        $cfg['ue.gameUserSettings'] = @($found | ForEach-Object { Join-Path $_ 'GameUserSettings.ini' } | Where-Object { Test-Path -LiteralPath $_ })
        $cfg['ue.project'] = "$project"
        $ro = $false; $block = $false; $old = $false
        foreach ($e in $cfg['ue.engineIni']) {
            try { if ((Get-Item -LiteralPath $e).IsReadOnly) { $ro = $true } } catch { }
            $t = ''; try { $t = [IO.File]::ReadAllText($e) } catch { }
            if ($t -match '(?im)^\s*r\.TemporalAACurrentFrameWeight\s*=' -or $t -match 'GameTools anti-blur|GameTools playbook') { $block = $true }
            if ($t -match '(?im)^\s*r\.MotionBlurQuality\s*=\s*0') { $old = $true }
        }
        $flags['ue.userConfig'] = [bool]$found.Count
        $flags['ue.engineIni'] = [bool]@($cfg['ue.engineIni']).Count
        $flags['ue.engineIniReadOnly'] = $ro
        $flags['ue.antiBlurBlock'] = $block
        $flags['ue.blurLinesOld'] = $old
        $flags['ue.gameUserSettings'] = [bool]@($cfg['ue.gameUserSettings']).Count
        # settings kept in a binary SaveGames\*Settings*.sav: the game rewrites GameUserSettings.ini from it (Mortal Shell II, Supraland)
        $sav = @($found | ForEach-Object { Get-ChildItem -LiteralPath (Join-Path (Split-Path (Split-Path $_)) 'SaveGames') -Filter '*.sav' -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '(?i)settings' } | ForEach-Object { $_.FullName } })
        $cfg['ue.settingsSave'] = $sav; $flags['ue.settingsInSave'] = [bool]$sav.Count
        $flags['ue4'] = ($engine.version -match '^4')
        $flags['ue5'] = ($engine.version -match '^5')
        # which settings names the exe knows (Unreal ignores unknown lines, but we only write what the game has)
        if ($renderExe) {
            $cv = @('r.MotionBlurQuality', 'r.SceneColorFringeQuality', 'r.TemporalAACurrentFrameWeight', 'r.TemporalAACatmullRom', 'r.Tonemapper.Sharpen', 'r.FilmGrain', 'r.Lumen.HardwareRayTracing', 'r.DepthOfFieldQuality', 'r.ShaderPipelineCache.Enabled', 'r.Streaming.PoolSize', 'r.Nanite', 'r.CreateShadersOnLoad', 'r.Streaming.LimitPoolSizeToVRAM', 'r.RayTracing', 'niagara.CreateShadersOnLoad')
            $h = Test-PbFileContains $renderExe $cv
            $cfg['ue.cvarsInExe'] = @($cv | Where-Object { $h[$_] })
            if (-not @($cfg['ue.cvarsInExe']).Count) { $notes.Add('no Unreal setting names found in the exe (packed or protected exe); setting lines cannot be checked against it') | Out-Null; $flags['ue.exePacked'] = $true }
        }
        # version fallbacks when the exe carries no "++UE4+Release-4.xx" text: UE5 markers, UE5-only settings, the user config folder name
        if (-not $engine.version) {
            $vi = $null; if ($renderExe) { $vi = Get-VerInfo $renderExe }
            if ($vi -and "$($vi.ProductVersion) $($vi.FileVersion)" -match 'UE5') { $engine.version = '5'; $engine.evidence = "version resource '$($vi.ProductVersion)'" }
            elseif (@($cfg['ue.cvarsInExe']) -contains 'r.Lumen.HardwareRayTracing' -or @($cfg['ue.cvarsInExe']) -contains 'r.Nanite') { $engine.version = '5'; $engine.evidence = 'UE5-only settings (Lumen / Nanite) in the exe' }
            elseif (@($found | Where-Object { $_ -match '\\WindowsNoEditor$' }).Count) { $engine.version = '4'; $engine.evidence = 'user config folder WindowsNoEditor (UE4)' }
            elseif (@($found | Where-Object { $_ -match '\\Windows$' }).Count) { $engine.version = '5'; $engine.evidence = 'user config folder Windows (UE5)' }
            $flags['ue4'] = ($engine.version -match '^4'); $flags['ue5'] = ($engine.version -match '^5')
        }
        if (-not $engine.version -and (@(Like '(?i)\.(upk|xxx)$').Count -or @($dirs | Where-Object { $_ -match '(?i)\\CookedPC' }).Count)) { $engine.family = 'unreal3'; $engine.evidence = 'Unreal 3 packages (*.upk / *.xxx / CookedPC)' }
        # GameUserSettings values a rule may change
        foreach ($gus in @($cfg['ue.gameUserSettings'])) {
            $t = ''; try { $t = [IO.File]::ReadAllText($gus) } catch { }
            if ($t -match '(?im)^\s*bMotionBlurEnabled\s*=\s*True' -or $t -match '(?i)bMotionBlurEnabled=True') { $flags['ue.gusMotionBlurOn'] = $true }
            if ($t -match '(?im)^\s*(FSRSharpness|UpscalerSharpness|FSR2Sharpness|FSR3Sharpness)\s*=\s*0(\.0+)?\s*$') { $flags['ue.gusSharpnessZero'] = $true }
            if ($t -match '(?im)^\s*bSkipIntros?\s*=\s*False') { $flags['ue.gusSkipIntroOff'] = $true }
            if ($t -match '(?i)\bbCrossplayEnabled\s*=') { $flags['crossplaySetting'] = $true }
            if ($t -match '(?i)\b(bAMDFrameGenerationEnabled|bFrameGenerationEnabled|bEnableFrameGeneration|bFSRFrameGeneration)\s*=\s*True') { $flags['ue.gusFrameGenOn'] = $true }
            if ($t -match '(?im)^\s*(bUseHDRDisplayOutput|HDR\w*)\s*=') { $flags['ue.gusHasHdrKey'] = $true }
        }
        if ($renderExe) { $vb = Join-Path $root "$project\Content\Movies"; if ($project -and (Test-Path -LiteralPath $vb)) { $cfg['ue.moviesDir'] = $vb } }
    }
    if ($engine.family -eq 'unity') {
        $company = $null; $product = $null
        if ($dataDir) { $ai = Join-Path $dataDir 'app.info'; if (Test-Path -LiteralPath $ai) { $l = [IO.File]::ReadAllLines($ai); if ($l.Count -ge 2) { $company = $l[0].Trim(); $product = $l[1].Trim() } } }
        $cfg['unity.company'] = "$company"; $cfg['unity.product'] = "$product"
        $flags['unity.il2cpp'] = [bool](Has 'gameassembly.dll')
        if ($company -and $product) {
            $rk = "HKCU:\Software\$company\$product"
            if (Test-Path -LiteralPath $rk) {
                $cfg['unity.prefsKey'] = $rk; $flags['unity.prefsKey'] = $true
                $props = Get-ItemProperty -LiteralPath $rk -ErrorAction SilentlyContinue
                $blur = @(); $chrom = @(); $res = @()
                foreach ($pp in @($props.PSObject.Properties | Where-Object { $_.Name -match '_h\d+$' })) {
                    if ($pp.Name -match '(?i)motion.?blur' -and "$($pp.Value)" -match '^\d+$') { $blur += "$($pp.Name)=$($pp.Value)" }
                    if ($pp.Name -match '(?i)chromatic' -and "$($pp.Value)" -match '^\d+$') { $chrom += "$($pp.Name)=$($pp.Value)" }
                    if ($pp.Name -match '(?i)^Screenmanager (Resolution|Fullscreen|Is Fullscreen)') { $res += "$($pp.Name)=$($pp.Value)" }
                }
                $cfg['unity.blurValues'] = $blur; $cfg['unity.chromaticValues'] = $chrom; $cfg['unity.screenValues'] = $res
                $flags['unity.blurToggleOn'] = [bool]@($blur | Where-Object { $_ -match '=1$' }).Count
                $flags['unity.chromaticToggleOn'] = [bool]@($chrom | Where-Object { $_ -match '=1$' }).Count
            }
        }
        if ($dataDir) { $bc = Join-Path $dataDir 'boot.config'; if (Test-Path -LiteralPath $bc) { $t = [IO.File]::ReadAllText($bc); if ($t -match '(?im)^hdr-display-enabled=1') { $flags['hdr.nativeHint'] = $true } } }
    }
    if ($engine.family -in @('source', 'source2')) {
        $mods = @($files | Where-Object { [IO.Path]::GetFileName($_) -match '(?i)^gameinfo\.(txt|gi)$' -and (Test-SourceGameInfo $_) } | ForEach-Object { Split-Path -Parent $_ })
        $cfg['source.modDirs'] = $mods
        # only the mod that is actually started: -game <mod> from the play action, else the only mod, else the exe's default (hl2.exe -> hl2)
        $main = $null
        if ($startArgs -match '(?i)-game\s+"?([^"\s]+)') { $g = $Matches[1]; $main = @($mods | Where-Object { (Split-Path -Leaf $_) -ieq $g }) | Select-Object -First 1 }
        if (-not $main -and $mods.Count -eq 1) { $main = $mods[0] }
        if (-not $main -and $mods.Count -gt 1 -and $nameNorm) {
            # standalone mods that ship the base folder too (Portal Reloaded: portal2 + portalreloaded, Steam starts portal2.exe -game portalreloaded):
            # the one mod whose gameinfo.txt title is the game's name (1 Dec 2026)
            $byTitle = @($mods | Where-Object { $gi = Join-Path $_ 'gameinfo.txt'; $tt = ''
                    if (Test-Path -LiteralPath $gi) { $mm = [regex]::Match([IO.File]::ReadAllText($gi), '(?im)^\s*"?game"?\s+"([^"]+)"'); if ($mm.Success) { $tt = $mm.Groups[1].Value } }
                    $tt -and ((Get-Norm $tt) -eq $nameNorm) })
            if ($byTitle.Count -eq 1) { $main = $byTitle[0] }
        }
        if (-not $main -and $startExe) { $b = [IO.Path]::GetFileNameWithoutExtension($startExe); $main = @($mods | Where-Object { (Split-Path -Leaf $_) -ieq $b }) | Select-Object -First 1 }
        if (-not $main -and $mods.Count) { $main = @($mods | Sort-Object { $_.Length })[0] }
        $cfg['source.mainMod'] = "$main"
        $cfg['source.autoexec'] = @($(if ($main) { Get-SourceAutoexec $main }))
        $flags['source.autoexecHasFpsMax'] = [bool]@($cfg['source.autoexec'] | Where-Object { (Test-Path -LiteralPath $_) -and ([IO.File]::ReadAllText($_) -match '(?im)^\s*fps_max') }).Count
    }
    if ($engine.family -eq 'cryengine') {
        $ax = @()
        foreach ($sg in @(Get-ChildItem -LiteralPath (Join-Path $env:USERPROFILE 'Saved Games') -Directory -ErrorAction SilentlyContinue)) {
            if (Test-NameMatch $sg.Name $game.name) { $p = Join-Path $sg.FullName 'Profiles\default\attributes.xml'; if (Test-Path -LiteralPath $p) { $ax += $p } }
        }
        $cfg['cryengine.attributes'] = $ax
        $flags['cry.motionBlurOn'] = [bool]@($ax | Where-Object { [IO.File]::ReadAllText($_) -match 'name="r_MotionBlur" value="[12]"' }).Count
        $uc = Join-Path $root 'user.cfg'; $cfg['cryengine.userCfg'] = $uc
    }
    if ($engine.family -eq 're-engine') {
        $lc = Join-Path $root 'local_config.ini'
        if (Test-Path -LiteralPath $lc) { $cfg['re.localConfig'] = $lc; $t = [IO.File]::ReadAllText($lc); if ($t -match '(?im)^\s*AppUpScalingTypeFSR2\s*=\s*[1-9]') { $flags['re.fsr2On'] = $true } }
    }
    if ($engine.family -eq 'idtech') {
        $ic = @($files | Where-Object { [IO.Path]::GetFileName($_) -match '(?i)^config.*\.cfg$' } | Where-Object { try { [IO.File]::ReadAllText($_) -match '(?im)^\s*seta\s+com_maxfps' } catch { $false } })
        $cfg['idtech.config'] = $ic; $flags['idtech.maxfps'] = [bool]$ic.Count
    }
    if ($engine.family -eq 'newdark') { $cfg['newdark.camCfg'] = (Join-Path $root 'cam.cfg'); $cfg['newdark.camExt'] = (Join-Path $root 'cam_ext.cfg') }
    if ($engine.family -eq 'asura') {
        foreach ($la in @(Get-ChildItem -LiteralPath $env:LOCALAPPDATA -Directory -ErrorAction SilentlyContinue | Where-Object { Test-NameMatch $_.Name $game.name })) { $p = Join-Path $la.FullName 'GraphicsOptions.ini'; if (Test-Path -LiteralPath $p) { $cfg['asura.graphicsOptions'] = $p; if ([IO.File]::ReadAllText($p) -match '(?im)^\s*MotionBlur\s*=\s*1') { $flags['asura.motionBlurOn'] = $true } } }
    }
    if ($engine.family -eq 'unreal3') {
        $mg = Join-Path $env:USERPROFILE 'Documents\My Games'
        foreach ($d in @(Get-ChildItem -LiteralPath $mg -Directory -ErrorAction SilentlyContinue | Where-Object { Test-NameMatch $_.Name $game.name })) {
            $ss = @(Get-ChildItem -LiteralPath $d.FullName -Recurse -Depth 3 -Filter '*SystemSettings.ini' -File -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
            if ($ss.Count) { $cfg['ue3.systemSettings'] = $ss; $flags['ue3.motionBlurOn'] = [bool]@($ss | Where-Object { [IO.File]::ReadAllText($_) -match '(?im)^\s*MotionBlur\s*=\s*True' }).Count }
        }
    }
    # ReShade / OptiScaler / Special K / steam emulator files
    $rs = @(Like '(?i)^reshade\.ini$'); $cfg['reshade.ini'] = $rs
    $flags['reshade.tutorialMissing'] = [bool]@($rs | Where-Object { [IO.File]::ReadAllText($_) -notmatch '(?im)^\s*TutorialProgress\s*=\s*4' }).Count
    $os = @(Like '(?i)^optiscaler\.ini$'); $cfg['optiscaler.ini'] = $os
    $flags['optiscaler.watermarkOn'] = [bool]@($os | Where-Object { [IO.File]::ReadAllText($_) -match '(?im)^\s*Fsr4EnableWatermark\s*=\s*true' }).Count
    # Special K keeps settings in default_<api>.ini AND (after its first start) <api>.ini; the second one wins, written in UTF-16 LE
    $sk = @(Like '(?i)^default_(dxgi|d3d11|d3d9|d3d8|ddraw|opengl32|dinput8)\.ini$')
    foreach ($d in $sk) { $api = ([IO.Path]::GetFileName($d) -replace '(?i)^default_', ''); $p2 = Join-Path (Split-Path -Parent $d) $api; if (Test-Path -LiteralPath $p2) { $sk += $p2 } }
    $cfg['specialk.ini'] = @($sk)
    $flags['specialk.eulaPending'] = [bool]@($sk | Where-Object { [IO.File]::ReadAllText($_) -notmatch '(?im)^\s*ShowEULA\s*=\s*false' }).Count
    $se = @(Like '(?i)^(steam_emu\.ini|configs\.user\.ini|force_language\.txt)$'); $cfg['steamEmu.files'] = $se
    $lang = @()
    foreach ($f in $se) {
        $t = ''; try { $t = [IO.File]::ReadAllText($f) } catch { }
        if ($f -match '(?i)force_language\.txt$') { $lang += $t.Trim() } else { $m = [regex]::Match($t, '(?im)^\s*Language\s*=\s*([A-Za-z_]+)'); if ($m.Success) { $lang += $m.Groups[1].Value } }
    }
    $cfg['steamEmu.languages'] = @($lang | Sort-Object -Unique)
    $flags['steamEmu.nonEnglish'] = [bool]@($lang | Where-Object { $_ -and $_ -notmatch '(?i)^(english|german|deutsch)$' }).Count
    # local old Visual C++ runtime beside the exe (Luma shows a question box at every start: RiME)
    if ($renderDir) { $mv = Join-Path $renderDir 'msvcp140.dll'; if (Test-Path -LiteralPath $mv) { $vi = Get-VerInfo $mv; $cfg['localMsvcp140'] = "$mv $($vi.FileVersion)"; if ($vi -and $vi.FileMajorPart -eq 14 -and $vi.FileMinorPart -lt 30) { $flags['localMsvcp140Old'] = $true } } }

    # ---- intro / logo videos that can be renamed (loose files only)
    $introC = New-Object System.Collections.ArrayList; $introDone = New-Object System.Collections.ArrayList
    foreach ($f in $files) {
        $leaf = [IO.Path]::GetFileName($f)
        $rel = $f.Substring($root.Length + 1)
        if ($rel -notmatch '(?i)(^|\\)(movies|movie|video|videos|cinematics|intro|logos?|splash|streamingassets)(\\|$)' -and $rel -notmatch '(?i)^data\\[^\\]+$') { continue }
        if ($leaf -match '(?i)\.(off|disabled)(-[\w\-]+)?$' -and $leaf -match $movieExtRx.TrimEnd('$')) { [void]$introDone.Add($rel); continue }
        if ($leaf -notmatch $movieExtRx) { continue }
        if (('\' + $rel) -match $introPathRx) { continue }
        $base = [IO.Path]::GetFileNameWithoutExtension($leaf)
        if ($base -notmatch $introLogoRx -or $base -match $introStoryRx) { continue }
        $len = 0; try { $len = (New-Object IO.FileInfo $f).Length } catch { }
        if ($len -gt 60MB) { continue }
        [void]$introC.Add($rel)
    }
    $cfg['intro.candidates'] = @($introC); $cfg['intro.renamed'] = @($introDone)
    $flags['intro.candidates'] = [bool]$introC.Count
    $flags['epicPending'] = (Test-Path -LiteralPath (Join-Path $root '.egstore\Pending'))

    # ---- run-as-administrator flags
    $ra = Get-PbRunAsAdmin @($exes | ForEach-Object { $_.path })
    $flags['runAsAdmin'] = [bool]@($ra).Count
    $flags['runAsAdminHkcu'] = [bool]@($ra | Where-Object { $_.hive -eq 'HKCU' }).Count

    # ---- launchers and first-start chores we know
    $launcher = 'none'
    if ((Has 'launcher-installer-windows.msi') -or (Has 'dowser.exe') -or (Has 'launcher-settings.json')) { $launcher = 'paradox' }
    elseif (@(Like '(?i)^(playgta.*|launcherpatcher)\.exe$').Count -or ($dirLeaves -contains 'Rockstar Games')) { $launcher = 'rockstar' }
    elseif ($dirLeaves -contains '2KLauncher') { $launcher = '2k' }
    elseif (@(Like '(?i)^(uplay_r1_loader(64)?|upc_r2_loader(64)?)\.dll$').Count) { $launcher = 'ubisoft' }
    elseif ($startExe -and [IO.Path]::GetFileName($startExe) -match '(?i)launcher') { $launcher = 'own launcher exe' }
    $flags['launcher'] = ($launcher -ne 'none')
    $wv = Join-Path $env:APPDATA 'The Witness\Launcher.variables'
    if ($renderExe -and [IO.Path]::GetFileName($renderExe) -match '(?i)^witness') { $cfg['witness.launcherVariables'] = $wv; $flags['witness.configDialog'] = -not ((Test-Path -LiteralPath $wv) -and ([IO.File]::ReadAllText($wv) -match '(?im)^\s*show_config_dialog\s+false')) }

    # ---- emulators
    if ($engine.family -eq 'emulator-rpcs3') {
        # current RPCS3 keeps its settings in config\config.yml (+ config\custom_configs\config_<serial>.yml); a config.yml beside the exe is an old leftover
        $rexe = First 'rpcs3.exe'; $rdir = Split-Path -Parent $rexe
        $ymls = @((Join-Path $rdir 'config\config.yml')) + @(Get-ChildItem -LiteralPath (Join-Path $rdir 'config\custom_configs') -Filter '*.yml' -File -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
        $ymls = @($ymls | Where-Object { Test-Path -LiteralPath $_ })
        if (-not $ymls.Count) { $y = Join-Path $rdir 'config.yml'; if (Test-Path -LiteralPath $y) { $ymls = @($y) } }
        $cfg['rpcs3.config'] = $ymls
        $modes = @(); foreach ($y in $ymls) { $tt = [IO.File]::ReadAllText($y); if ($tt -match 'Shader Mode:\s*(.+)') { $modes += $Matches[1].Trim() } }
        $cfg['rpcs3.shaderMode'] = @($modes | Sort-Object -Unique)
        if (@($modes | Where-Object { $_ -notmatch 'Async with Shader Interpreter' }).Count) { $flags['rpcs3.shaderModeNotAsyncInterp'] = $true }
    }
    if ($engine.family -eq 'emulator-cemu') { $x = First 'settings.xml'; if ($x) { $cfg['cemu.settings'] = $x } }

    # ---- display tool / RTSS / recorder
    $exeBases = @($exes | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.name).ToLowerInvariant() })
    $hasDisp = @($dispEntries | Where-Object { $e = $_; @($e.process | Where-Object { $exeBases -contains "$_".ToLowerInvariant() }).Count -or (Test-NameMatch $e.game $game.name) })
    $flags['display.entry'] = [bool]$hasDisp.Count
    $flags['display.fpsCap'] = [bool]@($hasDisp | Where-Object { $_.kind -match '^fpsCap' }).Count
    $flags['rtss.row'] = [bool]@($exes | Where-Object { $rtssFiles -contains ("$($_.name).cfg".ToLowerInvariant()) }).Count
    $ses = @($sessions | Where-Object { $exeBases -contains "$($_.process)".ToLowerInvariant() })

    # ---- summary flags used by the rules
    $flags['antiCheat'] = [bool]$ac.Count
    $flags['onlineRanked'] = [bool]$online
    $flags['bannableCopy'] = [bool]$ban
    # non-games (tools in the Playnite library) and online co-op games with crossplay are treated like anti-cheat games: no rules, no tests
    $nonGameNames = @(GOr 'nonGameNames' @())
    $isNonGame = [bool](@($game.tags | Where-Object { $_ -match '(?i)^(utility|utilities|software|tool|tools|application|app)$' }).Count) -or ($engine.family -eq 'unknown' -and [bool](@($nonGameNames | Where-Object { $_ -and (Test-ListedName $game.name $_) }).Count)) -or ($root -match '(?i)\\NucleusApp\\|\\utils\\')
    $flags['nonGame'] = $isNonGame
    $flags['onlineCoop'] = [bool]$flags['crossplaySetting']
    $flags['excluded'] = ($flags['antiCheat'] -or $flags['onlineRanked'] -or $flags['bannableCopy'] -or $flags['nonGame'] -or $flags['onlineCoop'])
    $flags['storeCopy'] = ($store.kind -in @('steam', 'epic', 'gog') -and -not $store.repack)
    $flags['repack'] = $store.repack
    $flags['steamCopy'] = ($store.kind -eq 'steam' -and -not $store.repack)
    $flags['steamDrm'] = $steamDrm
    $flags['bit64'] = ($bits -eq 64); $flags['bit32'] = ($bits -eq 32)
    foreach ($n in $loaderNames) { $flags["loader.$n"] = [bool]@($loaders | Where-Object { $_.name -ieq "$n.dll" -and $_.dir -eq $renderDir }).Count }
    $flags['loader.any'] = [bool]@($loaders | Where-Object { $_.owner -notmatch '^Microsoft' }).Count
    $flags['reshade'] = [bool]@($loaders | Where-Object { $_.owner -match 'ReShade' }).Count
    $flags['renodx'] = [bool]@($mods | Where-Object { $_ -match 'RenoDX' }).Count
    $flags['luma'] = [bool]@($mods | Where-Object { $_ -match 'Luma' }).Count
    $flags['specialK'] = [bool]@($mods | Where-Object { $_ -match 'Special K' }).Count
    $flags['optiscaler'] = [bool]@($mods | Where-Object { $_ -match 'OptiScaler' }).Count
    $flags['hdrMod'] = ($flags['renodx'] -or $flags['luma'] -or $flags['specialK'])
    $flags['dxvk'] = [bool]@($loaders | Where-Object { $_.owner -eq 'DXVK' }).Count
    $flags['upscaler.dlss'] = $up.Contains('dlss')
    $flags['upscaler.fsr'] = $up.Contains('fsr')
    $flags['upscaler.xess'] = $up.Contains('xess')
    # Unity ships nvngx_dlss.dll with its NVIDIA module even when the game has no DLSS option: for Unity only PCGamingWiki counts (below)
    $flags['upscaler.dlssOnly'] = ($up.Contains('dlss') -and -not $up.Contains('fsr') -and -not $up.Contains('xess') -and $engine.family -ne 'unity')
    $flags['upscaler.dlssFg'] = ($up.Contains('dlss-fg') -and -not $up.Contains('fsr'))
    $flags['upscaler.ffxApi'] = $ffxApi
    # DLSS present and no driver-upgradable FSR 3.1: OptiScaler with the DLSS input gives FSR 4.1.2 (Unity: PCGamingWiki decides, below)
    $flags['upscaler.dlssNoFfxApi'] = ($up.Contains('dlss') -and -not $ffxApi -and $engine.family -ne 'unity')
    # no DLSS, only FSR 2 / 3.0 or XeSS: OptiScaler with that input (Unreal: only its XeSS input works, OptiScaler wiki)
    $flags['upscaler.oldFsrXessNoDlss'] = ((-not $up.Contains('dlss')) -and (-not $ffxApi) -and ($up.Contains('xess') -or ($up.Contains('fsr') -and $engine.family -ne 'unreal')))
    $flags['engine.unity'] = ($engine.family -eq 'unity')
    $flags['api.primaryDx11'] = ($apiPrimary -eq 'd3d11')
    $flags['ue.cvar.psoCache'] = ($cfg.Contains('ue.cvarsInExe') -and (@($cfg['ue.cvarsInExe']) -contains 'r.ShaderPipelineCache.Enabled'))
    $flags['ue.cvar.streamingPool'] = ($cfg.Contains('ue.cvarsInExe') -and (@($cfg['ue.cvarsInExe']) -contains 'r.Streaming.PoolSize'))
    $epicManDir = Join-Path $env:ProgramData 'Epic\EpicGamesLauncher\Data\Manifests'
    if ($dirLeaves -contains '.egstore') { if (-not $script:epicDirs) { $script:epicDirs = @(Get-ChildItem -LiteralPath $epicManDir -Filter '*.item' -File -ErrorAction SilentlyContinue | ForEach-Object { try { (([IO.File]::ReadAllText($_.FullName) | ConvertFrom-Json).InstallLocation).TrimEnd('\').ToLowerInvariant() } catch { } }) }; $flags['epic.notListed'] = ($script:epicDirs -notcontains $root.TrimEnd('\').ToLowerInvariant()) }
    $flags['reflex'] = $reflex; $flags['antiLag2'] = $antilag2
    # built-in Anti-Lag 2 without AMD's DLL (Unreal plugin compiled into the exe: Hell is Us, Mortal Shell II; settings keys:
    # Dead as Disco AntiLagMode=AMD_AntiLag2, Talos Reawakened bAmdAntiLag2) - such a game needs no fakenvapi
    if ($reflex -and -not $antilag2 -and $renderExe -and (Test-Path -LiteralPath $renderExe)) {
        $alh = Test-PbFileContains $renderExe @('AntiLag2', 'ANTILAG2', 'AMD_AntiLag2', 'IAntiLag2Module', 'bAmdAntiLag2')
        if (@($alh.Values | Where-Object { $_ }).Count) { $antilag2 = $true; $notes.Add('Anti-Lag 2 built into the exe (AMD plugin, no separate DLL)') | Out-Null }
    }
    if ($reflex -and -not $antilag2) { foreach ($gf in @($cfg['ue.gameUserSettings'])) { if ($gf -and (Test-Path -LiteralPath $gf) -and ((Read-PbText $gf).text -match '(?i)AntiLag2|AMD_?AntiLag')) { $antilag2 = $true } } }
    $flags['antiLag2'] = $antilag2
    $flags['reflexOnly'] = ($reflex -and -not $antilag2)
    $flags['api.vulkanOnly'] = ($apis.Count -eq 1 -and $apis.Contains('vulkan'))
    $flags['api.old'] = [bool]@($apis | Where-Object { $_ -in @('ddraw', 'd3d7', 'd3d8', 'glide') }).Count
    $flags['api.d3d9'] = $apis.Contains('d3d9'); $flags['api.d3d8'] = $apis.Contains('d3d8'); $flags['api.ddraw'] = ($apis.Contains('ddraw') -and -not $apis.Contains('d3d9'))
    $flags['api.dx11or12'] = ($apis.Contains('d3d11') -or $apis.Contains('d3d12'))
    $flags['playnite'] = [bool]$game.playnite
    $flags['tag.HDR'] = [bool]@($game.tags | Where-Object { $_ -eq 'HDR' }).Count
    $flags['tag.480'] = [bool]@($game.tags | Where-Object { $_ -match '^480 Hz' }).Count
    $flags['tag.coop'] = [bool]@($game.tags | Where-Object { $_ -match '^2 players' }).Count
    $flags['tag.ready'] = [bool]@($game.tags | Where-Object { $_ -match '^Ready' }).Count
    $flags['emulator'] = ($engine.family -like 'emulator-*')
    $flags['sdl2'] = [bool](Has 'sdl2.dll')
    $flags['hasSessions'] = [bool]$ses.Count
    $flags['engine.unreal'] = ($engine.family -eq 'unreal')
    $flags['api.dx12'] = $apis.Contains('d3d12'); $flags['api.vulkan'] = $apis.Contains('vulkan')
    $flags['api.dx11and12'] = ([bool]@($gameExes | Where-Object { $_.name -match '(?i)dx11' }).Count -and [bool]@($gameExes | Where-Object { $_.name -match '(?i)dx12' }).Count)
    $flags['ue.cvar.lumenHwrt'] = ($cfg.Contains('ue.cvarsInExe') -and (@($cfg['ue.cvarsInExe']) -contains 'r.Lumen.HardwareRayTracing'))
    $flags['steam.novid'] = ("$($game.steamAppId)" -ne '' -and "$(Get-SteamLaunchOptions $game.steamAppId)" -match '(^|\s)-novid')
    $flags['fpswatch.listed'] = [bool]($fpsWatchNames | Where-Object { $exeBases -contains $_ } | Select-Object -First 1)
    if ($engine.family -eq 'unreal') {
        $first = @($cfg['ue.engineIni'])
        if (-not $first.Count -and @($cfg['ue.userConfigDirs']).Count) { $first = @((Join-Path @($cfg['ue.userConfigDirs'])[0] 'Engine.ini')) }
        $cfg['ue.engineIniOrFirstDir'] = $first
    }
    $flags['source.autoexec'] = ($cfg.Contains('source.autoexec') -and [bool]@($cfg['source.autoexec']).Count)
    $flags['ue3.systemSettings'] = ($cfg.Contains('ue3.systemSettings') -and [bool]@($cfg['ue3.systemSettings']).Count)
    $rf = First 're2_fw_config.txt'; if (-not $rf) { $rf = First 're4_fw_config.txt' }
    if ($rf) { $cfg['reframework.config'] = $rf; $flags['reframework.menuOpen'] = -not ([IO.File]::ReadAllText($rf) -match '(?im)^\s*MenuOpen\s*=\s*false') }
    elseif ($dirLeaves -contains 'reframework') { $cfg['reframework.config'] = (Join-Path $root 're2_fw_config.txt'); $flags['reframework.menuOpen'] = $true }
    if ($cfg.Contains('localMsvcp140')) { $cfg['localMsvcp140Path'] = @((Join-Path $renderDir 'msvcp140.dll')) }
    $flags['renodx.unity'] = ($flags['renodx'] -and $engine.family -eq 'unity')
    # where the game was installed: C: (system) and D: (had bad blocks on 29 Nov) are flagged for a move
    $sysDriveRoot = [System.IO.Path]::GetPathRoot($env:SystemRoot)
    $flags['installOnC'] = [bool]($sysDriveRoot -and $root.StartsWith($sysDriveRoot, [System.StringComparison]::OrdinalIgnoreCase)); $flags['installOnD'] = $false
    # leftover test / safe-mode arguments in the owner's Steam launch options (Half-Life had -software -w 640 -h 480 -window -dev)
    $lopt = "$(Get-SteamLaunchOptions $game.steamAppId)"
    $susRx = '(?i)(?<![\w-])(-software|-soft|-sw|-safe|-safemode|-dev|-autoconfig|-nod3d9ex|-dxlevel\s+\d+|-w\s+\d+|-h\s+\d+|-width\s+\d+|-height\s+\d+|-window|-windowed|-startwindowed|-noborder|-gl|-d3d|-vulkan|-dx9|-dx11|-dx12|-force-d3d9|-force-d3d11|-force-opengl|-heapsize\s+\d+|-nojoy|-nosound|-nosync|-threads\s+\d+|\+mat_dxlevel\s+\d+|\+fps_max\s+\d+)(?![\w-])'
    $sus = @([regex]::Matches($lopt, $susRx) | ForEach-Object { $_.Value })
    $cfg['steam.launchOptions.current'] = $lopt
    $cfg['steam.suspiciousArgs'] = $sus
    $flags['steam.launchOptsSuspicious'] = [bool]$sus.Count
    # display values in launch options cannot follow the monitor mode (Source runs autoexec.cfg first, the launch options after it)
    $cfg['steam.displayArgs'] = @([regex]::Matches($lopt, '(?i)(?<![\w-])(\+fps_max\s+\d+|-refresh\s+\d+|-freq\s+\d+)(?![\w-])') | ForEach-Object { $_.Value })
    $flags['steam.launchDisplayValues'] = [bool]@($cfg['steam.displayArgs']).Count
    $flags['steam.argSoftware'] = ($lopt -match '(?i)(?<![\w-])-(software|soft|sw)(?![\w-])')
    if ($engine.family -eq 'goldsrc') {
        $gk = 'HKCU:\Software\Valve\Half-Life\Settings'
        $cfg['goldsrc.settingsKey'] = $gk
        $gp = Get-ItemProperty -LiteralPath $gk -ErrorAction SilentlyContinue
        $flags['goldsrc.softwareRenderer'] = ($gp -and "$($gp.EngineDLL)" -match '(?i)^sw\.dll$')
        $flags['goldsrc.windowed'] = ($gp -and "$($gp.ScreenWindowed)" -eq '1')
        $mod = 'valve'; if ($startArgs -match '(?i)-game\s+"?([^"\s]+)') { $mod = $Matches[1] }
        $uc = Join-Path (Join-Path $root $mod) 'userconfig.cfg'; $cfg['goldsrc.userconfig'] = @($uc)
        $flags['goldsrc.fpsSet'] = ((Test-Path -LiteralPath $uc) -and ([IO.File]::ReadAllText($uc) -match '(?im)^\s*fps_max\s'))
    }
    # Steam games with two or more launch options (appinfo.vdf) show a choice window at every start; the fix needs steam_appid.txt beside the exe
    if ($game.steamAppId) {
        $lo = Get-PbSteamLaunchOptions; $opts = @($lo["$($game.steamAppId)"])
        $cfg['steam.launchOptions'] = @($opts | ForEach-Object { ("$($_.Desc) | $($_.Exe) $($_.Args)").Trim() })
        $flags['steam.multiLaunch'] = ($opts.Count -ge 2)
        # the main exe: an option that is not a launcher / config tool / extra; the scan's own pick wins when it is one of the options
        $optExes = @($opts | Where-Object { $_.Exe -match '(?i)\.exe$' -and $_.Exe -notmatch '(?i)dowser|launcher|config|setup|winsetup|artbook|guide|tool|crash|redist' } | ForEach-Object { Join-Path $root ($_.Exe -replace '/', '\') } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -Unique | Sort-Object { if ($_ -match '64') { 0 } else { 1 } })   # 64-bit build first (Chaos Reborn lists Win32 first)
        $mainExe = $null; $explicit = [bool]@(@($game.actions) | Where-Object { $_ -and $_.Path }).Count
        if ($explicit -and $startExe -and ($optExes -contains $startExe)) { $mainExe = $startExe } elseif ($optExes.Count) { $mainExe = $optExes[0] }   # Steam's first real option, unless Playnite names the exe
        if (-not $mainExe) { $mainExe = $startExe }
        if ($mainExe) { $cfg['steam.mainExe'] = $mainExe; $at = Join-Path (Split-Path -Parent $mainExe) 'steam_appid.txt'; $cfg['steam.appidTxt'] = @($at); $flags['steam.appidTxtPresent'] = (Test-Path -LiteralPath $at) }
    }

    # ---- fixes found for this game by Watch-NewFixes.ps1 (fixwatch.json)
    $fwFile = Join-Path $PSScriptRoot 'fixwatch.json'
    if (-not $script:fixWatch -and (Test-Path -LiteralPath $fwFile)) { $script:fixWatch = Read-PbJson $fwFile }
    if ($script:fixWatch -and $script:fixWatch.games -and ($script:fixWatch.games.PSObject.Properties.Name -contains $game.id)) {
        foreach ($e in @($script:fixWatch.games.($game.id))) { if ($e.flag) { $flags[$e.flag] = $true } }
    }
    # ---- PCGamingWiki research: cached answers are always used; -Research fetches missing / older than 30 days (1 request per second)
    $pcgw = $null
    $cacheFile = Join-Path (Join-Path $PSScriptRoot 'research') ((Get-PbSafeName $game.id) + '.json')
    if ($Research) { try { $pcgw = Get-PbPcgwResearch -Id $game.id -Name $game.name -SteamAppId "$($game.steamAppId)" } catch { } }
    elseif (Test-Path -LiteralPath $cacheFile) { $pcgw = Read-PbJson $cacheFile }
    if ($pcgw -and $pcgw.found) {
        foreach ($kv in (Get-PbPcgwFlags $pcgw).GetEnumerator()) { $flags[$kv.Key] = [bool]$kv.Value }
        if (($flags['pcgw.crossplay'] -or $flags['pcgw.onlineOnly']) -and -not $flags['excluded']) { $flags['onlineCoop'] = $true; $flags['excluded'] = $true; $notes.Add('PCGamingWiki: online play with crossplay / online only - treated like anti-cheat games') | Out-Null }
        if ($flags['pcgw.anticheat'] -and -not $flags['antiCheat']) { $flags['antiCheat'] = $true; $flags['excluded'] = $true; $notes.Add("PCGamingWiki lists anti-cheat: $($pcgw.anticheat)") | Out-Null }
        if ($flags['pcgw.hdrNative']) { $flags['hdr.nativeHint'] = $true }
        # PCGamingWiki's API field tells which Direct3D the game really uses when the exe can load several (UE4 DX12-only games: INDIKA, Atomic Heart)
        $d3 = "$($pcgw.api.direct3d)"; if ($d3 -match '\b12\b' -and $d3 -notmatch '\b(9|10|11)\b' -and $startArgs -notmatch '(?i)-(dx11|d3d11)') { $apiPrimary = 'd3d12'; $flags['api.primaryDx11'] = $false }
        if ($engine.family -eq 'unity' -and $up.Contains('dlss') -and "$($pcgw.upscalingTech)" -match 'DLSS' -and "$($pcgw.upscalingTech)" -notmatch 'FSR|XeSS') { $flags['upscaler.dlssOnly'] = $true }
        if ($engine.family -eq 'unity' -and $up.Contains('dlss') -and "$($pcgw.upscalingTech)" -match 'DLSS' -and -not $ffxApi) { $flags['upscaler.dlssNoFfxApi'] = $true }
    }
    $prof = [ordered]@{
        schema     = 1
        id         = $game.id
        name       = $game.name
        scanned    = (Get-Date).ToString('s')
        scanSeconds = [math]::Round(((Get-Date) - $t0).TotalSeconds, 1)
        dir        = $root
        source     = $game.source
        playnite   = [ordered]@{ known = [bool]$game.playnite; tags = @($game.tags); actions = @($game.actions) }
        exe        = $startExe
        exeArgs    = $startArgs
        renderExe  = $renderExe
        exeVersion = $(if ($renderExe) { $v = Get-VerInfo $renderExe; if ($v) { "$($v.FileVersion)".Trim() } else { '' } } else { '' })
        bitness    = $bits
        engine     = $engine
        apis       = @($apis)
        apiPrimary = $apiPrimary
        store      = $store
        antiCheat  = @($ac)
        onlineRanked = $online
        bannable   = $ban
        loaders    = @($loaders)
        mods       = @($mods)
        offFiles   = @($offFiles | Select-Object -First 60)
        upscalers  = @($up)
        reflex     = $reflex
        antiLag2   = $antilag2
        steamLaunchOptions = (Get-SteamLaunchOptions $game.steamAppId)
        runAsAdmin = @($ra)
        launcher   = $launcher
        configs    = $cfg
        sessions   = [ordered]@{ count = $ses.Count; lastAvgFps = $(if ($ses.Count) { $ses[-1].avg_fps } else { $null }) }
        flags      = $flags
        pcgw       = $(if ($pcgw) { [ordered]@{ found = $pcgw.found; page = $pcgw.page; url = $pcgw.url; hdr = $pcgw.hdr; fps120 = $pcgw.fps120; fpsNotes = $pcgw.fpsNotes; fpsCoupledAbove = $pcgw.fpsCoupledAbove; localPlay = $pcgw.localPlay; localPlayers = $pcgw.localPlayers; german = $pcgw.german; anticheat = $pcgw.anticheat; essentialImprovements = @($pcgw.essentialImprovements); issuesFixed = @($pcgw.issuesFixed); fetched = $pcgw.fetched } } else { $null })
        notes      = @($notes)
        exeCount   = $exes.Count
        fileCount  = $files.Count
    }
    [pscustomobject]$prof
}

# ---------------------------------------------------------------- which games

$games = @()
if ($All) {
    $games = @(Get-PbGameList)
}
elseif ($Path) {
    $p = $Path.TrimEnd('\')
    $exe = $null
    if ($p -match '(?i)\.exe$') { $exe = $p; $p = Split-Path -Parent $p }
    $gl = @(Get-PbGameList)
    $known = @($gl | Where-Object { $_.dir -ieq $p -or $p.StartsWith($_.dir + '\', [StringComparison]::OrdinalIgnoreCase) })
    if ($known.Count) { $g = $known[0] } else { $g = [pscustomobject]@{ id = 'dir-' + (Get-PbHash $p); name = (Split-Path -Leaf $p); source = 'folder'; dir = $p; steamAppId = $null; playnite = $false; tags = @(); actions = @() } }
    if ($Id) { $g.id = $Id }; if ($Name) { $g.name = $Name }
    if ($exe) { $g | Add-Member -NotePropertyName exe -NotePropertyValue $exe -Force }
    $games = @($g)
}
else { Write-Host 'Give -Path <game folder or exe> or -All. Add -WhatIf to only show the result.'; return }

$index = New-Object System.Collections.ArrayList
$idxPath = Get-PbPath 'index'
$oldIndex = @(); if (Test-Path -LiteralPath $idxPath) { try { $oldIndex = @(Read-PbJson $idxPath) } catch { } }
$n = 0; $tStart = Get-Date
foreach ($g in $games) {
    $n++
    $pp = Get-PbProfilePath $g.id
    if ($OnlyNew -and (Test-Path -LiteralPath $pp)) { continue }
    if (-not $Quiet) { Write-Progress -Activity 'Scanning games' -Status "$n / $($games.Count): $($g.name)" -PercentComplete ([int](100 * $n / [math]::Max(1, $games.Count))) }
    $prof = $null
    try { $prof = Invoke-ScanOne $g } catch { Write-PbLog "scan failed for $($g.name) ($($g.dir)): $($_.Exception.Message)" 'scan'; continue }
    if ($WhatIfPreference) { $prof | ConvertTo-Json -Depth 8; continue }
    Write-PbJson $pp $prof
    [void]$index.Add([pscustomobject]@{ id = $prof.id; name = $prof.name; dir = $prof.dir; engine = $prof.engine.family; version = $prof.engine.version; api = $prof.apiPrimary; bits = $prof.bitness; store = $prof.store.kind; repack = $prof.store.repack; excluded = $prof.flags.excluded; file = (Split-Path -Leaf $pp); scanned = $prof.scanned })
}
if (-not $Quiet) { Write-Progress -Activity 'Scanning games' -Completed }
if (-not $WhatIfPreference -and $index.Count) {
    # merge with the old index (games scanned earlier stay listed)
    $merged = @{}
    foreach ($o in $oldIndex) { if ($o.id) { $merged[$o.id] = $o } }
    foreach ($o in $index) { $merged[$o.id] = $o }
    $allIdx = @($merged.GetEnumerator() | ForEach-Object { $_.Value } | Sort-Object -Property @{ Expression = { "$($_.name)" } })
    Write-PbJson $idxPath $allIdx
    $tsv = @("name`tengine`tversion`tapi`tbits`tstore`trepack`texcluded`tdir`tid") + @($allIdx | ForEach-Object { "$($_.name)`t$($_.engine)`t$($_.version)`t$($_.api)`t$($_.bits)`t$($_.store)`t$($_.repack)`t$($_.excluded)`t$($_.dir)`t$($_.id)" })
    [IO.File]::WriteAllLines((Join-Path (Split-Path -Parent $idxPath) 'index.tsv'), $tsv, (New-Object Text.UTF8Encoding($false)))
    Write-PbLog ("scan: {0} profiles written in {1:n0} s" -f $index.Count, ((Get-Date) - $tStart).TotalSeconds) 'scan'
    if (-not $Quiet) { Write-Host ("{0} profile(s) written to {1}" -f $index.Count, (Split-Path -Parent $idxPath)) }
}
