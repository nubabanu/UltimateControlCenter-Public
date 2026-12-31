# Sets the shared-mode format of a playback device (what Sound control panel > device > Advanced > "Default format" does).
#   .\Set-AudioFormat.ps1 -Device 'Realtek' -Bits 16 -Rate 48000              # 16 bit, 48 kHz (preserves active 2ch/8ch count)
#   .\Set-AudioFormat.ps1 -Device 'Realtek' -Bits 24 -Rate 48000 -Channels 8  # 7.1 Surround 24-in-32 bit, 48 kHz (for HeSuVi games & films)
#   .\Set-AudioFormat.ps1 -Device 'Realtek' -Bits 24 -Rate 48000 -Channels 2  # 2.0 Stereo 24-in-32 bit, 48 kHz
#   .\Set-AudioFormat.ps1 -Device 'Realtek'                                   # only shows the current format
param(
    [Parameter(Mandatory = $true)][string]$Device,
    [ValidateSet(0, 16, 24)][int]$Bits = 0,
    [int]$Rate = 48000,
    [ValidateSet(0, 2, 8)][int]$Channels = 0
)
$code = @'
using System; using System.Runtime.InteropServices; using System.Collections.Generic;
public static class GTFmt2 {
  [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom {}
  [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMMDeviceEnumerator { [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection c); }
  [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMMDeviceCollection { [PreserveSig] int GetCount(out uint n); [PreserveSig] int Item(uint i, out IMMDevice d); }
  [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMMDevice { [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore ps); [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id); }
  [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IPropertyStore { [PreserveSig] int GetCount(out uint n); [PreserveSig] int GetAt(uint i, out PROPERTYKEY k); [PreserveSig] int GetValue(ref PROPERTYKEY k, out PROPVARIANT v); }
  [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }
  [StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt; public ushort r1, r2, r3; public IntPtr p; public IntPtr p2; }
  [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IPolicyConfig {
    [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr f);
    [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int def, out IntPtr f);
    [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr endpointFormat, IntPtr mixFormat); }
  [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfigClient {}
  [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct WFX { public ushort tag, ch; public uint rate, avg; public ushort align, bits, cb, valid; public uint mask; public Guid sub; }
  static string Name(IMMDevice d) { IPropertyStore ps; d.OpenPropertyStore(0, out ps); var k = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 }; PROPVARIANT v; ps.GetValue(ref k, out v); return Marshal.PtrToStringUni(v.p); }
  public static string[] Find(string part) { var e = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom(); IMMDeviceCollection c; e.EnumAudioEndpoints(0, 1, out c); uint n; c.GetCount(out n);
    for (uint i = 0; i < n; i++) { IMMDevice d; c.Item(i, out d); string nm = Name(d); if (nm.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) { string id; d.GetId(out id); return new [] { id, nm }; } } return null; }
  static string Describe(IntPtr p) { if (p == IntPtr.Zero) return "none"; var w = (WFX)Marshal.PtrToStructure(p, typeof(WFX)); string kind = w.tag == 0xFFFE ? (w.sub == new Guid("00000003-0000-0010-8000-00aa00389b71") ? "float" : "PCM") : (w.tag == 3 ? "float" : "PCM"); return w.ch + " ch, " + w.rate + " Hz, " + (w.tag == 0xFFFE ? w.valid : w.bits) + " bit in " + w.bits + "-bit container, " + kind; }
  public static string Get(string id) { var p = (IPolicyConfig)new PolicyConfigClient(); IntPtr dev, mix; p.GetDeviceFormat(id, 0, out dev); p.GetMixFormat(id, out mix); return "device format: " + Describe(dev) + " | mix format: " + Describe(mix); }
  static IntPtr Make(int container, int valid, int rate, bool fl, int ch, uint mask) { var w = new WFX(); w.tag = 0xFFFE; w.ch = (ushort)ch; w.rate = (uint)rate; w.bits = (ushort)container; w.align = (ushort)(ch * container / 8); w.avg = (uint)(rate * w.align); w.cb = 22; w.valid = (ushort)valid; w.mask = mask;
    w.sub = fl ? new Guid("00000003-0000-0010-8000-00aa00389b71") : new Guid("00000001-0000-0010-8000-00aa00389b71"); IntPtr m = Marshal.AllocCoTaskMem(Marshal.SizeOf(typeof(WFX))); Marshal.StructureToPtr(w, m, false); return m; }
  public static int Set(string id, int bits, int rate, int reqCh) {
    var p = (IPolicyConfig)new PolicyConfigClient(); IntPtr cur; p.GetDeviceFormat(id, 0, out cur); var c = (WFX)Marshal.PtrToStructure(cur, typeof(WFX));
    int ch = reqCh > 0 ? reqCh : (c.ch == 0 ? 2 : c.ch);
    uint mask = ch == 8 ? 0x63Fu : (ch == 2 ? 0x3u : (c.tag == 0xFFFE ? c.mask : 3u));
    int useBits = bits > 0 ? bits : (c.tag == 0xFFFE && c.valid > 0 ? c.valid : 24);
    int container = useBits == 16 ? 16 : 32;
    IntPtr ep = Make(container, useBits, rate, false, ch, mask), mix = Make(32, 32, rate, true, ch, mask);
    return p.SetDeviceFormat(id, ep, mix);
  }
}
'@
if (-not ('GTFmt2' -as [type])) { Add-Type -TypeDefinition $code }
$d = [GTFmt2]::Find($Device)
if (-not $d) { "no active playback device matching '$Device'"; exit 1 }
"device: $($d[1])"
"before: $([GTFmt2]::Get($d[0]))"
if ($Bits -or $Channels) { $hr = [GTFmt2]::Set($d[0], $Bits, $Rate, $Channels); "SetDeviceFormat result: 0x{0:X8}" -f $hr; "after:  $([GTFmt2]::Get($d[0]))" }
