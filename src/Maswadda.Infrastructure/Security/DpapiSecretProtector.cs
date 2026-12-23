using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Maswadda.Application.Elements;

namespace Maswadda.Infrastructure.Security;

/// <summary>
/// Windows DPAPI (CryptProtectData, current-user scope) protector for Secret elements. Only the same Windows account
/// on the same machine can decrypt a value, so the SQLite database never holds a usable plain-text secret.
/// Implemented with direct crypt32 calls so no extra package is needed.
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    public const string SchemeName = "dpapi-user-v1";

    private const int CryptProtectUiForbidden = 0x1;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Maswadda.SecretElement.v1");

    public string Scheme => SchemeName;

    /// <summary>True on Windows, where DPAPI exists.</summary>
    public static bool IsSupported => OperatingSystem.IsWindows();

    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        EnsureSupported();
        byte[] clear = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            return Convert.ToBase64String(Transform(clear, protect: true));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    public string Unprotect(string protectedValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedValue);
        EnsureSupported();
        byte[] cipher = Convert.FromBase64String(protectedValue);
        byte[] clear = Transform(cipher, protect: false);
        try
        {
            return Encoding.UTF8.GetString(clear);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    private static void EnsureSupported()
    {
        if (!IsSupported)
        {
            throw new PlatformNotSupportedException("DPAPI secret protection is only available on Windows.");
        }
    }

    private static byte[] Transform(byte[] input, bool protect)
    {
        GCHandle inputHandle = GCHandle.Alloc(input, GCHandleType.Pinned);
        GCHandle entropyHandle = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        DataBlob output = default;
        try
        {
            DataBlob inputBlob = new(input.Length, inputHandle.AddrOfPinnedObject());
            DataBlob entropyBlob = new(Entropy.Length, entropyHandle.AddrOfPinnedObject());
            bool ok = protect
                ? CryptProtectData(ref inputBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output)
                : CryptUnprotectData(ref inputBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output);
            if (!ok)
            {
                throw new CryptographicException(
                    protect ? "DPAPI could not protect the secret." : "DPAPI could not decrypt the secret.",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }

            byte[] result = new byte[output.Length];
            Marshal.Copy(output.Data, result, 0, output.Length);
            return result;
        }
        finally
        {
            if (output.Data != IntPtr.Zero)
            {
                if (!protect)
                {
                    ZeroUnmanaged(output.Data, output.Length);
                }

                LocalFree(output.Data);
            }

            inputHandle.Free();
            entropyHandle.Free();
        }
    }

    private static void ZeroUnmanaged(IntPtr data, int length)
    {
        for (int i = 0; i < length; i++)
        {
            Marshal.WriteByte(data, i, 0);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DataBlob(int length, IntPtr data)
    {
        public readonly int Length = length;
        public readonly IntPtr Data = data;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        IntPtr description,
        ref DataBlob optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        int flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr description,
        ref DataBlob optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        int flags,
        out DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr handle);
}
