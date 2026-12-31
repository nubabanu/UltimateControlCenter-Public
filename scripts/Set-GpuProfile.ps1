# One-click switch for the graphics card tuning (Start menu > GameTools):
#   -Mode Stock  : AMD factory defaults (2624 MHz, 1200 mV, VRAM 2248, power 0 %, AMD fan curve with zero-RPM) and
#                  automatic restore PAUSED (gpu-stock.flag).
#   -Mode Quiet  : Quiet Efficiency (~260W ASIC: 2520/2350 MHz, 1055 mV, VRAM 2360, power -8 %, quiet fan curve + zero-RPM).
#                  Automatic restore keeps Quiet active across reboots/driver resets (gpu-quiet.flag).
#   -Mode Tuned  : Validated Max Overclock (347W ASIC: 2718/2500 MHz, 1075 mV, VRAM 2360, power +20 %, performance fan curve).
#                  Automatic restore keeps Max OC active.
#   -Mode Status : shows what is active right now.
param([ValidateSet('Stock', 'Quiet', 'Tuned', 'Status')][string]$Mode = 'Status', [switch]$NoWindow)
$gt = Split-Path -Parent $MyInvocation.MyCommand.Path
$flagStock = Join-Path $gt 'gpu-stock.flag'
$flagQuiet = Join-Path $gt 'gpu-quiet.flag'
$log = Join-Path $gt 'logs\tuning-check.log'
function Show([string]$text, [int]$icon) { $text; if (-not $NoWindow) { [void](New-Object -ComObject WScript.Shell).Popup($text, 8, 'GPU profile (GameTools)', $icon) } }
function Run-Restore([string[]]$a) { $o = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $gt 'Restore-GpuTuning.ps1') @a | Select-Object -Last 1; try { $o | ConvertFrom-Json } catch { [pscustomobject]@{ ok = $false; message = "$o" } } }
function Now { $g = (& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $gt 'Get-GpuTuning.ps1') -Json | Select-Object -Last 1) | ConvertFrom-Json; "max {0} MHz (min {1} MHz), {2} mV, VRAM {3} MHz, power {4:+0;-0;0} %, fan [{5}]" -f $g.maxClockMHz, $g.minClockMHz, $g.voltageMv, $g.vramMHz, $g.powerPercent, $g.fanCurve }
switch ($Mode) {
    'Stock' {
        Remove-Item -LiteralPath $flagQuiet -Force -ErrorAction SilentlyContinue
        Set-Content -LiteralPath $flagStock -Value "GPU on AMD defaults by the owner's choice since $((Get-Date).ToString('s')). Start menu > GPU - overclock (tuned) or GPU - quiet efficiency (~260W) switches back." -Encoding UTF8
        $r = Run-Restore @('-Defaults')
        Add-Content -LiteralPath $log -Value ("{0}  SWITCH: GPU -> stock (owner) - {1}" -f (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'), $r.message) -Encoding UTF8
        if ($r.ok) { Show "Graphics card is now on AMD's default settings:`n$(Now)`n`nThe automatic restore is paused (also after restarts) until you choose 'overclock' or 'quiet efficiency'." 64 }
        else { Show "Could not set the defaults: $($r.message)`nFallback: AMD Software > Performance > Tuning > Reset. The automatic restore stays paused." 48 }
    }
    'Quiet' {
        Remove-Item -LiteralPath $flagStock -Force -ErrorAction SilentlyContinue
        Set-Content -LiteralPath $flagQuiet -Value "GPU on Quiet Efficiency (~260W) by the owner's choice since $((Get-Date).ToString('s'))." -Encoding UTF8
        $r = Run-Restore @('-Profile', 'Quiet')
        Add-Content -LiteralPath $log -Value ("{0}  SWITCH: GPU -> quiet efficiency (~260W) (owner) - {1}" -f (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'), $r.message) -Encoding UTF8
        if ($r.ok) { Show "Graphics card Quiet Efficiency (~260W) profile is active:`n$(Now)`n`n~82W less heat & half the fan noise for ~96-97% 4K FPS. Automatic restore keeps this profile across restarts." 64 }
        else { Show "Could not write Quiet Efficiency profile: $($r.message)" 48 }
    }
    'Tuned' {
        Remove-Item -LiteralPath $flagStock -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $flagQuiet -Force -ErrorAction SilentlyContinue
        $r = Run-Restore @('-Profile', 'Validated')
        Add-Content -LiteralPath $log -Value ("{0}  SWITCH: GPU -> overclock (347W) (owner) - {1}" -f (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'), $r.message) -Encoding UTF8
        if ($r.ok) { Show "Graphics card Max Overclock (347W) is active again:`n$(Now)`n`nThe automatic restore is on." 64 }
        else { Show "Could not write the overclock: $($r.message)`nThe automatic check tries again every 30 minutes." 48 }
    }
    'Status' {
        $modeLabel = if (Test-Path -LiteralPath $flagStock) { 'Mode: STOCK by your choice (automatic restore paused).' }
                     elseif (Test-Path -LiteralPath $flagQuiet) { 'Mode: QUIET EFFICIENCY (~260W, automatic restore on).' }
                     else { 'Mode: MAX OVERCLOCK (347W, automatic restore on).' }
        Show ("GPU now: $(Now)`n$modeLabel") 64
    }
}
