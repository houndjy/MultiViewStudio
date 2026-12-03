using System.Runtime.InteropServices;
using System.Text;

namespace MultiViewStudio.Services;

/// <summary>
/// Zero-dependency Windows DPAPI (CurrentUser) protector for sensitive fields such as SRT Passphrase.
/// </summary>
public static class SecretProtector
{
    private const string Prefix = "dpapi:";
    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static string Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return string.Empty;
        if (plain.StartsWith(Prefix, StringComparison.Ordinal)) return plain;

        var inBytes = Encoding.UTF8.GetBytes(plain);
        var inBlob = new DATA_BLOB { cbData = inBytes.Length, pbData = Marshal.AllocHGlobal(inBytes.Length) };
        Marshal.Copy(inBytes, 0, inBlob.pbData, inBytes.Length);
        var outBlob = default(DATA_BLOB);

        try
        {
            if (CryptProtectData(ref inBlob, "MultiViewStudio", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
            {
                var outBytes = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, outBytes, 0, outBlob.cbData);
                return Prefix + Convert.ToBase64String(outBytes);
            }
        }
        catch { }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }

        return plain;
    }

    public static string Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (!value.StartsWith(Prefix, StringComparison.Ordinal)) return value;

        try
        {
            var inBytes = Convert.FromBase64String(value[Prefix.Length..]);
            var inBlob = new DATA_BLOB { cbData = inBytes.Length, pbData = Marshal.AllocHGlobal(inBytes.Length) };
            Marshal.Copy(inBytes, 0, inBlob.pbData, inBytes.Length);
            var outBlob = default(DATA_BLOB);
            try
            {
                if (CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
                {
                    var outBytes = new byte[outBlob.cbData];
                    Marshal.Copy(outBlob.pbData, outBytes, 0, outBlob.cbData);
                    return Encoding.UTF8.GetString(outBytes);
                }
            }
            finally
            {
                if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }
        catch { }

        return string.Empty;
    }
}
