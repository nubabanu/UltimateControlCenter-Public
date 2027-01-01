# Synthetic Stock failure and recovery. No CIM, driver imports, powercfg or child processes.
# Run in a fresh PowerShell interpreter. All files are confined to a fresh temp directory.
$ErrorActionPreference = 'Stop'
if ('UccOd8Restore' -as [type]) { throw 'Use a fresh interpreter for this fixture.' }
$source = Join-Path $PSScriptRoot '..\scripts'
$tag = 'ucc-mock-gpu-' + [Guid]::NewGuid().ToString('N')
$sandbox = Join-Path ([IO.Path]::GetTempPath()) $tag
$restore = Join-Path $sandbox 'Restore-GpuTuning.ps1'
$select = Join-Path $sandbox 'Set-GpuProfile.ps1'
$check = Join-Path $sandbox 'Check-Tuning.ps1'
$hold = Join-Path $sandbox 'gpu-restore-paused.flag'
$stock = Join-Path $sandbox 'gpu-stock.flag'
$tuned = Join-Path $sandbox 'gpu-tuned.flag'
function Read-MockCard {
    param($ClassName,$ErrorAction)
    if ($ClassName -eq 'Win32_VideoController') {
        return [pscustomobject]@{Name='AMD Radeon RX 6950 XT'; PNPDeviceID='PCI\VEN_1002&DEV_73A5&TEST'
            DriverVersion='32.0.1234.1000'; Status='OK'; ConfigManagerErrorCode=0}
    }
    if ($ClassName -eq 'Win32_PhysicalMemory') {return [pscustomobject]@{ConfiguredClockSpeed=4800;PartNumber='Mock'}}
    throw 'Unexpected inventory request'
}
function Read-MockPlan {
    if ($args[0] -ne '/getactivescheme') { throw 'Unexpected power command' }
    'Power Scheme GUID: 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c (Mock)'
}
function Invoke-MockRestore {
    $i = [Array]::IndexOf($args, '-File')
    if ($i -lt 0 -or $args[$i+1] -ne $restore) { throw 'Unexpected external command' }
    $options = @{}
    for ($i += 2; $i -lt $args.Count; $i++) {
        $key = $args[$i].TrimStart('-')
        if ($key -eq 'Profile') { $options[$key] = $args[++$i] }
        else { $options[$key] = $true }
    }
    & $restore @options
}
function Assert-Recovery($ok,[string]$message) { if (-not $ok) { throw $message } }
$fake = @'
public static class UccOd8Restore {
    public const int N=120;
    public static bool Fail=true;
    public static int Writes=0;
    static int[] current=MakeTable();
    public static bool Open(){ return true; }
    public static void Close(){}
    public static int[] Current(){ return (int[])current.Clone(); }
    static int[] MakeTable(){
        var t=new int[N]; t[0]=2700; t[1]=500; t[8]=2200; t[37]=1200;
        for(int i=19;i<=27;i+=2){ t[i]=30+(i-19)*8; t[i+1]=20+(i-19)*9; }
        return t;
    }
    public static int[] Init(){
        var t=new int[4*N];
        t[0]=1; t[1]=500; t[2]=3000; t[3]=2400;
        t[4]=1; t[5]=500; t[6]=3000; t[7]=500;
        return t;
    }
    public static int Set(int[] ids,int[] values){
        Writes++;
        if (!Fail) for(int i=0;i<ids.Length;i++) current[ids[i]]=values[i];
        return 0;
    }
}
'@
[void][IO.Directory]::CreateDirectory($sandbox)
try {
    foreach ($path in @($restore,$select,$check)) {
        $text = [IO.File]::ReadAllText((Join-Path $source (Split-Path -Leaf $path)))
        if ($path -eq $restore) {
            $start = $text.IndexOf('using System; using System.Runtime.InteropServices;')
            $end = $text.IndexOf("'@", $start)
            if ($start -lt 0 -or $end -le $start) {throw 'Expected driver binding missing'}
            $text = $text.Substring(0,$start) + $fake + [Environment]::NewLine + $text.Substring($end)
        }
        $text = $text.Replace('powershell.exe','Invoke-MockRestore').Replace('Get-CimInstance','Read-MockCard').Replace('powercfg','Read-MockPlan')
        if ($text -match 'atiadl|DllImport|extern int|powershell\.exe|Get-CimInstance|powercfg') {throw 'Test isolation failed'}
        [IO.File]::WriteAllText($path,$text)
    }
    [IO.File]::WriteAllText($tuned,'prior preference')
    $status = & $select -Mode Status -NoWindow
    Assert-Recovery ($LASTEXITCODE -eq 0 -and -not (Test-Path $hold) -and [UccOd8Restore]::Writes -eq 0) "Status changed state. $status"
    $failure = & $select -Mode Stock -NoWindow
    Assert-Recovery ($LASTEXITCODE -ne 0 -and $failure -match 'Readback did not match' -and [UccOd8Restore]::Writes -eq 1) "Failed Stock not detected. $failure"
    Assert-Recovery ((Test-Path $hold) -and -not (Test-Path $stock) -and [IO.File]::ReadAllText($tuned) -eq 'prior preference') 'Stock failure changed selection or left tuning enabled.'
    $status = & $select -Mode Status -NoWindow
    Assert-Recovery ($LASTEXITCODE -eq 0 -and $status -match 'Recovery unconfirmed' -and (Test-Path $hold)) "Status lost the pause. $status"
    $run = & $check -Quiet
    Assert-Recovery ($LASTEXITCODE -ne 0 -and $run -match 'paused' -and $run -notmatch 'FIXED') "Scheduled check attempted a restore. $run"
    $run = & $restore -Profile Validated
    Assert-Recovery ($LASTEXITCODE -ne 0 -and $run -match 'paused') "Direct restore bypassed the pause. $run"
    $run = & $select -Mode Tuned -NoWindow -FromAutomation
    Assert-Recovery ($LASTEXITCODE -ne 0 -and $run -match 'paused' -and [UccOd8Restore]::Writes -eq 1) "Automation bypassed the pause. $run"
    $run = & $select -Mode Quiet -NoWindow
    Assert-Recovery ($LASTEXITCODE -ne 0 -and (Test-Path $hold)) "A failed manual selection cleared the pause. $run"
    [UccOd8Restore]::Fail = $false
    $run = & $select -Mode Stock -NoWindow
    Assert-Recovery ($LASTEXITCODE -eq 0 -and -not (Test-Path $hold) -and (Test-Path $stock) -and -not (Test-Path $tuned) -and [UccOd8Restore]::Current()[0] -eq 2400) "Verified Stock selection failed. $run"
    # A scheduled return to Stock must resolve the temporary pause it created.
    # An unconfirmed request from a previous run still requires a manual decision.
    [IO.File]::Delete($stock)
    [IO.File]::WriteAllText($tuned,'prior preference')
    [void][UccOd8Restore]::Set([int[]]@(0),[int[]]@(2700))
    $run = & $select -Mode Stock -NoWindow -FromAutomation
    Assert-Recovery ($LASTEXITCODE -eq 0 -and -not (Test-Path $hold) -and (Test-Path $stock) -and -not (Test-Path $tuned) -and [UccOd8Restore]::Current()[0] -eq 2400) "Verified automatic Stock recovery left a pending pause. $run"
    $status = & $select -Mode Status -NoWindow
    Assert-Recovery ($status -match 'paused by the Stock selection' -and $status -notmatch 'unconfirmed') "Verified preference was lost. $status"
    [IO.File]::WriteAllText($hold,'prior pause')
    $writes = [UccOd8Restore]::Writes
    $run = & $select -Mode Stock -NoWindow -FromAutomation
    Assert-Recovery ($LASTEXITCODE -ne 0 -and [IO.File]::ReadAllText($hold) -eq 'prior pause' -and [UccOd8Restore]::Writes -eq $writes) "An automated switch overrode a pre-existing pause. $run"
    'PASS synthetic GPU recovery'
} finally {
    $resolved = (Resolve-Path -LiteralPath $sandbox).Path
    $expected = [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) $tag))
    if ($resolved -eq $expected -and (Split-Path -Leaf $resolved) -eq $tag -and $tag -match '^ucc-mock-gpu-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
