using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace Metla.Core;

/// <summary>Состояние цифровой подписи файла.</summary>
public enum SignatureState
{
    Unsigned,     // подписи нет
    Valid,        // встроенная подпись действительна
    CatalogValid, // файл подтверждён каталогом Windows (.cat)
    Invalid,      // подпись повреждена, отозвана или запрещена — файл изменён после подписания
    Untrusted,    // цепочка не доверена (самоподписанный или неизвестный центр)
    Expired,      // срок сертификата истёк, метки времени нет
}

public sealed record SignatureInfo(SignatureState State, string Signer)
{
    public static readonly SignatureInfo None = new(SignatureState.Unsigned, "");
    public bool IsValid => State is SignatureState.Valid or SignatureState.CatalogValid;
}

/// <summary>Вызовы Windows API, которых нет в .NET.</summary>
internal static class Native
{
    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsUserAnAdmin();

    // ── Корзина
    [StructLayout(LayoutKind.Sequential)]
    public struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

    public static (long size, long items) RecycleBinInfo()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
    }

    public static void EmptyRecycleBin() => SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4);

    // ── Перемещение в корзину
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    public static bool SendToRecycleBin(IEnumerable<string> paths)
    {
        var list = paths.Select(Path.GetFullPath).ToList();
        if (list.Count == 0) return true;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = 3, // FO_DELETE
            pFrom = string.Join("\0", list) + "\0",
            // ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI | WANTNUKEWARNING
            fFlags = 0x40 | 0x10 | 0x04 | 0x400 | 0x4000,
        };
        return SHFileOperation(ref op) == 0 && op.fAnyOperationsAborted == 0;
    }

    // ── Устройства: \Device\HarddiskVolume3 → C:
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string lpDeviceName, StringBuilder lpTargetPath, int ucchMax);

    public static Dictionary<string, string> DeviceMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder(1024);
        foreach (var d in DriveInfo.GetDrives())
        {
            var letter = d.Name.Substring(0, 2);
            sb.Clear();
            if (QueryDosDevice(letter, sb, sb.Capacity) != 0)
                map[sb.ToString()] = letter;
        }
        return map;
    }

    // ── Проверка цифровой подписи (WinVerifyTrust: встроенная подпись и каталоги Windows)
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_CATALOG_INFO
    {
        public uint cbStruct;
        public uint dwCatalogVersion;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszCatalogFilePath;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszMemberTag;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszMemberFilePath;
        public IntPtr hMemberFile;
        public IntPtr pbCalculatedFileHash;
        public uint cbCalculatedFileHash;
        public IntPtr pcCatalogContext;
        public IntPtr hCatAdmin;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CATALOG_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string wszCatalogFile;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

    [DllImport("wintrust.dll")]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr hStateData);

    [DllImport("wintrust.dll")]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr pProvData, uint idxSigner, [MarshalAs(UnmanagedType.Bool)] bool fCounterSigner, uint idxCounterSigner);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CertGetNameString(IntPtr pCertContext, uint dwType, uint dwFlags, IntPtr pvTypePara, StringBuilder? pszNameString, uint cchNameString);

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminAcquireContext2(out IntPtr phCatAdmin, IntPtr pgSubsystem, string? pwszHashAlgorithm, IntPtr pStrongHashPolicy, uint dwFlags);

    [DllImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseContext(IntPtr hCatAdmin, uint dwFlags);

    [DllImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr hCatAdmin, Microsoft.Win32.SafeHandles.SafeFileHandle hFile, ref uint pcbHash, byte[]? pbHash, uint dwFlags);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr hCatAdmin, byte[] pbHash, uint cbHash, uint dwFlags, IntPtr phPrevCatInfo);

    [DllImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr hCatAdmin, IntPtr hCatInfo, uint dwFlags);

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATCatalogInfoFromContext(IntPtr hCatInfo, ref CATALOG_INFO psCatInfo, uint dwFlags);

    private static Guid _verifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private const uint WTD_REVOCATION_CHECK_NONE = 0x10, WTD_CACHE_ONLY_URL_RETRIEVAL = 0x1000;
    private const uint TRUST_E_NOSIGNATURE = 0x800B0100, TRUST_E_SUBJECT_FORM_UNKNOWN = 0x800B0003, TRUST_E_PROVIDER_UNKNOWN = 0x800B0001,
                       TRUST_E_BAD_DIGEST = 0x80096010, CERT_E_REVOKED = 0x800B010C, TRUST_E_EXPLICIT_DISTRUST = 0x800B0111,
                       CERT_E_EXPIRED = 0x800B0101, CERT_E_UNTRUSTEDROOT = 0x800B0109, CERT_E_CHAINING = 0x800B010A;
    private const long MaxCatalogHash = 256L << 20; // больше — каталогом не подписывают, а хэшировать долго

    private static readonly ConcurrentDictionary<string, (long size, long time, SignatureInfo info)> SigCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>true — подпись действительна (встроенная или через каталог Windows).</summary>
    public static bool HasValidSignature(string path) => VerifySignature(path).IsValid;

    /// <summary>Проверяет подпись файла. Результат кэшируется по пути, размеру и времени изменения.</summary>
    public static SignatureInfo VerifySignature(string path)
    {
        long size, time;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return SignatureInfo.None;
            size = fi.Length;
            time = fi.LastWriteTimeUtc.Ticks;
        }
        catch { return SignatureInfo.None; }
        if (SigCache.TryGetValue(path, out var c) && c.size == size && c.time == time) return c.info;
        SignatureInfo info;
        bool cache;
        try { info = VerifyCore(path, size, out cache); }
        catch { info = SignatureInfo.None; cache = false; }
        // ошибки чтения файла (занят, нет доступа) не запоминаем — в следующий раз может получиться
        if (cache) SigCache[path] = (size, time, info);
        return info;
    }

    private const uint CRYPT_E_FILE_ERROR = 0x80092003;

    private static SignatureInfo VerifyCore(string path, long size, out bool cache)
    {
        cache = true;
        // отзыв сертификатов не проверяем: без интернета он даёт ложное «не подписан»
        uint r = VerifyEmbedded(path, true, out var signer);
        if (r is CERT_E_UNTRUSTEDROOT or CERT_E_CHAINING)
            r = VerifyEmbedded(path, false, out signer); // корневой сертификат может понадобиться докачать
        if (r == 0) return new SignatureInfo(SignatureState.Valid, signer);
        // файл не удалось прочитать — это не «подпись не доверена»
        if ((r & 0xFFFF0000) == 0x80070000 || r == CRYPT_E_FILE_ERROR)
        {
            cache = false;
            return CatalogPlace(path) && size <= MaxCatalogHash && VerifyCatalog(path) is { } c ? c : SignatureInfo.None;
        }
        bool tryCatalog = size <= MaxCatalogHash && CatalogPlace(path);
        if (r is TRUST_E_NOSIGNATURE or TRUST_E_SUBJECT_FORM_UNKNOWN or TRUST_E_PROVIDER_UNKNOWN)
            return tryCatalog ? VerifyCatalog(path) ?? SignatureInfo.None : SignatureInfo.None;
        // подпись есть, но с ней что-то не так — каталог всё равно может подтвердить файл
        if (tryCatalog && VerifyCatalog(path) is { } cat) return cat;
        if (signer.Length == 0) signer = EmbeddedSubject(path);
        var state = r switch
        {
            TRUST_E_BAD_DIGEST or CERT_E_REVOKED or TRUST_E_EXPLICIT_DISTRUST => SignatureState.Invalid,
            CERT_E_EXPIRED => SignatureState.Expired,
            _ => SignatureState.Untrusted,
        };
        return new SignatureInfo(state, signer);
    }

    // Каталогом подписаны файлы Windows, драйверов и их утилит. В других местах не ищем: хэширование файла
    // дважды (SHA256 и SHA1) заметно тормозит проверку, а копия системного файла в Temp и должна выглядеть неподписанной.
    private static readonly string[] CatalogRoots = new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetEnvironmentVariable("ProgramW6432") ?? "",
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    }.Where(x => x.Length > 3).Select(x => x.TrimEnd('\\') + "\\").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static bool CatalogPlace(string path)
    {
        var tempWin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") + "\\";
        return !path.StartsWith(tempWin, StringComparison.OrdinalIgnoreCase)
               && CatalogRoots.Any(r => path.StartsWith(r, StringComparison.OrdinalIgnoreCase));
    }

    private static uint VerifyEmbedded(string path, bool cacheOnly, out string signer)
    {
        signer = "";
        var fileInfo = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = NewTrustData(1 /* WTD_CHOICE_FILE */, pFile, cacheOnly);
            return Verify(ref data, out signer);
        }
        finally
        {
            Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
    }

    private static WINTRUST_DATA NewTrustData(uint choice, IntPtr p, bool cacheOnly) => new()
    {
        cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
        dwUIChoice = 2,          // WTD_UI_NONE
        fdwRevocationChecks = 0, // WTD_REVOKE_NONE
        dwUnionChoice = choice,
        pFile = p,
        dwStateAction = 1,       // WTD_STATEACTION_VERIFY
        dwProvFlags = WTD_REVOCATION_CHECK_NONE | (cacheOnly ? WTD_CACHE_ONLY_URL_RETRIEVAL : 0),
    };

    /// <summary>WinVerifyTrust + имя подписавшего из цепочки, которую проверила система.</summary>
    private static uint Verify(ref WINTRUST_DATA data, out string signer)
    {
        uint r = (uint)WinVerifyTrust(IntPtr.Zero, ref _verifyV2, ref data);
        signer = "";
        try { signer = SignerFromState(data.hWVTStateData); } catch { }
        data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
        WinVerifyTrust(IntPtr.Zero, ref _verifyV2, ref data);
        return r;
    }

    private static string SignerFromState(IntPtr state)
    {
        if (state == IntPtr.Zero) return "";
        var prov = WTHelperProvDataFromStateData(state);
        if (prov == IntPtr.Zero) return "";
        var sgnr = WTHelperGetProvSignerFromChain(prov, 0, false, 0);
        if (sgnr == IntPtr.Zero) return "";
        // CRYPT_PROVIDER_SGNR: cbStruct(4) FILETIME(8) csCertChain(4) pasCertChain(ptr, смещение 16)
        if (Marshal.ReadInt32(sgnr, 12) <= 0) return "";
        var chain = Marshal.ReadIntPtr(sgnr, 16);
        if (chain == IntPtr.Zero) return "";
        var cert = Marshal.ReadIntPtr(chain, IntPtr.Size); // CRYPT_PROVIDER_CERT.pCert
        if (cert == IntPtr.Zero) return "";
        var sb = new StringBuilder(256);
        return CertGetNameString(cert, 4 /* CERT_NAME_SIMPLE_DISPLAY_TYPE */, 0, IntPtr.Zero, sb, (uint)sb.Capacity) > 1 ? sb.ToString().Trim() : "";
    }

    private static string EmbeddedSubject(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057
            var subj = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path).Subject;
#pragma warning restore SYSLIB0057
            var m = System.Text.RegularExpressions.Regex.Match(subj, "CN=\"?([^,\"]+)");
            return m.Success ? m.Groups[1].Value.Trim() : subj;
        }
        catch { return ""; }
    }

    /// <summary>Подпись через каталог (.cat) — так подписана большая часть файлов Windows и драйверов.</summary>
    private static SignatureInfo? VerifyCatalog(string path)
    {
        // не удалось открыть или посчитать хэш — остаётся вердикт встроенной подписи
        try { return VerifyCatalogCore(path); }
        catch { return null; }
    }

    private static SignatureInfo? VerifyCatalogCore(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        foreach (var alg in new[] { "SHA256", null }) // null — SHA1 для старых каталогов
        {
            if (!CryptCATAdminAcquireContext2(out var admin, IntPtr.Zero, alg, IntPtr.Zero, 0)) continue;
            try
            {
                uint cb = 0;
                fs.Position = 0;
                CryptCATAdminCalcHashFromFileHandle2(admin, fs.SafeFileHandle, ref cb, null, 0);
                if (cb == 0 || cb > 256) continue;
                var hash = new byte[cb];
                fs.Position = 0;
                if (!CryptCATAdminCalcHashFromFileHandle2(admin, fs.SafeFileHandle, ref cb, hash, 0)) continue;
                var catCtx = CryptCATAdminEnumCatalogFromHash(admin, hash, cb, 0, IntPtr.Zero);
                if (catCtx == IntPtr.Zero) continue;
                try
                {
                    var ci = new CATALOG_INFO { cbStruct = (uint)Marshal.SizeOf<CATALOG_INFO>(), wszCatalogFile = "" };
                    if (!CryptCATCatalogInfoFromContext(catCtx, ref ci, 0)) continue;
                    var info = new WINTRUST_CATALOG_INFO
                    {
                        cbStruct = (uint)Marshal.SizeOf<WINTRUST_CATALOG_INFO>(),
                        pcwszCatalogFilePath = ci.wszCatalogFile,
                        pcwszMemberTag = Convert.ToHexString(hash),
                        pcwszMemberFilePath = path,
                        hMemberFile = fs.SafeFileHandle.DangerousGetHandle(),
                        hCatAdmin = admin,
                    };
                    var pHash = Marshal.AllocHGlobal(hash.Length);
                    var pInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_CATALOG_INFO>());
                    try
                    {
                        Marshal.Copy(hash, 0, pHash, hash.Length);
                        info.pbCalculatedFileHash = pHash;
                        info.cbCalculatedFileHash = cb;
                        Marshal.StructureToPtr(info, pInfo, false);
                        var data = NewTrustData(2 /* WTD_CHOICE_CATALOG */, pInfo, true);
                        if (Verify(ref data, out var signer) == 0)
                            return new SignatureInfo(SignatureState.CatalogValid, signer.Length > 0 ? signer : EmbeddedSubject(ci.wszCatalogFile));
                    }
                    finally
                    {
                        Marshal.DestroyStructure<WINTRUST_CATALOG_INFO>(pInfo);
                        Marshal.FreeHGlobal(pInfo);
                        Marshal.FreeHGlobal(pHash);
                    }
                }
                finally { CryptCATAdminReleaseCatalogContext(admin, catCtx, 0); }
            }
            finally { CryptCATAdminReleaseContext(admin, 0); }
        }
        return null;
    }

    // ── Список процессов: PID, родитель, имя (снимок Toolhelp — без прав администратора и без WMI)
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32 pe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32 pe);

    public static List<(int pid, int ppid, string name)> ProcessSnapshot()
    {
        var res = new List<(int, int, string)>();
        var snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return res;
        try
        {
            var pe = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (!Process32FirstW(snap, ref pe)) return res;
            do res.Add(((int)pe.th32ProcessID, (int)pe.th32ParentProcessID, pe.szExeFile ?? ""));
            while (Process32NextW(snap, ref pe));
        }
        finally { CloseHandle(snap); }
        return res;
    }

    // ── Командная строка и время запуска процесса (PROCESS_QUERY_LIMITED_INFORMATION, Windows 8.1+)
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr h, int infoClass, IntPtr buffer, int length, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);

    /// <summary>Путь, командная строка и время запуска (FILETIME) процесса; null — нет доступа.</summary>
    public static (string? path, string? cmd, long start) ProcessDetails(int pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return (null, null, 0);
        try
        {
            string? path = null, cmd = null;
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            if (QueryFullProcessImageName(h, 0, sb, ref size)) path = sb.ToString(0, size);
            NtQueryInformationProcess(h, 60 /* ProcessCommandLineInformation */, IntPtr.Zero, 0, out int need);
            if (need > 0 && need < 1 << 20)
            {
                var buf = Marshal.AllocHGlobal(need);
                try
                {
                    if (NtQueryInformationProcess(h, 60, buf, need, out _) == 0)
                    {
                        int len = Marshal.ReadInt16(buf) & 0xFFFF; // UNICODE_STRING.Length, байты
                        var p = Marshal.ReadIntPtr(buf, IntPtr.Size);
                        if (p != IntPtr.Zero && len > 0) cmd = Marshal.PtrToStringUni(p, len / 2);
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            long start = GetProcessTimes(h, out var c, out _, out _, out _) ? c : 0;
            return (path, cmd, start);
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Время процессора (FILETIME-тики ядра и пользователя) и время запуска; null — нет доступа.</summary>
    public static (long kernel, long user, long start)? ProcessCpuTimes(int pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        try { return GetProcessTimes(h, out var c, out _, out var k, out var u) ? (k, u, c) : null; }
        finally { CloseHandle(h); }
    }

    /// <summary>Время процессора процесса (ядро и пользователь, тики FILETIME).</summary>
    public static (long kernel, long user) ProcessCpu(int pid) => ProcessCpuTimes(pid) is { } t ? (t.kernel, t.user) : (0, 0);

    // ── Путь к exe любого процесса без открытия его дескриптора (SystemProcessIdInformation) — работает без администратора
    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

    /// <summary>Путь к exe процесса по PID даже для служб SYSTEM и защищённых процессов; null — не удалось.</summary>
    public static string? ProcessImageName(int pid, Dictionary<string, string>? map = null)
    {
        const int bufBytes = 1024;
        // SYSTEM_PROCESS_ID_INFORMATION { HANDLE ProcessId; UNICODE_STRING ImageName }
        int structSize = IntPtr.Size * 2 + IntPtr.Size; // ProcessId + (Length, MaximumLength, выравнивание) + Buffer
        var mem = Marshal.AllocHGlobal(structSize + bufBytes);
        try
        {
            var strBuf = mem + structSize;
            Marshal.WriteIntPtr(mem, 0, new IntPtr(pid));
            Marshal.WriteInt16(mem, IntPtr.Size, 0);
            Marshal.WriteInt16(mem, IntPtr.Size + 2, unchecked((short)bufBytes));
            Marshal.WriteIntPtr(mem, IntPtr.Size * 2, strBuf);
            if (NtQuerySystemInformation(88, mem, structSize, out _) != 0) return null;
            int len = Marshal.ReadInt16(mem, IntPtr.Size) & 0xFFFF;
            if (len == 0) return null;
            var dev = Marshal.PtrToStringUni(strBuf, len / 2);
            map ??= DeviceMap();
            foreach (var (d, letter) in map)
                if (dev.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase)) return letter + dev[d.Length..];
            return null;
        }
        catch { return null; }
        finally { Marshal.FreeHGlobal(mem); }
    }

    // ── Путь к exe процесса (PROCESS_QUERY_LIMITED_INFORMATION работает и для большинства процессов администратора)
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    public static string? ProcessPath(int pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally { CloseHandle(h); }
    }

    // ── Удаление занятого файла при следующей загрузке (нужны права администратора)
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string? newName, int flags);

    public static bool DeleteOnReboot(string path) => MoveFileEx(path, null, 0x4 /* MOVEFILE_DELAY_UNTIL_REBOOT */);

    // ── AMSI: проверка содержимого антивирусным движком, установленным в системе (Защитник)
    [DllImport("amsi.dll", CharSet = CharSet.Unicode)]
    public static extern int AmsiInitialize(string appName, out IntPtr amsiContext);

    [DllImport("amsi.dll")]
    public static extern void AmsiUninitialize(IntPtr amsiContext);

    [DllImport("amsi.dll")]
    public static extern int AmsiOpenSession(IntPtr amsiContext, out IntPtr session);

    [DllImport("amsi.dll")]
    public static extern void AmsiCloseSession(IntPtr amsiContext, IntPtr session);

    [DllImport("amsi.dll", CharSet = CharSet.Unicode)]
    public static extern int AmsiScanBuffer(IntPtr amsiContext, byte[] buffer, uint length, string contentName,
                                            IntPtr session, out int result);
}
