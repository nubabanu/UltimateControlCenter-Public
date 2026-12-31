<#
Invoke-NewGames.ps1 - the daily Playbook run (scheduled task "GameTools-Playbook": at log-on and once a day).

  1. finds games installed since the last run (Playnite export / Steam / Epic / GOG / D:\Games, D:\Spiele) and scans them,
     including their PCGamingWiki page;
  2. new games: settings.json newGames.autoApply = true -> applies the "auto" and "auto-with-test" rules (Optimize-Game.ps1);
     false (the default) -> only a dry run, listed in newgames.md;
     a game installed on C: is flagged (move it with the store's own "Move" function); a non-store game on D: too;
  3. Watch-Updates.ps1 (game / driver updates), Watch-NewFixes.ps1 (new community fixes), Check-ToolUpdates.ps1 (weekly),
     Set-NewGameDrive.ps1 -Auto (K: below 150 GB free -> new games to D:, back at 200 GB), Learn-Results.ps1;
  4. runs the waiting start tests (Invoke-PlaybookTests.ps1) - only while nobody uses the PC - and learns from them;
  5. writes a short summary: daily\<date>.md.
Never starts anything that needs administrator rights, never clicks, never signs in.

  .\Invoke-NewGames.ps1 -WhatIf      # everything as a dry run
  .\Invoke-NewGames.ps1 -NoTests     # skip step 4
Works in Windows PowerShell 5.1 and PowerShell 7.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param([switch]$NoTests, [switch]$Quiet)
$ErrorActionPreference = 'Continue'
Import-Module (Join-Path $PSScriptRoot 'PlaybookCommon.psm1') -Force -DisableNameChecking
$DryRun = [bool]$WhatIfPreference
$S = Get-PbSettings
$lock = Join-Path $PSScriptRoot 'daily.lock'
if (Test-Path -LiteralPath $lock) {
    $old = 0; [void][int]::TryParse(([IO.File]::ReadAllText($lock)).Trim(), [ref]$old)
    if ($old -and (Get-Process -Id $old -ErrorAction SilentlyContinue)) { Write-PbLog "daily run skipped: another run (pid $old) is active" 'daily'; return }
}
if (-not $DryRun) { [IO.File]::WriteAllText($lock, "$PID") }
$sum = New-Object System.Collections.ArrayList
function Say([string]$t) { [void]$sum.Add($t); if (-not $Quiet) { Write-Host $t } }
function Run([string]$script, [hashtable]$a) {
    $p = Join-Path $PSScriptRoot $script
    try { $out = & $p @a -WhatIf:$DryRun 6>&1 2>&1 | Out-String; return $out } catch { return "error in ${script}: $($_.Exception.Message)" }
}
try {
    Say "# Playbook daily run $(Get-Date -Format 'yyyy-MM-dd HH:mm')$(if ($DryRun) { ' (dry run)' })"
    # ---- 1. new games
    $known = @{}; $knownDirs = @()
    foreach ($p in @(Get-PbAllProfiles)) { $known[$p.id] = 1; $knownDirs += "$($p.dir)".TrimEnd('\').ToLowerInvariant() }
    $new = @(Get-PbGameList | Where-Object { -not $known.ContainsKey($_.id) -and $knownDirs -notcontains "$($_.dir)".TrimEnd('\').ToLowerInvariant() })
    Say ''
    Say "## New games: $($new.Count)"
    $ng = New-Object System.Text.StringBuilder
    foreach ($g in $new) {
        Say "- $($g.name) ($($g.source)) in $($g.dir)"
        $osRootEsc = [regex]::Escape(($env:SystemDrive + '\'))
        if ($g.dir -match "^(?i)$osRootEsc") { Say "  - installed on $env:SystemDrive (system drive): move it with the store's own Move function (Steam: Properties > Installed files > Move; Epic: Manage > Move; GOG: Manage installation > Move)" }
        if ($DryRun) { continue }
        & (Join-Path $PSScriptRoot 'Scan-Game.ps1') -Path $g.dir -Id $g.id -Name $g.name -Research -Quiet
        if ($S.newGames.autoApply) {
            $lvl = 'auto-with-test'; if ($S.newGames.level) { $lvl = "$($S.newGames.level)" }
            $o = & (Join-Path $PSScriptRoot 'Optimize-Game.ps1') -Id $g.id -Level $lvl 6>&1 2>&1 | Out-String
            Say "  - applied (level $lvl); start test queued where needed"
        } else {
            $o = & (Join-Path $PSScriptRoot 'Optimize-Game.ps1') -Id $g.id -WhatIf 6>&1 2>&1 | Out-String
            Say '  - dry run only (settings.json newGames.autoApply = false): see newgames.md'
        }
        [void]$ng.AppendLine("## $($g.name) ($(Get-Date -Format 'yyyy-MM-dd'))"); [void]$ng.AppendLine('```'); [void]$ng.AppendLine($o.Trim()); [void]$ng.AppendLine('```')
    }
    if ($ng.Length -and -not $DryRun) { [IO.File]::AppendAllText((Join-Path $PSScriptRoot 'newgames.md'), $ng.ToString(), (New-Object Text.UTF8Encoding($false))) }

    # ---- 2. watches
    Say ''; Say '## Updates, fixes, tools, drive'
    Say ((Run 'Watch-Updates.ps1' @{ Quiet = $false }).Trim())
    Say ((Run 'Watch-NewFixes.ps1' @{}).Trim())
    $tu = Join-Path $PSScriptRoot 'tool-updates.json'
    if (-not (Test-Path -LiteralPath $tu) -or ((Get-Date) - (Get-Item -LiteralPath $tu).LastWriteTime).TotalDays -ge 7) { Say ((Run 'Check-ToolUpdates.ps1' @{}).Trim()) } else { Say 'tool check: done within the last 7 days (tool-updates.md)' }
    Say ((Run 'Set-NewGameDrive.ps1' @{ Auto = $true }).Trim())
    Say ((Run 'Learn-Results.ps1' @{}).Trim())

    # ---- system check: the default microphone must be a real microphone (it was "Stereomix (Realtek)" on 30 Nov)
    $ad = Join-Path (Split-Path -Parent $PSScriptRoot) 'Audio-Defaults.ps1'
    if (Test-Path -LiteralPath $ad) {
        try {
            $lines = @(& $ad 2>$null | ForEach-Object { "$_" })
            $bad = @($lines | Where-Object { $_ -match '^Recording\s' -and $_ -match '\b(default|communications)\b' -and $_ -match '(?i)stereo ?mix|what u hear|wave out|loopback|cable output' })
            if ($bad.Count) { Say ''; Say "WARNING: the default recording device is a loop-back device ($(($bad | ForEach-Object { ($_ -replace '^Recording\s+', '' -replace '\s{2,}', ' ').Trim() }) -join ' / ')). Fix: Audio-Defaults.ps1 -SetCapture '<name of your microphone>'" }
        } catch { }
    }

    # ---- 3. start tests while the PC is free
    if (-not $NoTests -and -not $DryRun -and $S.newGames.runTests) {
        $mins = 120; if ($S.newGames.testMinutes) { $mins = [int]$S.newGames.testMinutes }
        Say ''; Say "## Start tests (up to $mins minutes, only while nobody uses the PC)"
        Say ((& (Join-Path $PSScriptRoot 'Invoke-PlaybookTests.ps1') -Minutes $mins -Quiet 6>&1 2>&1 | Out-String).Trim())
        $tr = @(Read-PbJsonLines (Get-PbPath 'testResults') | Where-Object { $_.time -and ([datetime]$_.time) -gt (Get-Date).AddMinutes(-($mins + 5)) })
        foreach ($r in $tr) { Say "- $($r.game): $($r.result) $($r.category) - $($r.detail)" }
        Say ((Run 'Learn-Results.ps1' @{}).Trim())
    }
    # ---- open requests (for the main session / owner)
    $req = @(Read-PbJsonLines (Get-PbPath 'requests') | Where-Object { $_.status -eq 'open' })
    Say ''; Say "## Open requests: $($req.Count) (requests.jsonl: admin jobs, Playnite tags, display entries, packages, screen jobs)"
} finally {
    if (-not $DryRun) {
        $dd = Join-Path $PSScriptRoot 'daily'; New-Item -ItemType Directory -Force -Path $dd | Out-Null
        [IO.File]::WriteAllText((Join-Path $dd ((Get-Date -Format 'yyyy-MM-dd') + '.md')), ($sum -join "`r`n"), (New-Object Text.UTF8Encoding($false)))
        Remove-Item -LiteralPath $lock -ErrorAction SilentlyContinue
        Write-PbLog "daily run done: $(@($sum | Where-Object { $_ -like '- *' }).Count) lines" 'daily'
    }
}
