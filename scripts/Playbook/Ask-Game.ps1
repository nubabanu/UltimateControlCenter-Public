<#
Ask-Game.ps1 - "Game check" before buying or installing a game: a short HTML page with what to expect on THIS PC
(RX 6950 XT, Ryzen 5 7600X, 4K 240 Hz / 1080p 480 Hz OLED, ray tracing always off).

It reads the game's PCGamingWiki page (public API) and the RenoDX / Luma / OptiScaler lists and shows:
engine and graphics API, expected performance class (a rule of thumb from the engine), the HDR route (native > RenoDX / Luma >
Special K > Windows Auto HDR), 480 Hz suitability, local 2-player, anti-cheat, essential fixes / mods, controller support,
German language. The page is saved in Documents\GameTools\GameCheck\ and opened in the browser.

  .\Ask-Game.ps1 -Name "Hades II"
  .\Ask-Game.ps1 -Name "Hades II" -SteamAppId 1145350 -NoOpen
  .\Ask-Game.ps1 -Prompt            # asks for the name in a small window (used by the Start-menu shortcut "Game check")
Works in Windows PowerShell 5.1 and PowerShell 7. Changes nothing on the PC except the page it writes.
#>
param([string]$Name, [string]$SteamAppId, [switch]$Prompt, [switch]$NoOpen)
$ErrorActionPreference = 'Continue'
Import-Module (Join-Path $PSScriptRoot 'PlaybookCommon.psm1') -Force -DisableNameChecking
if ($Prompt -and -not $Name) {
    Add-Type -AssemblyName Microsoft.VisualBasic
    $Name = [Microsoft.VisualBasic.Interaction]::InputBox('Which game? (name as in the store)', 'Game check', '')
}
if (-not $Name) { Write-Host 'Give -Name "<game>".'; return }
$outDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'GameCheck'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$r = Get-PbPcgwResearch -Id ('ask-' + (Get-PbSafeName $Name)) -Name $Name -SteamAppId $SteamAppId -MaxAgeDays 7

# community lists (cached one day in research\lists)
$ld = Join-Path (Join-Path $PSScriptRoot 'research') 'lists'; New-Item -ItemType Directory -Force -Path $ld | Out-Null
function Get-List([string]$file, [string]$url) {
    $p = Join-Path $ld $file
    if ((Test-Path -LiteralPath $p) -and ((Get-Date) - (Get-Item -LiteralPath $p).LastWriteTime).TotalHours -lt 24) { return [IO.File]::ReadAllText($p) }
    try { $t = "$(Invoke-PbWeb $url)"; [IO.File]::WriteAllText($p, $t, (New-Object Text.UTF8Encoding($false))); return $t } catch { return '' }
}
$key = Get-PbNorm ($(if ($r.found) { $r.page } else { $Name }))
function Find-InList([string]$md, [string]$okPattern, [string]$badPattern) {
    foreach ($l in ($md -split "`n")) {
        if ($l -notmatch '^\s*\|') { continue }
        $cells = @($l.Trim().Trim('|') -split '\|'); if ($cells.Count -lt 2) { continue }
        $n = ($cells[0] -replace '\[([^\]]*)\]\([^)]*\)', '$1' -replace '<[^>]+>', ' ' -replace '[*_`]', '').Trim()
        if ((Get-PbNorm $n) -ne $key) { continue }
        $rest = ($cells[1..($cells.Count - 1)] -join '|')
        if ($badPattern -and $rest -match $badPattern) { return "listed, but not finished ($(([regex]::Match($rest, $badPattern)).Value))" }
        return 'listed as working'
    }
    $null
}
$renodx = Find-InList (Get-List 'renodx-mods.md' 'https://raw.githubusercontent.com/wiki/clshortfuse/renodx/Mods.md') '' '(?i)wip|:construction:|:x:|broken|🚧|❌'
$luma = Find-InList (Get-List 'luma-home.md' 'https://raw.githubusercontent.com/wiki/Filoppi/Luma-Framework/Home.md') '' '(?i):construction:|:x:|🚧|❌'
$opti = Find-InList (Get-List 'optiscaler-compat.md' 'https://raw.githubusercontent.com/wiki/optiscaler/OptiScaler/Compatibility-List.md') '' '(?i)not working|:x:|❌'

# ---- judgments (rules of thumb, written plainly)
$eng = (@($r.engines) -join ', '); $engL = $eng.ToLowerInvariant()
$perf = 'unknown engine: look at the PCGamingWiki page / benchmarks'
if ($engL -match 'unreal engine 5') { $perf = 'HEAVY: Unreal Engine 5. Expect roughly 60-100 fps at 4K with the game''s upscaler (TSR / FSR) on Quality; Lumen runs in software, hardware ray tracing stays off. Shader warm-up at the first start.' }
elseif ($engL -match 'unreal engine 4') { $perf = 'GOOD: Unreal Engine 4. Usually 100-200 fps at 4K on this PC; the Playbook sharpens its TAA and removes motion blur.' }
elseif ($engL -match 'unreal engine 3|unreal engine 2|source|id tech [1-4]|goldsrc|gamebryo|build') { $perf = 'VERY FAST: older engine, hundreds of fps; a 480 Hz candidate if the game is fast-paced.' }
elseif ($engL -match 'unity') { $perf = 'USUALLY FINE: Unity. Depends on the game; most run well above 120 fps at 4K, big 3D Unity games less.' }
elseif ($engL -match 're engine') { $perf = 'GOOD: RE Engine, 100+ fps at 4K without ray tracing.' }
elseif ($engL -match 'id tech [5-8]') { $perf = 'VERY GOOD: modern id Tech (Vulkan), 150+ fps at 4K.' }
elseif ($engL -match 'frostbite|northlight|redengine|decima|snowdrop|anvil|dunia|cryengine') { $perf = 'HEAVY: large modern engine; plan on the game''s upscaler at 4K, ray tracing off.' }
elseif ($engL -match 'gamemaker|godot|rpg maker|ren''py|xna|fna|monogame|construct|clickteam') { $perf = 'LIGHT: 2D / small engine, runs at any setting (often a fixed resolution scaled up).' }
$api = @(); if ($r.api.direct3d) { $api += "Direct3D $($r.api.direct3d)" }; if ($r.api.vulkan) { $api += "Vulkan $($r.api.vulkan)" }; if ($r.api.opengl) { $api += "OpenGL $($r.api.opengl)" }
$hdr = 'Windows Auto HDR only (no native HDR, no mod listed) - the owner decides per game'
if ("$($r.hdr)" -match '^(true|always on)') { $hdr = 'NATIVE HDR (best route; the Playnite tag "HDR" switches Windows HDR on)' }
elseif ($renodx -eq 'listed as working') { $hdr = 'RenoDX HDR mod listed as working (second-best route)' }
elseif ($luma -eq 'listed as working') { $hdr = 'Luma HDR mod listed as working (second-best route)' }
elseif ("$($r.api.direct3d)" -match '11|12') { $hdr = 'Special K HDR possible (DX11/12, genuine store copy only, licence needs the owner once); else Windows Auto HDR' }
$hz = 'Play it in 4K 240 Hz.'
if ($engL -match 'unreal engine 5|frostbite|northlight|redengine|decima|snowdrop') { $hz = 'Play it in 4K 240 Hz: a heavy engine does not reach 300+ fps.' }
elseif ($r.fastGenre -and "$($r.fps120)" -eq 'true') { $hz = 'GOOD 480 Hz candidate: fast genre and high frame rates supported (tag "480 Hz" after install).' }
elseif ($r.fastGenre) { $hz = "Fast genre, but high frame rate is '$($r.fps120)' on PCGamingWiki - check the notes before using 480 Hz." }
$coup = ''; if ($r.fpsCoupled) { $coup = "Frame rate is tied to game speed / physics$(if ($r.fpsCoupledAbove) { " above $($r.fpsCoupledAbove) fps" }): a safety cap will be set." }
$local = 'no local multiplayer listed'; if ("$($r.localPlay)" -match '^(true|hackable)') { $local = "local play: $($r.localPlay), up to $($r.localPlayers) players ($($r.localModes))" }
$ac = 'none listed'; if ("$($r.anticheat)" -match '\S') { $ac = "$($r.anticheat) - the Playbook never modifies such games" }
$ger = 'not listed'; if ($r.german) { $ger = "interface $($r.german.interface), audio $($r.german.audio), subtitles $($r.german.subtitles)" }
function Enc([string]$t) { [System.Net.WebUtility]::HtmlEncode($t) }
$ess = if (@($r.essentialImprovements).Count) { '<ul>' + ((@($r.essentialImprovements) | ForEach-Object { '<li>' + (Enc ($_ -replace '\[(https?://\S+) ([^\]]+)\]', '$2' -replace '[=\[\]]', '')) + '</li>' }) -join '') + '</ul>' } else { '<p>none listed</p>' }
$links = if (@($r.essentialLinks).Count) { '<ul>' + ((@($r.essentialLinks) | ForEach-Object { "<li><a href=""$(Enc $_)"">$(Enc $_)</a></li>" }) -join '') + '</ul>' } else { '' }
$title = $(if ($r.found) { $r.page } else { $Name })
$html = @"
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>Game check: $(Enc $title)</title>
<style>
:root{--bg:#f7f7f5;--fg:#1c1c1c;--muted:#5f5f5f;--card:#fff;--line:#ddd;--accent:#1f5fae}
@media (prefers-color-scheme: dark){:root{--bg:#161616;--fg:#eaeaea;--muted:#a8a8a8;--card:#202020;--line:#333;--accent:#7fb0ff}}
body{background:var(--bg);color:var(--fg);font:15px/1.5 "Segoe UI",system-ui,sans-serif;margin:0;padding:24px 16px}
main{max-width:860px;margin:0 auto}h1{font-size:24px;margin:0 0 4px}p.sub{color:var(--muted);margin:0 0 20px}
table{width:100%;border-collapse:collapse;background:var(--card);border:1px solid var(--line);border-radius:8px;overflow:hidden}
td{padding:10px 12px;border-top:1px solid var(--line);vertical-align:top}tr:first-child td{border-top:0}td:first-child{width:180px;color:var(--muted)}
a{color:var(--accent)}h2{font-size:17px;margin:24px 0 8px}
</style></head><body><main>
<h1>Game check: $(Enc $title)</h1>
<p class="sub">Made $(Get-Date -Format 'yyyy-MM-dd HH:mm') for this PC (RX 6950 XT, Ryzen 5 7600X, 4K 240 Hz / 1080p 480 Hz). $(if ($r.found) { "Source: <a href=""$(Enc $r.url)"">PCGamingWiki</a> (matched by $(Enc $r.matchedBy))." } else { 'No PCGamingWiki page found for this name: try the exact store name or -SteamAppId.' })</p>
<table>
<tr><td>Engine / API</td><td>$(Enc $(if ($eng) { $eng } else { 'not listed' })); $(Enc ($api -join ', '))</td></tr>
<tr><td>Expected performance</td><td>$(Enc $perf)</td></tr>
<tr><td>HDR route</td><td>$(Enc $hdr)</td></tr>
<tr><td>480 Hz</td><td>$(Enc $hz) $(Enc $coup)</td></tr>
<tr><td>Upscalers</td><td>$(Enc "$($r.upscalingTech) $($r.upscaling)")$(if ($opti) { ' - OptiScaler: ' + (Enc $opti) })</td></tr>
<tr><td>Ray tracing</td><td>$(Enc "$($r.rayTracing)") (stays off on this PC)</td></tr>
<tr><td>Local 2-player</td><td>$(Enc $local)</td></tr>
<tr><td>Anti-cheat</td><td>$(Enc $ac)</td></tr>
<tr><td>Controller</td><td>$(Enc "support: $($r.controller); full controller: $($r.fullController)")</td></tr>
<tr><td>German</td><td>$(Enc $ger)</td></tr>
<tr><td>Genres</td><td>$(Enc (@($r.genres) -join ', '))</td></tr>
</table>
<h2>Essential improvements (PCGamingWiki)</h2>$ess$links
<h2>Known issues fixed on PCGamingWiki</h2>$(if (@($r.issuesFixed).Count) { '<ul>' + ((@($r.issuesFixed) | ForEach-Object { '<li>' + (Enc $_) + '</li>' }) -join '') + '</ul>' } else { '<p>none listed</p>' })
<p class="sub">After installing, the Playbook (daily task) scans the game, applies the safe fixes and start-tests them by itself.</p>
</main></body></html>
"@
$out = Join-Path $outDir ((Get-PbSafeName $title) + '.html')
[IO.File]::WriteAllText($out, $html, (New-Object Text.UTF8Encoding($false)))
Write-Host "Game check written: $out"
if (-not $NoOpen) { Start-Process $out }
