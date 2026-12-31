<#
.SYNOPSIS
    Captures a crystal-clear 4K HDR screenshot directly from the live DirectX 11 / DXGI desktop backbuffer
    (handling FP16 scRGB linear HDR, 10-bit HDR10 PQ, or 8-bit SDR), applies ACES Filmic HDR-to-SDR
    tone mapping so highlights are never blown out, saves a lossless PNG to Pictures\HDR Screenshots,
    and copies the image straight to the Windows Clipboard for instant Ctrl+V sharing in Discord/WhatsApp!
#>
param(
    [string]$OutFile = '',
    [double]$SdrWhiteNits = 203.0,
    [switch]$NoClipboard,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$outDir = Join-Path ([Environment]::GetFolderPath('MyPictures')) 'HDR Screenshots'
if (-not (Test-Path -LiteralPath $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }
if (-not $OutFile) {
    $OutFile = Join-Path $outDir ("HDR_{0}.png" -f (Get-Date -Format 'yyyy-MM-dd_HH-mm-ss'))
}

Add-Type -ReferencedAssemblies 'System.Drawing', 'System.Windows.Forms' -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

public static class DxgiHdrCapture {
    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(
        IntPtr pAdapter, int DriverType, IntPtr Software, uint Flags,
        IntPtr pFeatureLevels, uint FeatureLevels, uint SDKVersion,
        out IntPtr ppDevice, out int pFeatureLevel, out IntPtr ppImmediateContext);

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIFactory1 {
        void _VtblGap1_9();
        [PreserveSig] int EnumAdapters1(uint Adapter, out IDXGIAdapter1 ppAdapter);
    }

    [DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1([In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 ppFactory);

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIAdapter1 {
        void _VtblGap1_4();
        [PreserveSig] int EnumOutputs(uint Output, out IntPtr ppOutput);
    }

    [ComImport, Guid("00cddea8-939b-4b83-a340-a685226666cc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIOutput1 {
        void _VtblGap1_19();
        [PreserveSig] int DuplicateOutput(IntPtr pDevice, out IDXGIOutputDuplication ppOutputDuplication);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DXGI_OUTDUPL_FRAME_INFO {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public int PointerPosition_X;
        public int PointerPosition_Y;
        public int PointerPosition_Visible;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [ComImport, Guid("191cfac3-a341-470d-b26e-a864f428319c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIOutputDuplication {
        void _VtblGap1_5();
        [PreserveSig] int AcquireNextFrame(uint TimeoutInMilliseconds, out DXGI_OUTDUPL_FRAME_INFO pFrameInfo, out IntPtr ppDesktopResource);
        void _VtblGap2_5();
        [PreserveSig] int ReleaseFrame();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_TEXTURE2D_DESC {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleDesc_Count;
        public uint SampleDesc_Quality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_MAPPED_SUBRESOURCE {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [ComImport, Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ID3D11Texture2D {
        void _VtblGap1_7();
        [PreserveSig] void GetDesc(out D3D11_TEXTURE2D_DESC pDesc);
    }

    [ComImport, Guid("db6f6ddb-ac77-4e88-8253-819df9bbf140"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ID3D11Device {
        void _VtblGap1_2();
        [PreserveSig] int CreateTexture2D(ref D3D11_TEXTURE2D_DESC pDesc, IntPtr pInitialData, out ID3D11Texture2D ppTexture2D);
    }

    [ComImport, Guid("c0bfa96c-e089-44fb-8eaf-26f8796190da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ID3D11DeviceContext {
        void _VtblGap1_11();
        [PreserveSig] int Map(IntPtr pResource, uint Subresource, uint MapType, uint MapFlags, out D3D11_MAPPED_SUBRESOURCE pMappedResource);
        [PreserveSig] void Unmap(IntPtr pResource, uint Subresource);
        void _VtblGap2_31();
        [PreserveSig] void CopyResource(IntPtr pDstResource, IntPtr pSrcResource);
    }

    static float HalfToFloat(ushort h) {
        uint sign = (uint)(h >> 15) & 1u;
        uint exp  = (uint)(h >> 10) & 0x1Fu;
        uint mant = (uint)h & 0x3FFu;
        uint f;
        if (exp == 0) {
            if (mant == 0) f = sign << 31;
            else {
                exp = 1;
                while ((mant & 0x400u) == 0) { mant <<= 1; exp--; }
                mant &= 0x3FFu;
                f = (sign << 31) | ((exp + 112u) << 23) | (mant << 13);
            }
        } else if (exp == 31) {
            f = (sign << 31) | 0x7F800000u | (mant << 13);
        } else {
            f = (sign << 31) | ((exp + 112u) << 23) | (mant << 13);
        }
        return BitConverter.ToSingle(BitConverter.GetBytes(f), 0);
    }

    static float AcesFilmic(float x) {
        if (float.IsNaN(x) || x <= 0f) return 0f;
        if (float.IsPositiveInfinity(x)) return 1f;
        float y = (x * (2.51f * x + 0.03f)) / (x * (2.43f * x + 0.59f) + 0.14f);
        return y < 0f ? 0f : (y > 1f ? 1f : y);
    }

    static byte LinearToSrgbByte(float c) {
        c = c < 0f ? 0f : (c > 1f ? 1f : c);
        float s = (c <= 0.0031308f) ? (12.92f * c) : (1.055f * (float)Math.Pow(c, 1.0 / 2.4) - 0.055f);
        int b = (int)(s * 255.0f + 0.5f);
        return (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
    }

    static float PqToLinearNits(float pq) {
        const double m1 = 2610.0 / 16384.0;
        const double m2 = 2523.0 / 32.0;
        const double c1 = 3424.0 / 4096.0;
        const double c2 = 2413.0 / 128.0;
        const double c3 = 2392.0 / 128.0;
        double p = Math.Pow(Math.Max(0.0, pq), 1.0 / m2);
        double num = Math.Max(0.0, p - c1);
        double den = c2 - c3 * p;
        if (den <= 1e-9) return 10000f;
        return (float)(10000.0 * Math.Pow(num / den, 1.0 / m1));
    }

    public static Bitmap CaptureActiveOutput(float sdrWhiteNits, out string diag) {
        Guid fGuid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        IDXGIFactory1 factory;
        if (CreateDXGIFactory1(ref fGuid, out factory) != 0) throw new Exception("CreateDXGIFactory1 failed");

        for (uint ai = 0; ai < 8; ai++) {
            IDXGIAdapter1 adapter;
            if (factory.EnumAdapters1(ai, out adapter) != 0) break;
            IntPtr pAdapter = Marshal.GetIUnknownForObject(adapter);
            try {
                for (uint oi = 0; oi < 8; oi++) {
                    IntPtr pOut;
                    if (adapter.EnumOutputs(oi, out pOut) != 0) break;
                    try {
                        IDXGIOutput1 out1 = (IDXGIOutput1)Marshal.GetObjectForIUnknown(pOut);
                        IntPtr pDev, pCtx; int fl;
                        // DriverType 0 = D3D_DRIVER_TYPE_UNKNOWN (required when passing non-null pAdapter)
                        if (D3D11CreateDevice(pAdapter, 0, IntPtr.Zero, 0x20u, IntPtr.Zero, 0, 7, out pDev, out fl, out pCtx) != 0) continue;
                        try {
                            IDXGIOutputDuplication dupl;
                            if (out1.DuplicateOutput(pDev, out dupl) != 0) continue;
                            try {
                                IntPtr pRes = IntPtr.Zero;
                                DXGI_OUTDUPL_FRAME_INFO fi;
                                int hr = -1;
                                for (int attempt = 0; attempt < 6; attempt++) {
                                    hr = dupl.AcquireNextFrame(250, out fi, out pRes);
                                    if (hr == 0 && pRes != IntPtr.Zero) {
                                        if (fi.LastPresentTime != 0 || attempt >= 1) break;
                                        Marshal.Release(pRes); pRes = IntPtr.Zero;
                                        dupl.ReleaseFrame();
                                    }
                                    System.Threading.Thread.Sleep(30);
                                }
                                if (hr != 0 || pRes == IntPtr.Zero) continue;
                                try {
                                    ID3D11Texture2D srcTex = (ID3D11Texture2D)Marshal.GetObjectForIUnknown(pRes);
                                    D3D11_TEXTURE2D_DESC desc;
                                    srcTex.GetDesc(out desc);

                                    D3D11_TEXTURE2D_DESC stDesc = desc;
                                    stDesc.Usage = 3;          // D3D11_USAGE_STAGING
                                    stDesc.BindFlags = 0;
                                    stDesc.CPUAccessFlags = 0x20000u; // D3D11_CPU_ACCESS_READ
                                    stDesc.MiscFlags = 0;

                                    ID3D11Device dev = (ID3D11Device)Marshal.GetObjectForIUnknown(pDev);
                                    ID3D11DeviceContext ctx = (ID3D11DeviceContext)Marshal.GetObjectForIUnknown(pCtx);
                                    ID3D11Texture2D stageTex;
                                    if (dev.CreateTexture2D(ref stDesc, IntPtr.Zero, out stageTex) != 0) throw new Exception("CreateTexture2D staging failed");

                                    Guid texGuid = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                                    IntPtr pSrcTex;
                                    Marshal.QueryInterface(pRes, ref texGuid, out pSrcTex);
                                    IntPtr pStageUnk = Marshal.GetIUnknownForObject(stageTex);
                                    IntPtr pStage;
                                    Marshal.QueryInterface(pStageUnk, ref texGuid, out pStage);
                                    Marshal.Release(pStageUnk);
                                    try {
                                        ctx.CopyResource(pStage, pSrcTex);
                                        D3D11_MAPPED_SUBRESOURCE map;
                                        if (ctx.Map(pStage, 0, 1, 0, out map) != 0) throw new Exception("Map failed");
                                        try {
                                            int w = (int)desc.Width, h = (int)desc.Height;
                                            uint fmt = desc.Format;
                                            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                                            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                                            try {
                                                IntPtr srcBase = map.pData;
                                                int srcPitch = (int)map.RowPitch;
                                                IntPtr dstBase = bd.Scan0;
                                                int dstPitch = bd.Stride;
                                                // Windows scRGB 1.0 = 80 nits; normalize to user's SDR white (~203 nits = 2.5375)
                                                float scScale = 80.0f / Math.Max(80.0f, sdrWhiteNits);

                                                Parallel.For(0, h, y => {
                                                    IntPtr sRow = IntPtr.Add(srcBase, y * srcPitch);
                                                    IntPtr dRow = IntPtr.Add(dstBase, y * dstPitch);
                                                    byte[] outLine = new byte[w * 4];
                                                    if (fmt == 10) {
                                                        // DXGI_FORMAT_R16G16B16A16_FLOAT (scRGB linear HDR)
                                                        byte[] inLine = new byte[w * 8];
                                                        Marshal.Copy(sRow, inLine, 0, w * 8);
                                                        for (int x = 0; x < w; x++) {
                                                            int o = x * 8, d = x * 4;
                                                            float r = HalfToFloat(BitConverter.ToUInt16(inLine, o))     * scScale;
                                                            float g = HalfToFloat(BitConverter.ToUInt16(inLine, o + 2)) * scScale;
                                                            float b = HalfToFloat(BitConverter.ToUInt16(inLine, o + 4)) * scScale;
                                                            outLine[d]     = LinearToSrgbByte(AcesFilmic(b));
                                                            outLine[d + 1] = LinearToSrgbByte(AcesFilmic(g));
                                                            outLine[d + 2] = LinearToSrgbByte(AcesFilmic(r));
                                                            outLine[d + 3] = 255;
                                                        }
                                                    } else if (fmt == 24) {
                                                        // DXGI_FORMAT_R10G10B10A2_UNORM (HDR10 PQ Rec.2020)
                                                        int[] inLine = new int[w];
                                                        Marshal.Copy(sRow, inLine, 0, w);
                                                        for (int x = 0; x < w; x++) {
                                                            uint px = (uint)inLine[x];
                                                            float r20 = PqToLinearNits((px & 0x3FFu) / 1023.0f) / sdrWhiteNits;
                                                            float g20 = PqToLinearNits(((px >> 10) & 0x3FFu) / 1023.0f) / sdrWhiteNits;
                                                            float b20 = PqToLinearNits(((px >> 20) & 0x3FFu) / 1023.0f) / sdrWhiteNits;
                                                            // Rec.2020 -> Rec.709 matrix
                                                            float r =  1.6605f * r20 - 0.5876f * g20 - 0.0728f * b20;
                                                            float g = -0.1246f * r20 + 1.1329f * g20 - 0.0083f * b20;
                                                            float b = -0.0182f * r20 - 0.1006f * g20 + 1.1187f * b20;
                                                            int d = x * 4;
                                                            outLine[d]     = LinearToSrgbByte(AcesFilmic(b));
                                                            outLine[d + 1] = LinearToSrgbByte(AcesFilmic(g));
                                                            outLine[d + 2] = LinearToSrgbByte(AcesFilmic(r));
                                                            outLine[d + 3] = 255;
                                                        }
                                                    } else {
                                                        // DXGI_FORMAT_B8G8R8A8_UNORM (87) / R8G8B8A8_UNORM (28) SDR
                                                        Marshal.Copy(sRow, outLine, 0, w * 4);
                                                        if (fmt == 28) {
                                                            for (int x = 0; x < w; x++) {
                                                                int d = x * 4; byte t = outLine[d]; outLine[d] = outLine[d + 2]; outLine[d + 2] = t; outLine[d + 3] = 255;
                                                            }
                                                        } else {
                                                            for (int x = 0; x < w; x++) outLine[x * 4 + 3] = 255;
                                                        }
                                                    }
                                                    Marshal.Copy(outLine, 0, dRow, w * 4);
                                                });
                                            } finally {
                                                bmp.UnlockBits(bd);
                                            }
                                            diag = string.Format("{0}x{1} DXGI_FORMAT={2}", w, h, fmt);
                                            return bmp;
                                        } finally {
                                            ctx.Unmap(pStage, 0);
                                        }
                                    } finally {
                                        if (pSrcTex != IntPtr.Zero) Marshal.Release(pSrcTex);
                                        if (pStage != IntPtr.Zero) Marshal.Release(pStage);
                                    }
                                } finally {
                                    Marshal.Release(pRes);
                                    dupl.ReleaseFrame();
                                }
                            } finally {
                                Marshal.ReleaseComObject(dupl);
                            }
                        } finally {
                            Marshal.Release(pCtx);
                            Marshal.Release(pDev);
                        }
                    } finally {
                        Marshal.Release(pOut);
                    }
                }
            } finally {
                Marshal.Release(pAdapter);
            }
        }
        throw new Exception("No active DXGI desktop output could be captured (note: UAC/lock screen blocks duplication).");
    }
}
'@

$diag = ''
$bmp = [DxgiHdrCapture]::CaptureActiveOutput([float]$SdrWhiteNits, [ref]$diag)
try {
    $bmp.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png)
    if (-not $NoClipboard) {
        [System.Windows.Forms.Clipboard]::SetImage($bmp)
    }
} finally {
    $bmp.Dispose()
}

if (-not $Quiet) {
    [Console]::Beep(880, 70)
    Write-Host ("Saved clean HDR->SDR screenshot ({0}): {1}" -f $diag, $OutFile) -ForegroundColor Green
}
