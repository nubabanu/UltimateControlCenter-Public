# Shows (and optionally sets) Windows' default playback / recording devices, per role.
#   .\Audio-Defaults.ps1                      -> list active devices and which is default (Console/Multimedia/Communications)
#   .\Audio-Defaults.ps1 -SetCapture 'Razer'  -> make the first active microphone whose name contains 'Razer' the default for all roles
#   .\Audio-Defaults.ps1 -SetRender  'Razer'  -> same for speakers/headphones
# No admin needed. Uses Windows' own Core Audio interfaces (IMMDeviceEnumerator, IPolicyConfig).
param([string]$SetCapture, [string]$SetRender, [string]$SetCaptureId, [string]$SetRenderId)
$code = @'
using System; using System.Runtime.InteropServices; using System.Collections.Generic;
public static class GTAudio {
  [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom {}
  [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMMDeviceEnumerator { [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection c); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice d); }
  [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMMDeviceCollection { [PreserveSig] int GetCount(out uint n); [PreserveSig] int Item(uint i, out IMMDevice d); }
  [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMMDevice { [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore ps); [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id); }
  [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IPropertyStore { [PreserveSig] int GetCount(out uint n); [PreserveSig] int GetAt(uint i, out PROPERTYKEY k); [PreserveSig] int GetValue(ref PROPERTYKEY k, out PROPVARIANT v); }
  [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }
  [StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt; public ushort r1, r2, r3; public IntPtr p; public IntPtr p2; }
  [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IPolicyConfig { void a(); void b(); void c(); void d(); void e(); void f(); void g(); void h(); void i(); void j();
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role); }
  [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfigClient {}
  static string Name(IMMDevice d) { IPropertyStore ps; d.OpenPropertyStore(0, out ps); var k = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 }; PROPVARIANT v; ps.GetValue(ref k, out v); return Marshal.PtrToStringUni(v.p); }
  static string DefId(IMMDeviceEnumerator e, int flow, int role) { IMMDevice d; if (e.GetDefaultAudioEndpoint(flow, role, out d) != 0) return ""; string id; d.GetId(out id); return id; }
  public static List<string[]> List() { var e = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom(); var r = new List<string[]>();
    for (int flow = 0; flow < 2; flow++) { IMMDeviceCollection c; e.EnumAudioEndpoints(flow, 1, out c); uint n; c.GetCount(out n);
      string d0 = DefId(e, flow, 0), d2 = DefId(e, flow, 2);
      for (uint i = 0; i < n; i++) { IMMDevice d; c.Item(i, out d); string id; d.GetId(out id);
        r.Add(new [] { flow == 0 ? "Playback" : "Recording", Name(d), id == d0 ? "default" : "", id == d2 ? "communications" : "", id }); } }
    return r; }
  public static void SetDefault(string id) { var p = (IPolicyConfig)new PolicyConfigClient(); for (int role = 0; role < 3; role++) p.SetDefaultEndpoint(id, role); }
}
'@
if (-not ('GTAudio' -as [type])) { Add-Type -TypeDefinition $code }
if ($SetCaptureId) { [GTAudio]::SetDefault($SetCaptureId); "set default Recording by ID: $SetCaptureId" }
if ($SetRenderId)  { [GTAudio]::SetDefault($SetRenderId);  "set default Playback by ID: $SetRenderId" }
foreach ($pair in @(@('Recording', $SetCapture), @('Playback', $SetRender))) {
  if (-not $pair[1]) { continue }
  $t = [GTAudio]::List() | Where-Object { $_[0] -eq $pair[0] -and $_[1] -like "*$($pair[1])*" } | Select-Object -First 1
  if ($t) { [GTAudio]::SetDefault($t[4]); "set default $($pair[0]): $($t[1])" } else { "no active $($pair[0]) device matching '$($pair[1])'" }
}
[GTAudio]::List() | ForEach-Object { '{0,-10} {1,-55} {2,-8} {3}' -f $_[0], $_[1], $_[2], $_[3] }
