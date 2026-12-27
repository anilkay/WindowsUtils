using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;

namespace WindowsUtils.Core.Security;

/// <summary>Authenticode verdict for one file. <see cref="State"/> is one of the English constants below
/// (the UI translates them); <see cref="Signer"/> is the signing certificate's name when it could be read.</summary>
public sealed record FileSignature(string State, string? Signer)
{
    public const string Signed = "Signed";
    public const string SignedCatalog = "Signed (catalog)";
    public const string Unsigned = "Unsigned";
    public const string Invalid = "Invalid signature";
    public const string NotFound = "File not found";

    /// <summary>Signed with a signature Windows trusts, embedded or through a system catalog.</summary>
    public bool IsTrusted => State is Signed or SignedCatalog;
}

/// <summary>
/// Checks files with WinVerifyTrust like Explorer's "Digital Signatures" tab or sigcheck: the embedded
/// Authenticode signature first, then the system catalogs (most Windows files are catalog-signed and have
/// no embedded signature). Never checks revocation online, never shows UI, changes nothing.
/// The native structures are written field by field at pointer-size-aware offsets (arm64-safe).
/// </summary>
[SupportedOSPlatform("windows")]
public static class FileSignatureVerifier
{
    public static FileSignature Verify(string path)
    {
        if (!File.Exists(path))
            return new FileSignature(FileSignature.NotFound, null);

        var embedded = VerifyEmbedded(path);
        if (embedded == 0)
            return new FileSignature(FileSignature.Signed, SignerOf(path));
        if (!IsNoSignature(embedded))
            return new FileSignature(FileSignature.Invalid, SignerOf(path));

        var (catalogResult, catalogPath) = VerifyCatalog(path);
        if (catalogResult == 0)
            return new FileSignature(FileSignature.SignedCatalog, catalogPath is null ? null : SignerOf(catalogPath));
        return new FileSignature(catalogResult is null || IsNoSignature(catalogResult.Value) ? FileSignature.Unsigned : FileSignature.Invalid, null);
    }

    private static bool IsNoSignature(int hr) =>
        (uint)hr is TrustENoSignature or TrustESubjectFormUnknown or TrustEProviderUnknown;

    private static string? SignerOf(string signedFile)
    {
        try
        {
#pragma warning disable SYSLIB0057 // Reads the signer certificate of an Authenticode/catalog file; there is no replacement API.
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(signedFile));
#pragma warning restore SYSLIB0057
            var name = cert.GetNameInfo(X509NameType.SimpleName, false);
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ---- WinVerifyTrust ------------------------------------------------------------------

    private const uint TrustENoSignature = 0x800B0100;
    private const uint TrustESubjectFormUnknown = 0x800B0003;
    private const uint TrustEProviderUnknown = 0x800B0001;

    private const int WtdUiNone = 2;
    private const int WtdRevokeNone = 0;
    private const int WtdChoiceFile = 1;
    private const int WtdChoiceCatalog = 2;
    private const int WtdStateActionVerify = 1;
    private const int WtdStateActionClose = 2;
    private const int WtdRevocationCheckNone = 0x10;
    private const int WtdCacheOnlyUrlRetrieval = 0x1000;

    private const uint GenericRead = 0x80000000;
    private const uint FileShareReadWriteDelete = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x80;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private static readonly int P = IntPtr.Size;

    // WINTRUST_FILE_INFO: DWORD cbStruct; LPCWSTR pcwszFilePath; HANDLE hFile; GUID* pgKnownSubject.
    private static readonly Layout FileInfoLayout = new(4, P, P, P);

    // WINTRUST_CATALOG_INFO: DWORD cbStruct; DWORD dwCatalogVersion; LPCWSTR pcwszCatalogFilePath;
    // LPCWSTR pcwszMemberTag; LPCWSTR pcwszMemberFilePath; HANDLE hMemberFile; BYTE* pbCalculatedFileHash;
    // DWORD cbCalculatedFileHash; PCCTL_CONTEXT pcCatalogContext; HCATADMIN hCatAdmin.
    private static readonly Layout CatalogInfoLayout = new(4, 4, P, P, P, P, P, 4, P, P);

    // WINTRUST_DATA: DWORD cbStruct; LPVOID pPolicyCallbackData; LPVOID pSIPClientData; DWORD dwUIChoice;
    // DWORD fdwRevocationChecks; DWORD dwUnionChoice; union pointer; DWORD dwStateAction; HANDLE hWVTStateData;
    // WCHAR* pwszURLReference; DWORD dwProvFlags; DWORD dwUIContext; WINTRUST_SIGNATURE_SETTINGS* pSignatureSettings.
    private static readonly Layout DataLayout = new(4, P, P, 4, 4, 4, P, 4, P, P, 4, 4, P);

    private static int VerifyEmbedded(string path)
    {
        var pathPtr = Marshal.StringToHGlobalUni(path);
        var fileInfo = FileInfoLayout.Allocate();
        try
        {
            Marshal.WriteInt32(fileInfo, FileInfoLayout[0], FileInfoLayout.Size);
            Marshal.WriteIntPtr(fileInfo, FileInfoLayout[1], pathPtr);
            return Run(WtdChoiceFile, fileInfo);
        }
        finally
        {
            Marshal.FreeHGlobal(fileInfo);
            Marshal.FreeHGlobal(pathPtr);
        }
    }

    // Returns null when no catalog lists the file's hash (= unsigned), with the catalog's path on success.
    private static (int? Result, string? CatalogPath) VerifyCatalog(string path)
    {
        var file = CreateFileW(path, GenericRead, FileShareReadWriteDelete, IntPtr.Zero, OpenExisting, FileAttributeNormal, IntPtr.Zero);
        if (file == InvalidHandleValue || file == IntPtr.Zero)
            return (null, null);
        try
        {
            // Windows 10+ catalogs use SHA-256 member tags; older ones SHA-1.
            foreach (var algorithm in new[] { "SHA256", "SHA1" })
            {
                var result = VerifyCatalog(path, file, algorithm);
                if (result.Result is not null)
                    return result;
            }
            return (null, null);
        }
        finally
        {
            CloseHandle(file);
        }
    }

    private static (int? Result, string? CatalogPath) VerifyCatalog(string path, IntPtr file, string algorithm)
    {
        if (!CryptCATAdminAcquireContext2(out var catAdmin, IntPtr.Zero, algorithm, IntPtr.Zero, 0))
            return (null, null);
        var catInfo = IntPtr.Zero;
        try
        {
            var hashSize = 0;
            CryptCATAdminCalcHashFromFileHandle2(catAdmin, file, ref hashSize, null, 0);
            if (hashSize <= 0 || hashSize > 256)
                return (null, null);
            var hash = new byte[hashSize];
            if (!CryptCATAdminCalcHashFromFileHandle2(catAdmin, file, ref hashSize, hash, 0))
                return (null, null);

            var previous = IntPtr.Zero;
            catInfo = CryptCATAdminEnumCatalogFromHash(catAdmin, hash, hashSize, 0, ref previous);
            if (catInfo == IntPtr.Zero)
                return (null, null);

            // CATALOG_INFO: DWORD cbStruct; WCHAR wszCatalogFile[MAX_PATH].
            const int catalogInfoSize = 4 + 260 * 2;
            var info = Marshal.AllocHGlobal(catalogInfoSize);
            string catalogPath;
            try
            {
                Marshal.WriteInt32(info, 0, catalogInfoSize);
                if (!CryptCATCatalogInfoFromContext(catInfo, info, 0))
                    return (null, null);
                catalogPath = Marshal.PtrToStringUni(info + 4) ?? "";
            }
            finally
            {
                Marshal.FreeHGlobal(info);
            }

            var tag = Convert.ToHexString(hash);
            var catalogPathPtr = Marshal.StringToHGlobalUni(catalogPath);
            var tagPtr = Marshal.StringToHGlobalUni(tag);
            var memberPathPtr = Marshal.StringToHGlobalUni(path);
            var hashPtr = Marshal.AllocHGlobal(hashSize);
            var catalog = CatalogInfoLayout.Allocate();
            try
            {
                Marshal.Copy(hash, 0, hashPtr, hashSize);
                Marshal.WriteInt32(catalog, CatalogInfoLayout[0], CatalogInfoLayout.Size);
                Marshal.WriteIntPtr(catalog, CatalogInfoLayout[2], catalogPathPtr);
                Marshal.WriteIntPtr(catalog, CatalogInfoLayout[3], tagPtr);
                Marshal.WriteIntPtr(catalog, CatalogInfoLayout[4], memberPathPtr);
                Marshal.WriteIntPtr(catalog, CatalogInfoLayout[5], file);
                Marshal.WriteIntPtr(catalog, CatalogInfoLayout[6], hashPtr);
                Marshal.WriteInt32(catalog, CatalogInfoLayout[7], hashSize);
                Marshal.WriteIntPtr(catalog, CatalogInfoLayout[9], catAdmin);
                return (Run(WtdChoiceCatalog, catalog), catalogPath);
            }
            finally
            {
                Marshal.FreeHGlobal(catalog);
                Marshal.FreeHGlobal(hashPtr);
                Marshal.FreeHGlobal(memberPathPtr);
                Marshal.FreeHGlobal(tagPtr);
                Marshal.FreeHGlobal(catalogPathPtr);
            }
        }
        finally
        {
            if (catInfo != IntPtr.Zero)
                CryptCATAdminReleaseCatalogContext(catAdmin, catInfo, 0);
            CryptCATAdminReleaseContext(catAdmin, 0);
        }
    }

    // Verify, then always close the state data the verify call allocated.
    private static int Run(int unionChoice, IntPtr unionData)
    {
        var data = DataLayout.Allocate();
        try
        {
            Marshal.WriteInt32(data, DataLayout[0], DataLayout.Size);
            Marshal.WriteInt32(data, DataLayout[3], WtdUiNone);
            Marshal.WriteInt32(data, DataLayout[4], WtdRevokeNone);
            Marshal.WriteInt32(data, DataLayout[5], unionChoice);
            Marshal.WriteIntPtr(data, DataLayout[6], unionData);
            Marshal.WriteInt32(data, DataLayout[7], WtdStateActionVerify);
            Marshal.WriteInt32(data, DataLayout[10], WtdRevocationCheckNone | WtdCacheOnlyUrlRetrieval);
            var action = GenericVerifyV2;
            var result = WinVerifyTrust(IntPtr.Zero, ref action, data);

            Marshal.WriteInt32(data, DataLayout[7], WtdStateActionClose);
            WinVerifyTrust(IntPtr.Zero, ref action, data);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(data);
        }
    }

    /// <summary>Field offsets of a C struct with natural alignment (each field aligned to its own size).</summary>
    private sealed class Layout
    {
        private readonly int[] _offsets;

        public Layout(params int[] fieldSizes)
        {
            _offsets = new int[fieldSizes.Length];
            int offset = 0, maxAlign = 1;
            for (var i = 0; i < fieldSizes.Length; i++)
            {
                var size = fieldSizes[i];
                offset = (offset + size - 1) / size * size;
                _offsets[i] = offset;
                offset += size;
                maxAlign = Math.Max(maxAlign, size);
            }
            Size = (offset + maxAlign - 1) / maxAlign * maxAlign;
        }

        public int Size { get; }

        public int this[int field] => _offsets[field];

        /// <summary>Zero-filled native memory of this struct's size; free with Marshal.FreeHGlobal.</summary>
        public IntPtr Allocate()
        {
            var ptr = Marshal.AllocHGlobal(Size);
            for (var i = 0; i < Size; i++)
                Marshal.WriteByte(ptr, i, 0);
            return ptr;
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, IntPtr data);

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminAcquireContext2(out IntPtr catAdmin, IntPtr subsystem, string hashAlgorithm,
        IntPtr strongHashPolicy, uint flags);

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr catAdmin, IntPtr file, ref int hashSize,
        byte[]? hash, uint flags);

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr catAdmin, byte[] hash, int hashSize, uint flags,
        ref IntPtr previousCatInfo);

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATCatalogInfoFromContext(IntPtr catInfo, IntPtr catalogInfo, uint flags);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr catAdmin, IntPtr catInfo, uint flags);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseContext(IntPtr catAdmin, uint flags);
}
