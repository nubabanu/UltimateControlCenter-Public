# Pure decision checks. No RTSS profile, log, registry, or display writes.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
$scriptFile = Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts\Set-RtssCaps.ps1'
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($scriptFile, [ref]$null, [ref]$errors)
if ($errors.Count) { throw $errors[0] }
$names = @('Test-RtssDisplayMode','Test-RtssManagedLimit','Select-ModeName','Get-UniversalVrrCap',
    'Resolve-PerGameTarget','Resolve-GlobalCapForMode','Parse-ValidatedRows')
foreach ($node in $ast.EndBlock.Statements) {
    if ($node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -in $names) {
        . ([scriptblock]::Create($node.Extent.Text))
    }
}
$checks = 0
function Assert-Caps([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
    $script:checks++
}
function Get-ActiveMode { return @(3840,2160,$script:hz) }
function Get-RtssPrimaryRate { return $script:activeRate }
$hz = 64
$activeRate = 240
Assert-Caps (-not (Test-RtssDisplayMode (Select-ModeName (Get-ActiveMode)))) 'phantom auto mode'
Assert-Caps (-not (Test-RtssDisplayMode 'VRR_0064HZ')) 'literal task token'
$activeRate = 0
Assert-Caps (-not (Test-RtssDisplayMode 'VRR_64HZ')) 'unavailable active path'
$activeRate = 63.98
Assert-Caps (Test-RtssDisplayMode 'VRR_64HZ') 'genuine 64 Hz'
$hz = 240
Assert-Caps (-not (Test-RtssDisplayMode 'VRR_64HZ')) 'stale task token'
Assert-Caps (Test-RtssDisplayMode 'CUSTOM_64FPS') 'explicit fixed cap'
Assert-Caps ((Resolve-GlobalCapForMode 'CUSTOM_64FPS') -eq 64) 'explicit cap value'
Assert-Caps (Test-RtssDisplayMode 'VRR_144HZ') 'ordinary VRR'
$state = [pscustomobject]@{ Entries = @{ 'Global' = 64; 'A.exe.cfg' = 64; 'B.exe.cfg' = 230; 'Pinned.exe.cfg' = -1; 'Bad.exe.cfg' = '64' } }
$state | Add-Member ScriptMethod GetValue { param($Name,$Default,$Options) return $this.Entries[$Name] }
$state | Add-Member ScriptMethod GetValueKind { return [Microsoft.Win32.RegistryValueKind]::DWord }
$known = @(0,116,230,460)
Assert-Caps (Test-RtssManagedLimit $state 'Global' 64 $known) 'confirmed global'
Assert-Caps (Test-RtssManagedLimit $state 'a.exe.cfg' 64 $known) 'confirmed game'
Assert-Caps (-not (Test-RtssManagedLimit $state 'B.exe.cfg' 64 $known)) 'unrelated cap'
Assert-Caps (-not (Test-RtssManagedLimit $state 'Global' 230 $known)) 'user changed global'
Assert-Caps (-not (Test-RtssManagedLimit $state 'A.exe.cfg' 116 $known)) 'user changed to common preset'
Assert-Caps (-not (Test-RtssManagedLimit $state 'Pinned.exe.cfg' 230 $known)) 'pinned limit'
Assert-Caps (-not (Test-RtssManagedLimit $state 'Bad.exe.cfg' 64 $known)) 'malformed state'
Assert-Caps (-not (Test-RtssManagedLimit $null 'Global' 64 $known)) 'untracked value'
Assert-Caps (Test-RtssManagedLimit $null 'Global' 230 $known) 'legacy preset'
$state.Entries['A.exe.cfg'] = 0
Assert-Caps (Test-RtssManagedLimit $state 'A.exe.cfg' 0 $known) 'tracked uncapped'
Assert-Caps (-not (Test-RtssManagedLimit $state 'A.exe.cfg' 64 $known)) 'obsolete cap'
$ModeNames = @('4K240','FHD480','TV120')
$template = Join-Path (Split-Path -Parent $scriptFile) 'templates\rtss-caps.template.json'
$rows = Parse-ValidatedRows $template '4K240' 230
Assert-Caps ($rows.Count -ge 45) 'template'
Assert-Caps (@($rows | Where-Object { $_.Known -contains 518 }).Count -eq 0) 'no common-cap blanket'
Assert-Caps ((Resolve-PerGameTarget @{'4K240'=60;'TV120'=60;'FHD480'=60} 'VRR_165HZ' 158) -eq 60) 'fixed physics cap'
"$checks checks passed on PowerShell $($PSVersionTable.PSVersion)"
