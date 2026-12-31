# Shows what Windows (DXGI) reports for each display: HDR on/off and the luminance values games read
# (min / peak / full-frame nits). These come from the HDR calibration profile if one is assigned, else from the monitor's EDID.
$code = @'
using System; using System.Runtime.InteropServices;
public static class GTHdrInfo {
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
  public struct DESC1 { [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string DeviceName; public int L,T,R,B; public int Attached; public int Rotation; public IntPtr Mon; public uint Bits; public int ColorSpace;
    public float Rx,Ry,Gx,Gy,Bx,By,Wx,Wy; public float MinLum, MaxLum, MaxFFLum; }
  [ComImport, Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IDXGIFactory1 { void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent(); [PreserveSig] int EnumAdapters(uint i, out IntPtr a); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter(); [PreserveSig] int EnumAdapters1(uint i, out IDXGIAdapter1 a); }
  [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IDXGIAdapter1 { void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent(); [PreserveSig] int EnumOutputs(uint i, out IntPtr o); }
  [ComImport, Guid("068346e8-aaec-4b84-add7-137f513f77a1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IDXGIOutput6 { void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent(); void GetDesc(); void GetDisplayModeList(); void FindClosestMatchingMode(); void WaitForVBlank(); void TakeOwnership(); void ReleaseOwnership(); void GetGammaControlCapabilities(); void SetGammaControl(); void GetGammaControl(); void SetDisplaySurface(); void GetDisplaySurfaceData(); void GetFrameStatistics(); void GetDisplayModeList1(); void FindClosestMatchingMode1(); void GetDisplaySurfaceData1(); void DuplicateOutput(); void SupportsOverlays(); void CheckOverlaySupport(); void CheckOverlayColorSpaceSupport(); void DuplicateOutput1(); [PreserveSig] int GetDesc1(out DESC1 d); }
  [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid g, out IDXGIFactory1 f);
  public static string Run() { var g = new Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369"); IDXGIFactory1 f; CreateDXGIFactory1(ref g, out f); var sb = new System.Text.StringBuilder();
    for (uint a=0;;a++) { IDXGIAdapter1 ad; if (f.EnumAdapters1(a, out ad) != 0) break;
      for (uint o=0;;o++) { IntPtr op; if (ad.EnumOutputs(o, out op) != 0) break; Guid iid = new Guid("068346e8-aaec-4b84-add7-137f513f77a1"); IntPtr p6; Marshal.QueryInterface(op, ref iid, out p6);
        var o6 = (IDXGIOutput6)Marshal.GetObjectForIUnknown(p6); DESC1 d; o6.GetDesc1(out d);
        sb.AppendLine(string.Format("{0}  {1}x{2}  HDR {3}  min {4} nits  peak {5} nits  full-frame {6} nits", d.DeviceName, d.R-d.L, d.B-d.T, d.ColorSpace == 12 ? "on" : "off", d.MinLum, d.MaxLum, d.MaxFFLum)); } }
    return sb.ToString(); }
}
'@
if (-not ('GTHdrInfo' -as [type])) { Add-Type -TypeDefinition $code }
[GTHdrInfo]::Run()
