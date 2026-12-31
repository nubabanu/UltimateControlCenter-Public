# Read-only: asks an NVMe drive what it is, which erase commands it supports, and its health log. Changes nothing.
param([int]$Disk = 2)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class NvmeQ {
  [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
  static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
  [DllImport("kernel32.dll", SetLastError = true)]
  static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, uint inLen, byte[] outBuf, uint outLen, out uint ret, IntPtr ov);
  public static byte[] Query(int disk, uint propertyId, uint dataType, uint requestValue, uint subValue, int dataLen) {
    using (var h = CreateFile(@"\\.\PhysicalDrive" + disk, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero)) {
      if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
      var buf = new byte[8 + 40 + dataLen];
      BitConverter.GetBytes(propertyId).CopyTo(buf, 0);        // PropertyId
      BitConverter.GetBytes((uint)0).CopyTo(buf, 4);           // PropertyStandardQuery
      BitConverter.GetBytes((uint)3).CopyTo(buf, 8);           // ProtocolTypeNvme
      BitConverter.GetBytes(dataType).CopyTo(buf, 12);
      BitConverter.GetBytes(requestValue).CopyTo(buf, 16);
      BitConverter.GetBytes(subValue).CopyTo(buf, 20);
      BitConverter.GetBytes((uint)40).CopyTo(buf, 24);         // ProtocolDataOffset
      BitConverter.GetBytes((uint)dataLen).CopyTo(buf, 28);    // ProtocolDataLength
      uint ret;
      if (!DeviceIoControl(h, 0x002D1400, buf, (uint)buf.Length, buf, (uint)buf.Length, out ret, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
      var data = new byte[dataLen]; Array.Copy(buf, 48, data, 0, dataLen); return data;
    }
  }
}
'@
function U128($b, $o) { [System.Numerics.BigInteger]::new([byte[]]($b[$o..($o + 15)] + 0)) }
try {
  $id = [NvmeQ]::Query($Disk, 49, 1, 1, 0, 4096)
  $model = [Text.Encoding]::ASCII.GetString($id, 24, 40).Trim(); $fw = [Text.Encoding]::ASCII.GetString($id, 64, 8).Trim(); $sn = [Text.Encoding]::ASCII.GetString($id, 4, 20).Trim()
  $oacs = [BitConverter]::ToUInt16($id, 256); $sanicap = [BitConverter]::ToUInt32($id, 328); $fna = $id[524]
  "model '$model' | firmware '$fw' | serial '$sn' | vendor id 0x$('{0:X4}' -f [BitConverter]::ToUInt16($id, 0))"
  "optional admin commands (OACS) 0x$('{0:X4}' -f $oacs): format command supported = $([bool]($oacs -band 2)) | security send/receive = $([bool]($oacs -band 1)) | firmware update = $([bool]($oacs -band 4))"
  "format attributes (FNA) 0x$('{0:X2}' -f $fna): cryptographic erase = $([bool]($fna -band 4))"
  "sanitize capabilities (SANICAP) 0x$('{0:X8}' -f $sanicap): crypto erase = $([bool]($sanicap -band 1)) | block erase = $([bool]($sanicap -band 2)) | overwrite = $([bool]($sanicap -band 4))"
} catch { "identify: $($_.Exception.Message)" }
try {
  $s = [NvmeQ]::Query($Disk, 50, 2, 2, 0, 512)
  $cw = $s[0]
  "health log: critical warning 0x$('{0:X2}' -f $cw) (spare low = $([bool]($cw -band 1)), temperature = $([bool]($cw -band 2)), reliability degraded = $([bool]($cw -band 4)), READ-ONLY MODE = $([bool]($cw -band 8)), backup failed = $([bool]($cw -band 16)))"
  "  temperature $([BitConverter]::ToUInt16($s, 1) - 273) C | available spare $($s[3]) % (threshold $($s[4]) %) | percentage used $($s[5]) %"
  "  media errors $(U128 $s 160) | error log entries $(U128 $s 176) | unsafe shutdowns $(U128 $s 144) | power cycles $(U128 $s 112) | power-on hours $(U128 $s 128)"
  "  data written $([math]::Round([double](U128 $s 48) * 512000 / 1e12, 1)) TB | data read $([math]::Round([double](U128 $s 32) * 512000 / 1e12, 1)) TB"
} catch { "health log: $($_.Exception.Message)" }
