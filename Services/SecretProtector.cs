using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiViewStudio.Services;

/// <summary>
/// Zero-dependency Windows DPAPI (CurrentUser) protector for sensitive fields such as SRT Passphrase,
/// with immediate memory zeroing of transient plaintext buffers and URL log sanitization.
/// </summary>
public static partial class SecretProtector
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

    [GeneratedRegex(@"([?&](?:passphrase|streamid|pwd|password|token|access_token|secret|key|apikey|api_key|auth|sig)=)([^&\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SensitiveQueryRegex();

    [GeneratedRegex(@"(://[^/\s:@]+:)([^/\s@]+)(@)", RegexOptions.IgnoreCase)]
    private static partial Regex AuthorityCredentialRegex();

    public static bool IsProtected(string? value) =>
        !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// Masks sensitive query parameters (passphrase, streamid, token, key, etc.) and authority credentials
    /// before writing to logs, UI overlays, or exceptions.
    /// </summary>
    public static string SanitizeUrlForLogs(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        var s = SensitiveQueryRegex().Replace(url, "$1***");
        return AuthorityCredentialRegex().Replace(s, "$1***$3");
    }

    public static string Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return string.Empty;
        if (IsProtected(plain)) return plain;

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
            CryptographicOperations.ZeroMemory(inBytes);
            ZeroAndFreeHGlobal(inBlob.pbData, inBlob.cbData);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }

        // Never silently return plaintext on DPAPI failure
        return string.Empty;
    }

    /// <summary>
    /// Unprotects a DPAPI-protected value directly into a transient UTF-8 byte array,
    /// distinguishing decryption failure (e.g. preset moved across PCs/users) from an empty passphrase.
    /// Caller MUST call CryptographicOperations.ZeroMemory on the returned array as soon as possible.
    /// </summary>
    public static bool TryUnprotectToUtf8Bytes(string? value, out byte[] bytes, out bool decryptFailed)
    {
        bytes = Array.Empty<byte>();
        decryptFailed = false;
        if (string.IsNullOrEmpty(value)) return true;
        if (!IsProtected(value))
        {
            bytes = Encoding.UTF8.GetBytes(value);
            return true;
        }

        byte[]? inBytes = null;
        var inBlob = default(DATA_BLOB);
        var outBlob = default(DATA_BLOB);

        try
        {
            inBytes = Convert.FromBase64String(value[Prefix.Length..]);
            inBlob = new DATA_BLOB { cbData = inBytes.Length, pbData = Marshal.AllocHGlobal(inBytes.Length) };
            Marshal.Copy(inBytes, 0, inBlob.pbData, inBytes.Length);

            if (CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
            {
                var outBytes = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, outBytes, 0, outBlob.cbData);
                bytes = outBytes;
                return true;
            }
        }
        catch { }
        finally
        {
            if (inBytes != null) CryptographicOperations.ZeroMemory(inBytes);
            ZeroAndFreeHGlobal(inBlob.pbData, inBlob.cbData);
            ZeroAndLocalFree(outBlob.pbData, outBlob.cbData);
        }

        decryptFailed = true;
        return false;
    }

    public static byte[] UnprotectToUtf8Bytes(string? value)
    {
        TryUnprotectToUtf8Bytes(value, out var bytes, out _);
        return bytes;
    }

    public static string Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (!IsProtected(value)) return value;

        var bytes = UnprotectToUtf8Bytes(value);
        if (bytes.Length == 0) return string.Empty;
        try
        {
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static unsafe void ZeroAndFreeHGlobal(IntPtr ptr, int length)
    {
        if (ptr == IntPtr.Zero) return;
        if (length > 0)
            CryptographicOperations.ZeroMemory(new Span<byte>((void*)ptr, length));
        Marshal.FreeHGlobal(ptr);
    }

    private static unsafe void ZeroAndLocalFree(IntPtr ptr, int length)
    {
        if (ptr == IntPtr.Zero) return;
        if (length > 0)
            CryptographicOperations.ZeroMemory(new Span<byte>((void*)ptr, length));
        LocalFree(ptr);
    }
}
