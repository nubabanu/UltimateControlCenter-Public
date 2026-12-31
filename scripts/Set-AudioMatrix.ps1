<#
.SYNOPSIS
    1-Click Multi-Device Audio Matrix Controller for all 4 outputs on this PC:
      - Headphone 1 : beyerdynamic MMX 330 PRO (Rear Motherboard Jack -> Lautsprecher Realtek(R) Audio, 7.1 HeSuVi)
      - Headphone 2 : Second Headset (Razer USB Sound Card)
      - Speakers    : Logitech Speakers (Front PC Case Jack -> Realtek HD Audio 2nd output / Kopfhörer)
      - Living Room : 48" LG C1 OLED TV (LG TV SSCR2 HDMI 2.1)

.PARAMETER Mode
      - SoloHeadphone1         : Headphone 1 (MMX 330 PRO) only
      - SoloSpeakers           : Logitech Speakers only (opens Realtek Audio Console if Front/Rear split is not toggled yet)
      - DualHeadphonesSame     : Both Headphones hear the SAME game/movie audio together (~20 ms WASAPI sync)
      - DualHeadphonesSplit    : Both Headphones hear DIFFERENT audio in Nucleus Co-Op (Player 1 -> MMX 330 PRO, Player 2 -> Razer USB)
      - SpeakersPlusHeadphones : Logitech Speakers + Both Headphones all play together
      - TvPlusSpeakers         : 48" LG OLED TV + Logitech Speakers play together (Room Surround Cinema)
      - AllTogether            : Both Headphones + Logitech Speakers + 48" LG TV all play together
      - NucleusDeskAndTv       : Nucleus Co-Op Split Audio -> Player 1 on MMX 330 PRO, Player 2 on 48" LG OLED TV
      - Status                 : Prints active default audio device, active mirrors, and Nucleus Co-Op per-player mapping
#>
param(
    [ValidateSet(
        'SoloHeadphone1',
        'SoloSpeakers',
        'DualHeadphonesSame',
        'DualHeadphonesSplit',
        'SpeakersPlusHeadphones',
        'TvPlusSpeakers',
        'AllTogether',
        'NucleusDeskAndTv',
        'Status'
    )]
    [string]$Mode = 'Status',
    [switch]$NoPopup
)

$ErrorActionPreference = 'Stop'
$gtDir     = $PSScriptRoot
$audioTool = Join-Path $gtDir 'Audio-Defaults.ps1'
$routerPs1 = Join-Path $gtDir 'Start-MultiAudioRouter.ps1'
$naudioDll = Join-Path $gtDir 'lib\NAudio.dll'
$psExe     = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

if (-not (Test-Path -LiteralPath $naudioDll)) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $naudioDll) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "lib\NAudio.dll") -Destination $naudioDll -Force
}
Add-Type -Path $naudioDll -ErrorAction SilentlyContinue

if (-not ('GameTools.RealtekMultiStream' -as [type])) {
    try {
        Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace GameTools
{
    public static class RealtekMultiStream
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hMod, string procName);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int DllGetClassObjectDel(ref Guid clsid, ref Guid iid, out IntPtr ppv);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateInstanceDel(IntPtr thisPtr, IntPtr pUnkOuter, ref Guid riid, out IntPtr ppv);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int QueryInterfaceDel(IntPtr thisPtr, ref Guid riid, out IntPtr ppv);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint ReleaseDel(IntPtr thisPtr);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int InitDel(IntPtr thisPtr, out uint res);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetPBMultistreamDel(IntPtr thisPtr, out uint enabled);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetPBMultistreamDel(IntPtr thisPtr, uint enabled);

        private static T Slot<T>(IntPtr comObj, int index) where T : class
        {
            IntPtr vtbl = Marshal.ReadIntPtr(comObj);
            IntPtr fn = Marshal.ReadIntPtr(vtbl, index * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
        }

        // Returns: 1 = already enabled, 2 = transitioned 0 -> 1, 0 = unavailable
        public static int EnsureEnabled()
        {
            try
            {
                string repo = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"DriverStore\FileRepository");
                if (!Directory.Exists(repo)) return 0;
                string dllPath = Directory.GetDirectories(repo, "realtekservice.inf_*")
                    .OrderByDescending(Directory.GetLastWriteTimeUtc)
                    .Select(d => Path.Combine(d, "RtCOM64.dll"))
                    .FirstOrDefault(File.Exists);
                if (string.IsNullOrEmpty(dllPath)) return 0;

                IntPtr hMod = LoadLibrary(dllPath);
                if (hMod == IntPtr.Zero) return 0;
                IntPtr pGetCls = GetProcAddress(hMod, "DllGetClassObject");
                if (pGetCls == IntPtr.Zero) return 0;

                DllGetClassObjectDel getCls = (DllGetClassObjectDel)Marshal.GetDelegateForFunctionPointer(pGetCls, typeof(DllGetClassObjectDel));
                Guid clsidPropSet = new Guid("c6606ca5-2108-4caf-8e52-1953f2dbf716");
                Guid iidClassFactory = new Guid("00000001-0000-0000-C000-000000000046");
                Guid iidPropSet = new Guid("cf743829-4c33-457d-82cb-a00de3308cd5");
                Guid iid20179 = new Guid("88d64301-7aca-4950-a7f2-876cbaa5db87");

                IntPtr pFactory = IntPtr.Zero;
                if (getCls(ref clsidPropSet, ref iidClassFactory, out pFactory) != 0 || pFactory == IntPtr.Zero) return 0;
                IntPtr pPropSet = IntPtr.Zero;
                IntPtr p20179 = IntPtr.Zero;
                try
                {
                    if (Slot<CreateInstanceDel>(pFactory, 3)(pFactory, IntPtr.Zero, ref iidPropSet, out pPropSet) != 0 || pPropSet == IntPtr.Zero) return 0;
                    uint initRes = 0;
                    Slot<InitDel>(pPropSet, 8)(pPropSet, out initRes);
                    if (Slot<QueryInterfaceDel>(pPropSet, 0)(pPropSet, ref iid20179, out p20179) != 0 || p20179 == IntPtr.Zero) return 0;

                    uint cur = 0;
                    Slot<GetPBMultistreamDel>(p20179, 7)(p20179, out cur);
                    if (cur != 0) return 1;

                    if (Slot<SetPBMultistreamDel>(p20179, 8)(p20179, 1) == 0) return 2;
                    return 0;
                }
                finally
                {
                    if (p20179 != IntPtr.Zero) Slot<ReleaseDel>(p20179, 2)(p20179);
                    if (pPropSet != IntPtr.Zero) Slot<ReleaseDel>(pPropSet, 2)(pPropSet);
                    if (pFactory != IntPtr.Zero) Slot<ReleaseDel>(pFactory, 2)(pFactory);
                }
            }
            catch { return 0; }
        }
    }
}
"@
    } catch {}
}

function Ensure-RealtekFrontRearSplit {
    try {
        $msState = [GameTools.RealtekMultiStream]::EnsureEnabled()
        if ($msState -eq 2) {
            Start-Sleep -Milliseconds 1300
            $rear = Find-Endpoint @('Lautsprecher \(Realtek')
            if ($rear -and $rear.AudioEndpointVolume.MasterVolumeLevelScalar -gt 0.50) {
                $rear.AudioEndpointVolume.MasterVolumeLevelScalar = 0.40
            }
        }
    } catch {}
}

function Ensure-SpeakerAudible($Device) {
    if ($null -eq $Device) { return }
    try {
        $Device.AudioEndpointVolume.Mute = $false
        if ($Device.AudioEndpointVolume.MasterVolumeLevelScalar -lt 0.15) {
            $Device.AudioEndpointVolume.MasterVolumeLevelScalar = 0.65
        }
    } catch {}
}

Ensure-RealtekFrontRearSplit

function Get-ActiveEndpoints {
    $en = New-Object NAudio.CoreAudioApi.MMDeviceEnumerator
    return @($en.EnumerateAudioEndPoints([NAudio.CoreAudioApi.DataFlow]::Render, [NAudio.CoreAudioApi.DeviceState]::Active))
}

function Find-Endpoint([string[]]$Patterns, [string]$ExcludeId = '') {
    $devs = Get-ActiveEndpoints
    foreach ($pat in $Patterns) {
        foreach ($d in $devs) {
            if ($ExcludeId -and $d.ID -eq $ExcludeId) { continue }
            if ($d.FriendlyName -match $pat) { return $d }
        }
    }
    return $null
}

function Set-NucleusPerPlayerAudio([string]$Player1DeviceId, [string]$Player2DeviceId) {
    $iniPaths = [System.Collections.Generic.List[string]]::new()
    $iniPaths.Add((Join-Path $gtDir 'NucleusCoop\Settings.ini'))
    $iniPaths.Add((Join-Path $gtDir 'tools\NucleusCoop\Settings.ini'))
    $profJson = Join-Path $gtDir 'pc-profile.json'
    if (Test-Path -LiteralPath $profJson) {
        try {
            $pj = Get-Content -LiteralPath $profJson -Raw | ConvertFrom-Json
            if ($pj.NucleusCoopDir) { $iniPaths.Add((Join-Path ($pj.NucleusCoopDir -replace '(?i)\{GameToolsDir\}', $gtDir) 'Settings.ini')) }
            foreach ($v in (@($pj.PrimaryGameVault) + @($pj.ExtraGameVaults))) {
                if ($v) { $iniPaths.Add((Join-Path ($v -replace '(?i)\{GameToolsDir\}', $gtDir) 'NucleusCoop\Settings.ini')) }
            }
        } catch { }
    }
    foreach ($ini in $iniPaths) {
        if (Test-Path -LiteralPath $ini) {
            $txt = Get-Content -LiteralPath $ini -Raw
            $txt = $txt -replace '(?m)^Custom=\d+\r?$', 'Custom=1'
            $txt = $txt -replace '(?m)^AudioInstance1=[^\r\n]+\r?$', "AudioInstance1=$Player1DeviceId"
            $txt = $txt -replace '(?m)^AudioInstance2=[^\r\n]+\r?$', "AudioInstance2=$Player2DeviceId"
            [System.IO.File]::WriteAllText($ini, $txt, [System.Text.UTF8Encoding]::new($false))
        }
    }
}

function Start-RouterBackground([string[]]$Patterns) {
    & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $routerPs1 -Stop | Out-Null
    $joined = ($Patterns | ForEach-Object { "'" + ($_ -replace "'", "''") + "'" }) -join ','
    $cmd = "& '$($routerPs1 -replace "'", "''")' -TargetPatterns @($joined)"
    $b64 = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($cmd))
    $cmdLine = "conhost.exe --headless `"$psExe`" -NoLogo -NoProfile -ExecutionPolicy Bypass -EncodedCommand $b64"
    [void](Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $cmdLine; CurrentDirectory = $gtDir })
    for ($w = 0; $w -lt 14; $w++) {
        Start-Sleep -Milliseconds 300
        if (Test-Path -LiteralPath (Join-Path $gtDir 'multi-audio-router-state.json')) { break }
    }
}

function Show-Toast([string]$Text) {
    Write-Host $Text -ForegroundColor Cyan
    if (-not $NoPopup) {
        try { [void](New-Object -ComObject WScript.Shell).Popup($Text, 5, 'Audio Matrix (GameTools)', 64) } catch {}
    }
}

$kopfhRegex  = "Kopfh$([char]0x00F6)rer \(Realtek"
$kopfhTarget = "Kopfh$([char]0x00F6)rer (Realtek"

$hp1 = Find-Endpoint @('Lautsprecher \(Realtek')
$hp2 = Find-Endpoint @('Razer USB Sound Card')
$spk = Find-Endpoint @('2nd output', 'Second', $kopfhRegex, 'Headphones \(Realtek', 'Logitech')
$tv  = Find-Endpoint @('LG TV', 'SSCR2')

$hp1Id = if ($hp1) { $hp1.ID } else { '{0.0.0.00000000}.{46b08db8-87c4-4500-ade8-4d20926838c1}' }
$hp2Id = if ($hp2) { $hp2.ID } else { '{0.0.0.00000000}.{29f9528d-7b0a-46ca-abb2-e6b729fbbe20}' }
$tvId  = if ($tv)  { $tv.ID }  else { '{0.0.0.00000000}.{68669b41-fa35-426d-a3d0-2405c90455f7}' }

if ($Mode -eq 'Status') {
    Write-Host "=== DETECTED AUDIO DEVICES ===" -ForegroundColor Cyan
    Write-Host ("  Headphone 1 (MMX 330 PRO) : " + $(if ($hp1) { "$($hp1.FriendlyName) [$($hp1.ID)]" } else { 'Not detected' }))
    Write-Host ("  Headphone 2 (Razer USB)   : " + $(if ($hp2) { "$($hp2.FriendlyName) [$($hp2.ID)]" } else { 'Not detected' }))
    Write-Host ("  Logitech Speakers (Front) : " + $(if ($spk) { "$($spk.FriendlyName) [$($spk.ID)]" } else { 'Merged with Rear Realtek (enable separate streams in Realtek Audio Console)' }))
    Write-Host ("  48-in LG OLED TV (HDMI)   : " + $(if ($tv)  { "$($tv.FriendlyName) [$($tv.ID)]" } else { 'Standby / Desk-Only Topology' }))
    & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $routerPs1 -Status
    $nucIni = Join-Path $gtDir 'NucleusCoop\Settings.ini'
    if (Test-Path -LiteralPath $nucIni) {
        Select-String -LiteralPath $nucIni -Pattern '^(Custom|AudioInstance1|AudioInstance2)=' | ForEach-Object { Write-Host ("  Nucleus " + $_.Line) -ForegroundColor DarkGray }
    }
    exit 0
}

switch ($Mode) {
    'SoloHeadphone1' {
        & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $routerPs1 -Stop | Out-Null
        & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool -SetRender 'Lautsprecher (Realtek' | Out-Null
        Show-Toast "Solo Headphones Mode: beyerdynamic MMX 330 PRO (7.1 HeSuVi) active. Other outputs silent."
    }

    'SoloSpeakers' {
        & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $routerPs1 -Stop | Out-Null
        if (-not $spk) {
            Ensure-RealtekFrontRearSplit
            $spk = Find-Endpoint @('2nd output', 'Second', $kopfhRegex, 'Headphones \(Realtek', 'Logitech')
        }
        if ($spk) {
            Ensure-SpeakerAudible $spk
            & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool -SetRenderId $spk.ID | Out-Null
            Show-Toast "Logitech Speakers Mode: Playing on '$($spk.FriendlyName)' only."
        } else {
            Start-Process 'explorer.exe' -ArgumentList 'rtkuwp:'
            Show-Toast "Check Front Case Green 3.5mm Jack connection for Logitech Speakers (Realtek MultiStream is active)."
        }
    }

    'DualHeadphonesSame' {
        & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool -SetRender 'Lautsprecher (Realtek' | Out-Null
        Set-NucleusPerPlayerAudio -Player1DeviceId $hp1Id -Player2DeviceId $hp2Id
        Start-RouterBackground -Patterns @('Razer USB Sound Card')
        Show-Toast "2 Headphones (SAME Audio): MMX 330 PRO + Razer USB Headset playing together in ~20 ms sync! (Auto-splits if Nucleus Co-Op starts.)"
    }

    'DualHeadphonesSplit' {
        & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $routerPs1 -Stop | Out-Null
        & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool -SetRender 'Lautsprecher (Realtek' | Out-Null
        Set-NucleusPerPlayerAudio -Player1DeviceId $hp1Id -Player2DeviceId $hp2Id
        Show-Toast "2 Headphones (DIFFERENT Audio — Nucleus Co-Op Ready):`nPlayer 1 -> MMX 330 PRO`nPlayer 2 -> Razer USB Headset"
    }

    'NucleusDeskAndTv' {
        & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $routerPs1 -Stop | Out-Null
        & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool -SetRender 'Lautsprecher (Realtek' | Out-Null
        Set-NucleusPerPlayerAudio -Player1DeviceId $hp1Id -Player2DeviceId $tvId
        Show-Toast "Nucleus Desk + 48-in TV Split Audio:`nPlayer 1 (Desk OLED) -> MMX 330 PRO`nPlayer 2 (48-in LG TV) -> LG TV Speakers"
    }

    'SpeakersPlusHeadphones' {
        Ensure-SpeakerAudible $spk
        & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool -SetRender 'Lautsprecher (Realtek' | Out-Null
        $targets = @('Razer USB Sound Card', '2nd output', $kopfhTarget, 'Headphones (Realtek')
        Start-RouterBackground -Patterns $targets
        $spkNote = if ($spk) { " + $($spk.FriendlyName)" } else { " (check Front Jack connection)" }
        Show-Toast "Desk Party Mode: MMX 330 PRO + Razer USB Headset$spkNote playing together!"
    }

    'TvPlusSpeakers' {
        Ensure-SpeakerAudible $spk
        if ($tv) {
            & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool -SetRenderId $tv.ID | Out-Null
            $targets = if ($spk) { @('2nd output', $kopfhTarget, 'Headphones (Realtek') } else { @('Lautsprecher (Realtek') }
            Start-RouterBackground -Patterns $targets
            Show-Toast "Room Surround Cinema: 48-in LG OLED TV + Logitech Speakers playing together!"
        } elseif ($spk) {
            & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool -SetRenderId $spk.ID | Out-Null
            Show-Toast "48-in LG TV is currently in Desk-Only standby (press Ctrl+Alt+T or use Extended display mode to wake TV HDMI audio); playing on Logitech Speakers."
        } else {
            & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool -SetRender 'Lautsprecher (Realtek' | Out-Null
            Show-Toast "Wake the 48-in LG TV (Ctrl+Alt+T or Extended Display Win+P -> Erweitern) so TV HDMI + Logitech Speakers can play together!"
        }
    }

    'AllTogether' {
        Ensure-SpeakerAudible $spk
        & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool -SetRender 'Lautsprecher (Realtek' | Out-Null
        $targets = @('Razer USB Sound Card', '2nd output', $kopfhTarget, 'Headphones (Realtek', 'LG TV', 'SSCR2')
        Start-RouterBackground -Patterns $targets
        Show-Toast "ALL OUTPUTS TOGETHER: MMX 330 PRO + Razer USB Headset + Logitech Speakers + 48-in LG TV (when awake) all playing in sync!"
    }
}
