<#
.SYNOPSIS
    Game Mode ON: closes a fixed list of background apps and remembers which ones it closed.

.DESCRIPTION
    Closes these apps if they are running in your Windows session:
      Hydra, Microsoft Copilot, WhatsApp, Widgets, Phone Link, Microsoft Teams, Samsung Magician,
      the Cloudflare WARP tray app (not its service), BitTorrent Web, OneDrive and the
      background updaters of Opera, Brave, Edge and Comet.
    It also pauses Windows Update downloads (system task GameTools-UpdatesPause).
    Each app is first asked politely to close (CloseMainWindow, or a plain close request for apps
    that only live in the tray). Whatever is still running after -GraceSeconds is ended by force.
    What was closed is written to gamemode-state.json (same folder) so that GameMode-Off.ps1 can
    start it again. Afterwards Match-GamesToDisplay.ps1 -Profile auto is run if it is in this folder.

    Never touched: Razer and Logitech software, Discord, Steam and all other game launchers,
    the browsers themselves, AMD software, RTSS, Lossless Scaling, Playnite, Claude, and Windows
    services (for example the WARP service). Apps that run with admin rights cannot be closed
    without admin rights; they are skipped and listed.

    Works in Windows PowerShell 5.1 and PowerShell 7. Needs no admin rights. Changes no settings.

.PARAMETER WhatIf
    Only shows what would happen. Closes nothing, writes nothing. The display tool is called with
    its own -WhatIf, which also writes nothing.

.PARAMETER GraceSeconds
    Seconds to wait after the polite close request before forcing (default 5).

.NOTES
    Undo: run GameMode-Off.ps1. To change the list, edit the $Apps table below.
#>
[CmdletBinding()]
param(
    [switch]$WhatIf,
    [ValidateRange(1, 30)][int]$GraceSeconds = 5,
    [Parameter(DontShow = $true)][string]$StatePath
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$ToolDir = $PSScriptRoot
if (-not $StatePath) { $StatePath = Join-Path $ToolDir 'gamemode-state.json' }
$DisplayTool = Join-Path $ToolDir 'Match-GamesToDisplay.ps1'

# ---------------------------------------------------------------------------------------------
# What may be closed.
#   Names        exact process names of the app
#   GenericNames names that are too common to trust on their own; only counted when the path fits
#   PathRegex    the executable path must match this (guards against look-alike names)
#   Primary      the process that is started again later (default: Names)
#   Restart      Path = start the recorded exe again, Aumid = start the Store app by its app id,
#                OnDemand = Windows starts it by itself when needed, None = nothing to restart
# ---------------------------------------------------------------------------------------------
$Apps = @(
    @{ App = 'Hydra'
       Names = @('Hydra.exe')
       PathRegex = '\\Hydra\\Hydra\.exe$'
       Restart = 'Path' }
    @{ App = 'Microsoft Copilot'
       Names = @('copilotapp.exe', 'copilotapphost.exe', 'copilotapp_proxy.exe')
       PathRegex = '\\Microsoft\\Copilot\\'
       Primary = @('copilotapp.exe')
       Restart = 'Path'; StartArgs = '--no-startup-window' }
    @{ App = 'WhatsApp'
       Names = @('WhatsApp.Root.exe', 'WhatsApp.exe')
       PathRegex = '\\WindowsApps\\5319275A\.WhatsAppDesktop_'
       Restart = 'Aumid'; Aumid = '5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App' }
    @{ App = 'Widgets'
       Names = @('Widgets.exe', 'WidgetService.exe', 'WidgetBoard.exe')
       PathRegex = '\\WindowsApps\\(MicrosoftWindows\.Client\.WebExperience_|Microsoft\.WidgetsPlatformRuntime_)'
       Restart = 'OnDemand' }
    @{ App = 'Phone Link'
       Names = @('PhoneExperienceHost.exe', 'YourPhone.exe', 'YourPhoneServer.exe')
       PathRegex = '\\WindowsApps\\Microsoft\.YourPhone_'
       Restart = 'Aumid'; Aumid = 'Microsoft.YourPhone_8wekyb3d8bbwe!App' }
    @{ App = 'Microsoft Teams'
       Names = @('ms-teams.exe', 'msteams.exe', 'Teams.exe')
       PathRegex = '\\WindowsApps\\(MSTeams_|MicrosoftTeams_)|\\Microsoft\\Teams\\'
       Restart = 'Path'
       AumidByPath = @{ '\\WindowsApps\\MSTeams_' = 'MSTeams_8wekyb3d8bbwe!MSTeams'
                        '\\WindowsApps\\MicrosoftTeams_' = 'MicrosoftTeams_8wekyb3d8bbwe!MicrosoftTeams' } }
    @{ App = 'Samsung Magician'
       Names = @('SamsungMagician.exe')
       PathRegex = '\\Samsung Magician\\'
       Restart = 'Path' }
    @{ App = 'Cloudflare WARP (tray app)'
       Names = @('Cloudflare WARP.exe')
       PathRegex = '\\Cloudflare WARP\\Cloudflare WARP\.exe$'
       Restart = 'Path' }
    @{ App = 'BitTorrent Web'
       Names = @('btweb.exe')
       GenericNames = @('helper.exe', 'update.exe')
       PathRegex = '\\BitTorrent Web\\'
       Primary = @('btweb.exe')
       Restart = 'Path'; StartArgs = '/MINIMIZED' }
    @{ App = 'OneDrive'
       Names = @('OneDrive.exe')
       PathRegex = '\\Microsoft[ \\]OneDrive\\OneDrive\.exe$'
       Restart = 'Path'; StartArgs = '/background' }
    @{ App = 'Browser updaters (Opera, Brave, Edge, Comet)'
       Names = @('opera_autoupdate.exe', 'browser_assistant.exe',
                 'BraveUpdate.exe', 'BraveUpdateBroker.exe', 'BraveUpdateCore.exe', 'BraveUpdateOnDemand.exe',
                 'MicrosoftEdgeUpdate.exe', 'MicrosoftEdgeUpdateBroker.exe', 'MicrosoftEdgeUpdateCore.exe',
                 'MicrosoftEdgeUpdateOnDemand.exe', 'CopilotUpdate.exe', 'PerplexityUpdate.exe')
       GenericNames = @('updater.exe')
       PathRegex = '\\(Opera[^\\]*|BraveSoftware|Microsoft\\EdgeUpdate|Perplexity)\\'
       Restart = 'None'
       SkipWhileInstalling = '(?i)(setup|installer)[^\\]*\.exe$' }
)

# Never close anything that looks like this, whatever the table above says.
$ProtectedNameRegex = '(?i)^(steam|steamwebhelper|steamservice|Discord|Playnite\.DesktopApp|Playnite\.FullscreenApp|RTSS|RTSSHooksLoader64|EncoderServer|LosslessScaling|claude|chrome|firefox|msedge|msedgewebview2|opera|brave|comet|vivaldi|explorer|warp-svc)\.exe$'
$ProtectedPathRegex = '(?i)\\(Razer|Logi|LGHUB|Discord|Steam|Epic Games|GOG Galaxy|Ubisoft|Electronic Arts|EA Games|Battle\.net|Riot Games|Rockstar Games|Playnite|RivaTuner Statistics Server|MSI Afterburner|Lossless Scaling|AMD|ATI Technologies|Claude|AnthropicClaude)[^\\]*\\'

function Test-Protected($proc) {
    if ($proc.Name -match $ProtectedNameRegex) { return $true }
    if ($proc.ExecutablePath -and ($proc.ExecutablePath -match $ProtectedPathRegex)) { return $true }
    return $false
}

function Get-PowerShellHost {
    $c = Get-Command pwsh.exe -ErrorAction SilentlyContinue
    if ($c) { return $c.Source }
    $self = (Get-Process -Id $PID).Path
    if ($self -match '(?i)\\(pwsh|powershell)\.exe$') { return $self }
    return (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe')
}

function Test-Alive($proc) {
    # still the same process (same id and same name)?
    $gp = Get-Process -Id $proc.ProcessId -ErrorAction SilentlyContinue
    if (-not $gp) { return $false }
    if ($gp.HasExited) { return $false }
    return (($gp.ProcessName + '.exe') -ieq $proc.Name)
}

# ---------------------------------------------------------------------------------------------
# 1. look at what is running in this Windows session
# ---------------------------------------------------------------------------------------------
$sessionId = (Get-Process -Id $PID).SessionId
$allProcs = @(Get-CimInstance -ClassName Win32_Process | Where-Object { $_.SessionId -eq $sessionId })
$everyProc = @(Get-CimInstance -ClassName Win32_Process)
# second safety net for -WhatIf: from here on, cmdlets that change things become no-ops
# (set only now, after the process list was read, so that loading the CIM module stays quiet)
if ($WhatIf) { $WhatIfPreference = $true }

$plan = @()          # one object per app that will be closed
$notRunning = @()
$skipped = @()       # "app: reason"

foreach ($def in $Apps) {
    $hits = @(); $noAccess = @()
    foreach ($p in $allProcs) {
        $isName = $def.Names -contains $p.Name
        $isGeneric = $def.ContainsKey('GenericNames') -and ($def.GenericNames -contains $p.Name)
        if (-not ($isName -or $isGeneric)) { continue }
        if (-not $p.ExecutablePath) {
            if ($isName) { $noAccess += $p }      # path not readable: runs with admin rights
            continue
        }
        if ($p.ExecutablePath -notmatch $def.PathRegex) { continue }
        $hits += $p
    }

    if ($hits.Count -eq 0 -and $noAccess.Count -eq 0) { $notRunning += $def.App; continue }
    if ($noAccess.Count -gt 0) {
        $skipped += ('{0}: runs with admin rights ({1} process(es)); cannot be closed without admin rights' -f $def.App, $noAccess.Count)
        continue
    }
    $bad = @($hits | Where-Object { Test-Protected $_ })
    if ($bad.Count -gt 0) {
        $skipped += ('{0}: matched the never-close list ({1}); left alone' -f $def.App, (($bad | ForEach-Object { $_.Name } | Select-Object -Unique) -join ', '))
        continue
    }
    if ($def.ContainsKey('SkipWhileInstalling')) {
        $busy = @($everyProc | Where-Object { $_.Name -match $def.SkipWhileInstalling -and $_.ExecutablePath -and ($_.ExecutablePath -match $def.PathRegex) })
        $busyNoPath = @($everyProc | Where-Object { $_.Name -match '(?i)^(MicrosoftEdgeUpdateSetup|BraveUpdateSetup|Opera.*installer|PerplexityUpdateSetup)' })
        if (($busy.Count + $busyNoPath.Count) -gt 0) {
            $skipped += ('{0}: a browser update is being installed right now; left alone' -f $def.App)
            continue
        }
    }

    # which process is started again later: a primary process whose parent is not part of the app
    $ids = @($hits | ForEach-Object { $_.ProcessId })
    $primaryNames = $def.Names
    if ($def.ContainsKey('Primary')) { $primaryNames = $def.Primary }
    $roots = @($hits | Where-Object { ($primaryNames -contains $_.Name) -and ($ids -notcontains $_.ParentProcessId) })
    if ($roots.Count -eq 0) { $roots = @($hits | Where-Object { $primaryNames -contains $_.Name }) }
    $restart = $def.Restart
    $path = $null; $aumid = $null; $startArgs = ''
    if ($roots.Count -gt 0) { $path = $roots[0].ExecutablePath }
    if ($def.ContainsKey('Aumid')) { $aumid = $def.Aumid }
    if ($def.ContainsKey('StartArgs')) { $startArgs = $def.StartArgs }
    if ($def.ContainsKey('AumidByPath') -and $path) {
        foreach ($rx in $def.AumidByPath.Keys) { if ($path -match $rx) { $aumid = $def.AumidByPath[$rx]; $restart = 'Aumid' } }
    }
    if (($restart -eq 'Path') -and (-not $path)) { $restart = 'None' }

    $plan += [pscustomobject]@{
        App = $def.App; Procs = $hits; Restart = $restart; Path = $path; Aumid = $aumid; StartArgs = $startArgs
        AllRoots = @($hits | Where-Object { $ids -notcontains $_.ParentProcessId })
        Forced = $false; Closed = $false; Left = 0
    }
}

# ---------------------------------------------------------------------------------------------
# 2. close: polite request first, force after the grace period
# ---------------------------------------------------------------------------------------------
if (-not $WhatIf -and $plan.Count -gt 0) {
    foreach ($item in $plan) {
        $asked = $false
        foreach ($p in $item.Procs) {
            $gp = Get-Process -Id $p.ProcessId -ErrorAction SilentlyContinue
            if (-not $gp) { continue }
            try {
                if ($gp.MainWindowHandle -ne [IntPtr]::Zero) { if ($gp.CloseMainWindow()) { $asked = $true } }
            } catch { }
        }
        if (-not $asked) {
            # tray-only apps have no main window: send a plain (not forced) close request instead
            foreach ($r in $item.AllRoots) {
                if (Test-Alive $r) { try { & taskkill.exe /PID $r.ProcessId 2>&1 | Out-Null } catch { } }
            }
        }
    }

    $deadline = (Get-Date).AddSeconds($GraceSeconds)
    while ((Get-Date) -lt $deadline) {
        $alive = 0
        foreach ($item in $plan) { foreach ($p in $item.Procs) { if (Test-Alive $p) { $alive++ } } }
        if ($alive -eq 0) { break }
        Start-Sleep -Milliseconds 250
    }

    foreach ($item in $plan) {
        foreach ($p in $item.Procs) {
            if (Test-Alive $p) {
                $item.Forced = $true
                try { Stop-Process -Id $p.ProcessId -Force -ErrorAction Stop } catch { }
            }
        }
    }
    $deadline = (Get-Date).AddSeconds(3)
    while ((Get-Date) -lt $deadline) {
        $alive = 0
        foreach ($item in $plan) { foreach ($p in $item.Procs) { if (Test-Alive $p) { $alive++ } } }
        if ($alive -eq 0) { break }
        Start-Sleep -Milliseconds 250
    }
    foreach ($item in $plan) {
        $item.Left = @($item.Procs | Where-Object { Test-Alive $_ }).Count
        $item.Closed = ($item.Left -eq 0)
    }
}

# ---------------------------------------------------------------------------------------------
# 2b. pause Windows Update downloads. Uses the system task 'GameTools-UpdatesPause' (made once with
#     admin rights). GameMode-Off.ps1 resumes at once; Windows resumes by itself after 12 hours.
# ---------------------------------------------------------------------------------------------
$updateNote = 'would pause Windows Update downloads'
if (-not $WhatIf) {
    $updateNote = 'pause task not available; Windows Update left as it is'
    try {
        $t = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\schtasks.exe') -ArgumentList '/Run', '/TN', 'GameTools-UpdatesPause' -WindowStyle Hidden -Wait -PassThru
        if ($t.ExitCode -eq 0) { $updateNote = 'Windows Update downloads paused (until Game Mode OFF, 12 hours at most)' }
    } catch { }
}

# ---------------------------------------------------------------------------------------------
# 3. remember what was closed (kept together with entries of an earlier run that were not restored yet)
# ---------------------------------------------------------------------------------------------
$stateNote = ''
if (-not $WhatIf) {
    $entries = @()
    if (Test-Path -LiteralPath $StatePath) {
        try {
            $old = Get-Content -LiteralPath $StatePath -Raw | ConvertFrom-Json
            if ($old -and ($old.PSObject.Properties.Name -contains 'closed') -and $old.closed) { $entries = @($old.closed) }
        } catch { $stateNote = 'old state file was not readable and was replaced' }
    }
    # keep only well-formed old entries
    $entries = @($entries | Where-Object { $_ -and ($_.PSObject.Properties.Name -contains 'app') })
    $known = @($entries | ForEach-Object { $_.app })
    foreach ($item in $plan) {
        if (-not $item.Closed) { continue }
        if ($known -contains $item.App) { continue }
        $entries += [pscustomobject][ordered]@{
            app       = $item.App
            restart   = $item.Restart
            path      = $item.Path
            arguments = $item.StartArgs
            aumid     = $item.Aumid
            processes = @($item.Procs | ForEach-Object { $_.Name } | Select-Object -Unique)
            forced    = $item.Forced
            closedAt  = (Get-Date).ToString('s')
        }
    }
    $state = [pscustomobject][ordered]@{ schema = 1; updated = (Get-Date).ToString('s'); closed = @($entries) }
    $json = $state | ConvertTo-Json -Depth 6
    try {
        [System.IO.File]::WriteAllText($StatePath, $json, (New-Object System.Text.UTF8Encoding($false)))
    } catch {
        # do not lose the information: show it, so the apps can be started by hand
        $stateNote = 'state file could not be written ({0}); closed apps: {1}' -f $_.Exception.Message, (($entries | ForEach-Object { $_.app }) -join ', ')
    }
}

# ---------------------------------------------------------------------------------------------
# 4. summary
# ---------------------------------------------------------------------------------------------
$title = 'Game Mode ON'
if ($WhatIf) { $title = 'Game Mode ON  (WhatIf: nothing is closed, nothing is written)' }
Write-Host ''
Write-Host $title -ForegroundColor Cyan
foreach ($item in $plan) {
    $n = $item.Procs.Count
    $back = switch ($item.Restart) { 'Path' { 'restart by path' } 'Aumid' { 'restart as Store app' } 'OnDemand' { 'Windows restarts it on demand' } default { 'no restart needed' } }
    if ($WhatIf) {
        Write-Host ('  would close   {0}  ({1} process(es); {2})' -f $item.App, $n, $back)
    } elseif ($item.Closed) {
        $how = 'closed'
        if ($item.Forced) { $how = 'closed (forced after {0} s)' -f $GraceSeconds }
        Write-Host ('  {0,-13} {1}  ({2} process(es); {3})' -f $how, $item.App, $n, $back)
    } else {
        Write-Host ('  NOT closed    {0}  ({1} of {2} process(es) still running)' -f $item.App, $item.Left, $n) -ForegroundColor Yellow
    }
}
foreach ($s in $skipped) { Write-Host ('  skipped       {0}' -f $s) -ForegroundColor Yellow }
if ($notRunning.Count -gt 0) { Write-Host ('  not running   {0}' -f ($notRunning -join ', ')) -ForegroundColor DarkGray }
if ($plan.Count -eq 0 -and $skipped.Count -eq 0) { Write-Host '  nothing to close' }
Write-Host ('  updates       {0}' -f $updateNote)
if (-not $WhatIf) {
    Write-Host ('  state file    {0}' -f $StatePath) -ForegroundColor DarkGray
    if ($stateNote) { Write-Host ('  note          {0}' -f $stateNote) -ForegroundColor Yellow }
}

# ---------------------------------------------------------------------------------------------
# 5. match the game settings to the display mode (separate tool in this folder, if present)
# ---------------------------------------------------------------------------------------------
if (Test-Path -LiteralPath $DisplayTool) {
    $psHost = Get-PowerShellHost
    # -NoBackup: no "<name>.bak-displaytool-original" copies on this automatic path (every change is in display-tool.log)
    $toolArgs = @('-NoLogo', '-NoProfile', '-File', $DisplayTool, '-Profile', 'auto', '-NoBackup')
    if ($WhatIf) { $toolArgs += '-WhatIf' }
    Write-Host ''
    Write-Host ('  display tool  Match-GamesToDisplay.ps1 -Profile auto{0}' -f $(if ($WhatIf) { ' -WhatIf' } else { '' })) -ForegroundColor Cyan
    try {
        & $psHost @toolArgs
        Write-Host ('  display tool  finished with exit code {0}' -f $LASTEXITCODE) -ForegroundColor DarkGray
    } catch {
        Write-Host ('  display tool  could not be started: {0}' -f $_.Exception.Message) -ForegroundColor Yellow
    }
} else {
    Write-Host '  display tool  Match-GamesToDisplay.ps1 not found in this folder; skipped' -ForegroundColor DarkGray
}

# ---------------------------------------------------------------------------------------------
# 6. Windows key blocked while the game runs (owner's choice 30 Nov 2026; Block-WinKey.ps1 ends itself
#    when GameMode-Off.ps1 stops it, when Playnite closes, after 12 h, or when an anti-cheat program runs)
# ---------------------------------------------------------------------------------------------
$WinKeyTool = Join-Path $PSScriptRoot 'Block-WinKey.ps1'
if (Test-Path -LiteralPath $WinKeyTool) {
    if ($WhatIf) { Write-Host '  Windows key   would be blocked while the game runs (Block-WinKey.ps1)' -ForegroundColor DarkGray }
    else {
        try {
            $wkPs = Join-Path $env:WINDIR 'Sysnative\WindowsPowerShell\v1.0\powershell.exe'
            if (-not (Test-Path -LiteralPath $wkPs)) { $wkPs = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe' }
            Start-Process -FilePath $wkPs -WindowStyle Hidden -ArgumentList @('-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $WinKeyTool + '"')) | Out-Null
            Write-Host '  Windows key   blocked while the game runs (Alt+Tab and Alt+F4 still work)' -ForegroundColor DarkGray
        } catch { Write-Host ('  Windows key   blocker could not be started: {0}' -f $_.Exception.Message) -ForegroundColor Yellow }
    }
}
Write-Host ''

# ---------------------------------------------------------------------------------------------
# 7. Ryzen 5 7600X 6-Core CPU Affinity Shield (pins launcher/CEF helpers to Core 5 [0xC00])
# ---------------------------------------------------------------------------------------------
$AffinityTool = Join-Path $PSScriptRoot 'Set-CpuAffinityShield.ps1'
if (Test-Path -LiteralPath $AffinityTool) {
    try {
        if ($WhatIf) { & $AffinityTool -Mode On -WhatIf }
        else { & $AffinityTool -Mode On }
    } catch { Write-Host ('  cpu shield    could not be set: {0}' -f $_.Exception.Message) -ForegroundColor Yellow }
}
Write-Host ''



# ---------------------------------------------------------------------------------------------
# 8. ASUS XG32UCWMG Hardware OLED Game Mode (UniformBrightness=0 1300-nit HDR, OuterDimming=0, LED=0)
# ---------------------------------------------------------------------------------------------
$OledTool = Join-Path $PSScriptRoot 'Set-OledMode.ps1'
if (Test-Path -LiteralPath $OledTool) {
    try {
        if ($WhatIf) { & $OledTool -Mode Game -WhatIf }
        else { & $OledTool -Mode Game -Async }
    } catch { Write-Host ('  oled ddc      could not be started: {0}' -f $_.Exception.Message) -ForegroundColor Yellow }
}

# ---------------------------------------------------------------------------------------------
# 9. Dark-Room Glossy-OLED Anti-Reflection Bias Lighting (15% warm 2700K ember glow)
# ---------------------------------------------------------------------------------------------
$LightTool = Join-Path $PSScriptRoot 'Set-DynamicLighting.ps1'
if (Test-Path -LiteralPath $LightTool) {
    try {
        if ($WhatIf) { & $LightTool -Mode Game -WhatIf }
        else { & $LightTool -Mode Game }
    } catch { Write-Host ('  oled lighting could not be set: {0}' -f $_.Exception.Message) -ForegroundColor Yellow }
}

# ---------------------------------------------------------------------------------------------
# 10. Multi-Controller Co-Op Auto-Wake (DS4Windows) & Sim-Rig Wheel/Shifter Cloaking (HidHide)
# ---------------------------------------------------------------------------------------------
$CoopTool = Join-Path $PSScriptRoot 'Sync-CoopControllers.ps1'
if (Test-Path -LiteralPath $CoopTool) {
    try {
        if ($WhatIf) { & $CoopTool -Phase GameStart -WhatIf }
        else { & $CoopTool -Phase GameStart }
    } catch { }
}

# ---------------------------------------------------------------------------------------------
# 11. Keep All Launchers, CEF WebHelpers, EdgeWebView2, Discord & Browsers Pinned to 7600X iGPU
# ---------------------------------------------------------------------------------------------
$iGpuTool = Join-Path $PSScriptRoot 'Sync-iGpuOffload.ps1'
if (Test-Path -LiteralPath $iGpuTool) {
    try {
        if ($WhatIf) { & $iGpuTool -Mode Apply -WhatIf }
        else { & $iGpuTool -Mode Apply }
    } catch { }
}
