using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace UltimateControlCenter.Services;

public sealed partial class AudioAndMicService
{
    // Do not guess the original bit depth from the shared floating-point mix.
    // Keep the endpoint format including speaker mask and valid bits.
    internal sealed record EndpointPcm(int Channels, int Bits, int Valid, int Rate, uint Mask, bool Extensible)
    {
        public bool Supported => Channels is >= 1 and <= 8 && Bits is 16 or 24 or 32 &&
            Valid is 16 or 20 or 24 or 32 && Valid <= Bits && Rate is >= 8000 and <= 384000 &&
            (Extensible ? Mask == 0 || System.Numerics.BitOperations.PopCount(Mask) == Channels :
                Channels <= 2 && Mask == 0 && Bits == Valid);
        [System.Text.Json.Serialization.JsonIgnore]
        public EndpointPcm Compatible => this with { Bits = 16, Valid = 16, Rate = 48000 };
        public override string ToString() => $"{Channels}ch {Rate}Hz {Valid}-bit PCM";
    }

    internal sealed record TemporaryFormat(string Endpoint, EndpointPcm Before)
    {
        internal bool CanRestore(string? device, EndpointPcm? current) =>
            Before is { Supported: true } && !string.IsNullOrWhiteSpace(Endpoint) &&
            Endpoint.Equals(device, StringComparison.OrdinalIgnoreCase) && Before != current && current == Before.Compatible;
    }

    private static readonly Guid PcmGuid = new("00000001-0000-0010-8000-00aa00389b71");
    private readonly Lock _formatLock = new();
    private static string FormatRecoveryFile => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "audio-session-recovery.json");

    private static WFX ReadFormat(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return default;
        // The PCM form can be shorter than WAVEFORMATEXTENSIBLE.
        if ((ushort)Marshal.ReadInt16(ptr) == 0xFFFE && Marshal.ReadInt16(ptr, 16) >= 22)
            return Marshal.PtrToStructure<WFX>(ptr);
        return new WFX {
            tag = (ushort)Marshal.ReadInt16(ptr), ch = (ushort)Marshal.ReadInt16(ptr, 2),
            rate = (uint)Marshal.ReadInt32(ptr, 4), avg = (uint)Marshal.ReadInt32(ptr, 8),
            align = (ushort)Marshal.ReadInt16(ptr, 12), bits = (ushort)Marshal.ReadInt16(ptr, 14)
        };
    }

    private static EndpointPcm? CurrentPcm(IPolicyConfigFormat pc, string id)
    {
        int hr = pc.GetDeviceFormat(id, 0, out var ptr);
        try
        {
            if (hr != 0 || ptr == IntPtr.Zero) return null;
            var w = ReadFormat(ptr);
            if (w.tag != 1 && (w.tag != 0xFFFE || w.cb != 22 || w.sub != PcmGuid)) return null;
            if (w.align != w.ch * w.bits / 8 || w.avg != w.align * w.rate) return null;
            var pcm = new EndpointPcm(w.ch, w.bits, w.tag == 1 ? w.bits : w.valid, (int)w.rate, w.mask, w.tag == 0xFFFE);
            return pcm.Supported ? pcm : null;
        }
        finally { if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr); }
    }

    private bool SetAndCheckPcm(IPolicyConfigFormat pc, string id, EndpointPcm expected, EndpointPcm requested)
    {
        if (!requested.Supported || CurrentPcm(pc, id) != expected) return false;
        var ptr = AllocWfx(requested.Bits, requested.Valid, requested.Rate, false, requested.Channels, requested.Mask);
        try
        {
            if (!requested.Extensible)
            {
                Marshal.WriteInt16(ptr, 0, 1);
                Marshal.WriteInt16(ptr, 16, 0);
            }
            int hr = pc.SetDeviceFormat(id, ptr, IntPtr.Zero);
            _mixFormatCache.Clear();
            return hr == 0 && CurrentPcm(pc, id) == requested;
        }
        finally { Marshal.FreeCoTaskMem(ptr); }
    }

    internal bool SetSessionCompatibility(bool enable, string title)
    {
        if (PcProfileManager.PortableIsolatedMode) return false;
        lock (_formatLock)
        {
            try
            {
                if (!enable && !File.Exists(FormatRecoveryFile)) return false;
                if (enable && (_audioDisposed || File.Exists(FormatRecoveryFile))) return false;
                using var devices = new MMDeviceEnumerator();
                var pc = (IPolicyConfigFormat)new PolicyConfigClientNative();
                if (enable)
                {
                    using var output = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    var prior = CurrentPcm(pc, output.ID);
                    if (prior == null || prior == prior.Compatible)
                    {
                        _runner.Log("Audio compatibility", prior == null ? "Unsupported format. No change." : "Already at 16-bit 48 kHz.");
                        return false;
                    }
                    var lease = new TemporaryFormat(output.ID, prior);
                    AtomicJsonStore.WriteJson(FormatRecoveryFile, lease);
                    if (SetAndCheckPcm(pc, output.ID, prior, prior.Compatible))
                    {
                        _runner.Log("Audio compatibility", $"{title} · {output.FriendlyName} · {prior} → {prior.Compatible}");
                        return true;
                    }
                    _runner.Log("Audio compatibility", "Requested format could not be verified. Checking for a change to restore.");
                }
                var saved = JsonSerializer.Deserialize<TemporaryFormat>(File.ReadAllText(FormatRecoveryFile));
                if (saved?.Before is not { Supported: true } || string.IsNullOrWhiteSpace(saved.Endpoint)) return false;
                using var original = devices.GetDevice(saved.Endpoint);
                if (original == null || original.State != DeviceState.Active || original.DataFlow != DataFlow.Render) return false;
                var current = CurrentPcm(pc, original.ID);
                if (current == null) return false;
                if (saved.CanRestore(original.ID, current))
                {
                    if (!SetAndCheckPcm(pc, original.ID, current, saved.Before))
                    {
                        _runner.Log("Audio compatibility", "Restore pending. Check the original output in Windows Sound.");
                        return false;
                    }
                    _runner.Log("Audio compatibility", $"Restored {original.FriendlyName} · {saved.Before}");
                }
                else if (current != saved.Before)
                    _runner.Log("Audio compatibility", "Output format changed independently. Kept the newer setting.");
                File.Delete(FormatRecoveryFile);
            }
            catch (Exception ex) { _runner.Log("Audio compatibility", $"No verified switch. {ex.GetType().Name}"); }
            return false;
        }
    }
}
