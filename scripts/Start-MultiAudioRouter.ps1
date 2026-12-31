<#
.SYNOPSIS
    Ultra-low-latency (~20-25 ms) Multi-Target WASAPI Audio Matrix Router for:
      - Headphone 1 : beyerdynamic MMX 330 PRO (Rear Realtek 7.1 HeSuVi)
      - Headphone 2 : Razer USB Sound Card
      - Speakers    : Logitech Speakers (Front Case Realtek 2nd Output / Kopfhörer)
      - Living Room : 48" LG C1 OLED TV (LG TV SSCR2 HDMI)

.DESCRIPTION
    Captures the current Windows Default Playback Device via WASAPI Loopback and broadcasts in real time
    to 1, 2, or 3 simultaneous secondary audio outputs with automatic:
      - 7.1 (8ch) / 5.1 (6ch) <-> 2.0 Stereo channel matrix adaptation (zero format mismatches!)
      - Sample-rate conversion (e.g., 48 kHz <-> 44.1 kHz / 192 kHz via WDL resampler)
      - Drift clamping (<65 ms buffer ceiling for tight lip-sync across headphones, speakers, and OLED TV)
      - Automatic Nucleus Co-Op Split-Audio Guard: pauses shared mirroring whenever NucleusCoop.exe runs
        in Split-Audio mode so Player 1 and Player 2 hear ONLY their own separate game audio, then resumes on exit!
#>
param(
    [string[]]$TargetPatterns = @('Razer USB Sound Card'),
    [switch]$NoNucleusAutoPause,
    [switch]$Stop,
    [switch]$Status
)

$ErrorActionPreference = 'Stop'
$gtDir   = $PSScriptRoot
$pidFile = Join-Path $gtDir 'multi-audio-router.pid'
$stFile  = Join-Path $gtDir 'multi-audio-router-state.json'
$oldPidFile = (Join-Path $PSScriptRoot "backups\dual_headphones.pid")

function Stop-ExistingRouters {
    foreach ($pf in @($pidFile, $oldPidFile)) {
        if (Test-Path -LiteralPath $pf) {
            $rawPid = (Get-Content -LiteralPath $pf -ErrorAction SilentlyContinue | Select-Object -First 1)
            if ($rawPid -and $rawPid -match '^\d+$') {
                $pr = Get-Process -Id ([int]$rawPid) -ErrorAction SilentlyContinue
                if ($pr -and $pr.Id -ne $PID) {
                    Stop-Process -Id $pr.Id -Force -ErrorAction SilentlyContinue
                    Start-Sleep -Milliseconds 250
                }
            }
            Remove-Item -LiteralPath $pf -Force -ErrorAction SilentlyContinue
        }
    }
    Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.ProcessId -ne $PID -and ($_.CommandLine -match 'Start-MultiAudioRouter\.ps1' -or $_.CommandLine -match 'Start-DualHeadphones\.ps1') } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $stFile -Force -ErrorAction SilentlyContinue
}

if ($Status) {
    if (Test-Path -LiteralPath $pidFile) {
        $rp = (Get-Content -LiteralPath $pidFile -ErrorAction SilentlyContinue | Select-Object -First 1)
        $alive = ($rp -match '^\d+$') -and ($null -ne (Get-Process -Id ([int]$rp) -ErrorAction SilentlyContinue))
        if ($alive -and (Test-Path -LiteralPath $stFile)) {
            Write-Host ("Multi-Audio Router ACTIVE (PID $rp): " + (Get-Content -LiteralPath $stFile -Raw).Trim()) -ForegroundColor Green
            exit 0
        }
    }
    Write-Host "Multi-Audio Router is OFF (Single/Independent Output Mode)." -ForegroundColor Yellow
    exit 0
}

Stop-ExistingRouters
if ($Stop) {
    Write-Host "Multi-Audio Router STOPPED." -ForegroundColor Yellow
    exit 0
}

$naudioLocal = Join-Path $gtDir 'lib\NAudio.dll'
if (-not (Test-Path -LiteralPath $naudioLocal)) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $naudioLocal) -Force | Out-Null
    $naudioCandidates = [System.Collections.Generic.List[string]]::new()
    $naudioCandidates.Add((Join-Path $PSScriptRoot 'lib\NAudio.dll'))
    $naudioCandidates.Add((Join-Path $gtDir 'ControlCenter\app\NAudio.dll'))
    $naudioCandidates.Add((Join-Path (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'GameTools') 'NucleusCoop\NAudio.dll'))
    $profJson = Join-Path $gtDir 'pc-profile.json'
    if (Test-Path -LiteralPath $profJson) {
        try {
            $pj = Get-Content -LiteralPath $profJson -Raw | ConvertFrom-Json
            if ($pj.NucleusCoopDir) { $naudioCandidates.Add((Join-Path ($pj.NucleusCoopDir -replace '(?i)\{GameToolsDir\}', $gtDir) 'NAudio.dll')) }
        } catch { }
    }
    $naudioSrc = $naudioCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $naudioSrc) { throw "NAudio.dll not found." }
    Copy-Item -LiteralPath $naudioSrc -Destination $naudioLocal -Force
}

$cs = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

public class SmartChannelAdapter : ISampleProvider {
    private readonly ISampleProvider _src;
    private readonly int _srcCh;
    private readonly int _dstCh;
    private readonly WaveFormat _outFmt;
    private float[] _srcBuf = new float[0];

    public SmartChannelAdapter(ISampleProvider src, int dstChannels) {
        _src = src;
        _srcCh = src.WaveFormat.Channels;
        _dstCh = dstChannels;
        _outFmt = WaveFormat.CreateIeeeFloatWaveFormat(src.WaveFormat.SampleRate, dstChannels);
    }

    public WaveFormat WaveFormat { get { return _outFmt; } }

    private static float ClampSample(float v) {
        if (v > 1.0f) return 1.0f;
        if (v < -1.0f) return -1.0f;
        return v;
    }

    public int Read(float[] buffer, int offset, int count) {
        if (_srcCh == _dstCh) {
            return _src.Read(buffer, offset, count);
        }
        int frames = count / _dstCh;
        int srcNeeded = frames * _srcCh;
        if (_srcBuf.Length < srcNeeded) _srcBuf = new float[srcNeeded];

        int srcRead = _src.Read(_srcBuf, 0, srcNeeded);
        int framesRead = srcRead / _srcCh;

        for (int f = 0; f < framesRead; f++) {
            int si = f * _srcCh;
            int di = offset + f * _dstCh;

            float l = _srcBuf[si];
            float r = (_srcCh >= 2) ? _srcBuf[si + 1] : l;

            // Fold 5.1 (6ch) or 7.1 (8ch) cleanly into L/R (preserves HeSuVi binaural FL/FR when C..SR are 0, and preserves Center/Sub/Surround when non-zero)
            if (_srcCh >= 6) {
                float c   = _srcBuf[si + 2];
                float lfe = _srcBuf[si + 3];
                float bl  = _srcBuf[si + 4];
                float br  = _srcBuf[si + 5];
                float sl  = (_srcCh >= 8) ? _srcBuf[si + 6] : 0f;
                float sr  = (_srcCh >= 8) ? _srcBuf[si + 7] : 0f;
                l = ClampSample(l + 0.7071f * c + 0.35f * lfe + 0.7071f * bl + 0.7071f * sl);
                r = ClampSample(r + 0.7071f * c + 0.35f * lfe + 0.7071f * br + 0.7071f * sr);
            }

            if (_dstCh == 1) {
                buffer[di] = 0.5f * (l + r);
            } else {
                buffer[di] = l;
                buffer[di + 1] = r;
                for (int c = 2; c < _dstCh; c++) buffer[di + c] = 0f;
            }
        }
        return framesRead * _dstCh;
    }
}

public static class MultiAudioRouterEngine {
    class SinkPipe : IDisposable {
        public MMDevice Device;
        public BufferedWaveProvider Buffer;
        public WasapiOut Output;
        public void Dispose() {
            try { if (Output != null) { Output.Stop(); Output.Dispose(); } } catch {}
        }
    }

    public static void Run(string[] patterns, bool pauseOnNucleus, string stateFile) {
        var enumerator = new MMDeviceEnumerator();
        var src = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var active = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);

        var targets = new List<MMDevice>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        seenIds.Add(src.ID);

        foreach (string pat in patterns) {
            if (string.IsNullOrWhiteSpace(pat)) continue;
            foreach (var dev in active) {
                if (seenIds.Contains(dev.ID)) continue;
                if (dev.FriendlyName.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0) {
                    targets.Add(dev);
                    seenIds.Add(dev.ID);
                }
            }
        }

        if (targets.Count == 0) {
            throw new Exception("No active secondary audio targets matched patterns: " + string.Join(", ", patterns));
        }

        var sinks = new List<SinkPipe>();
        using (var capture = new WasapiLoopbackCapture(src)) {
            var srcFmt = capture.WaveFormat;
            var targetNames = new List<string>();

            foreach (var dst in targets) {
                var dstMix = dst.AudioClient.MixFormat;
                var buf = new BufferedWaveProvider(srcFmt);
                buf.DiscardOnBufferOverflow = true;
                buf.ReadFully = true;
                buf.BufferDuration = TimeSpan.FromMilliseconds(160);

                ISampleProvider sp = buf.ToSampleProvider();
                if (srcFmt.Channels != dstMix.Channels) {
                    sp = new SmartChannelAdapter(sp, dstMix.Channels);
                }
                if (sp.WaveFormat.SampleRate != dstMix.SampleRate) {
                    sp = new WdlResamplingSampleProvider(sp, dstMix.SampleRate);
                }

                IWaveProvider wp = new SampleToWaveProvider(sp);
                var outDev = new WasapiOut(dst, AudioClientShareMode.Shared, true, 25);
                outDev.Init(wp);

                sinks.Add(new SinkPipe { Device = dst, Buffer = buf, Output = outDev });
                targetNames.Add(string.Format("{0} ({1}ch {2}Hz)", dst.FriendlyName, dstMix.Channels, dstMix.SampleRate));
            }

            volatile_paused = false;
            capture.DataAvailable += (s, e) => {
                if (volatile_paused || e.BytesRecorded <= 0) return;
                for (int i = 0; i < sinks.Count; i++) {
                    var b = sinks[i].Buffer;
                    if (b.BufferedDuration.TotalMilliseconds > 65) {
                        b.ClearBuffer();
                    }
                    b.AddSamples(e.Buffer, 0, e.BytesRecorded);
                }
            };

            for (int i = 0; i < sinks.Count; i++) sinks[i].Output.Play();
            capture.StartRecording();

            string summary = string.Format("Source: {0} ({1}ch {2}Hz) -> Mirroring to: {3}",
                src.FriendlyName, srcFmt.Channels, srcFmt.SampleRate, string.Join(" + ", targetNames.ToArray()));
            Console.WriteLine(summary);
            try { File.WriteAllText(stateFile, summary); } catch {}

            try {
                while (true) {
                    Thread.Sleep(2000);
                    if (pauseOnNucleus) {
                        bool nucRunning = Process.GetProcessesByName("NucleusCoop").Length > 0;
                        if (nucRunning && !volatile_paused) {
                            volatile_paused = true;
                            for (int i = 0; i < sinks.Count; i++) sinks[i].Buffer.ClearBuffer();
                            Console.WriteLine("Nucleus Co-Op detected -> paused shared mirror so each headset receives independent player audio.");
                        } else if (!nucRunning && volatile_paused) {
                            volatile_paused = false;
                            Console.WriteLine("Nucleus Co-Op exited -> resumed shared multi-output audio mirror.");
                        }
                    }
                }
            } finally {
                for (int i = 0; i < sinks.Count; i++) sinks[i].Dispose();
            }
        }
    }

    private static volatile bool volatile_paused = false;
}
'@

Add-Type -Path $naudioLocal
Add-Type -TypeDefinition $cs -ReferencedAssemblies @($naudioLocal) -Language CSharp

Set-Content -LiteralPath $pidFile -Value $PID -Encoding ASCII
Set-Content -LiteralPath $oldPidFile -Value $PID -Encoding ASCII
[MultiAudioRouterEngine]::Run($TargetPatterns, (-not [bool]$NoNucleusAutoPause), $stFile)
