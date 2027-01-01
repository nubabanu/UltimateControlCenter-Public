using System.Runtime.InteropServices;
using System.Text;

namespace UltimateControlCenter.Services;

// Read the signer from the trust provider that verified the file. Parsing the first
// embedded certificate separately can select a different signer on multi-signed tools.
internal static class CompanionPublisher
{
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustFile
    {
        public uint Size;
        public IntPtr Path,Handle,KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public IntPtr CallbackData,ClientData;
        public uint Ui,Revocation,Choice;
        public IntPtr File;
        public uint Action;
        public IntPtr State,Url;
        public uint Flags,Context;
        public IntPtr Settings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CertificateHeader
    {
        public uint Size;
        public IntPtr Certificate;
    }

    [DllImport("wintrust.dll",ExactSpelling=true)]
    private static extern int WinVerifyTrust(IntPtr window,ref Guid action,ref TrustData data);
    [DllImport("wintrust.dll",ExactSpelling=true)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
    [DllImport("wintrust.dll",ExactSpelling=true)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data,uint index,int counter,uint counterIndex);
    [DllImport("wintrust.dll",ExactSpelling=true)]
    private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer,uint index);
    [DllImport("crypt32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint CertGetNameStringW(IntPtr certificate,uint type,uint flags,IntPtr parameter,
        [Out] StringBuilder output,uint size);

    internal static (bool IsValidSignature,string SignerSubject) Read(FileStream stream)
    {
        if(!OperatingSystem.IsWindows())return (false,"");
        stream.Position=0;
        var action=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var data=new TrustData
        {
            Size=(uint)Marshal.SizeOf<TrustData>(),Ui=2,Choice=1,Action=1,
            // WTD_CACHE_ONLY_URL_RETRIEVAL. This local check does not promise online revocation status.
            Flags=0x1000
        };
        var file=new TrustFile {Size=(uint)Marshal.SizeOf<TrustFile>(),Handle=stream.SafeFileHandle.DangerousGetHandle()};
        try
        {
            file.Path=Marshal.StringToCoTaskMemUni(stream.Name);
            data.File=Marshal.AllocCoTaskMem((int)file.Size);
            Marshal.StructureToPtr(file,data.File,false);
            if(WinVerifyTrust(new IntPtr(-1),ref action,ref data)!=0 || data.State==IntPtr.Zero)return (false,"");
            var provider=WTHelperProvDataFromStateData(data.State);
            if(provider==IntPtr.Zero)return (false,"");
            var signer=WTHelperGetProvSignerFromChain(provider,0,0,0);
            if(signer==IntPtr.Zero)return (false,"");
            var chain=WTHelperGetProvCertFromChain(signer,0);
            if(chain==IntPtr.Zero)return (false,"");
            var cert=Marshal.PtrToStructure<CertificateHeader>(chain);
            if(cert.Size<Marshal.SizeOf<CertificateHeader>()||cert.Certificate==IntPtr.Zero)return (false,"");
            var name=new StringBuilder(512);
            uint count=CertGetNameStringW(cert.Certificate,4,0,IntPtr.Zero,name,(uint)name.Capacity);
            return count>1 && count<name.Capacity ? (true,name.ToString()) : (false,"");
        }
        catch(ExternalException) { return (false,""); }
        finally
        {
            try
            {
                if(data.State!=IntPtr.Zero)
                {
                    data.Action=2; // WTD_STATEACTION_CLOSE
                    WinVerifyTrust(new IntPtr(-1),ref action,ref data);
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(data.File);
                Marshal.FreeCoTaskMem(file.Path);
                GC.KeepAlive(stream);
            }
        }
    }
}
