using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using FluentResults;

namespace WindowsUtils.Core.IO;

/// <summary>A process that has a file open, as reported by the Windows Restart Manager.</summary>
public sealed record FileLockEntry(
    int ProcessId,
    string ProcessName,
    string AppName,
    string ServiceName,
    string ApplicationType);

/// <summary>
/// Finds the processes that currently have a file open through the Windows Restart Manager
/// (rstrtmgr.dll: RmStartSession, RmRegisterResources, RmGetList, RmEndSession). Read-only: it only
/// asks who is using the file and never closes a handle or restarts a process. The native
/// RM_PROCESS_INFO entries are read as raw bytes at fixed offsets (DWORDs and UTF-16 text only), so
/// there is no struct layout that could differ between x64 and arm64.
/// </summary>
[SupportedOSPlatform("windows")]
public static class FileLocks
{
    private const uint ErrorSuccess = 0;
    private const uint ErrorSemTimeout = 121;
    private const uint ErrorMoreData = 234;
    private const int MaxProcesses = 4096;

    // One RM_PROCESS_INFO:
    //   0   RM_UNIQUE_PROCESS { DWORD dwProcessId; FILETIME ProcessStartTime (two DWORDs); } (12 bytes)
    //   12  WCHAR strAppName[256]         (512 bytes)
    //   524 WCHAR strServiceShortName[64] (128 bytes)
    //   652 RM_APP_TYPE ApplicationType    (int)
    //   656 ULONG AppStatus                (4 bytes)
    //   660 DWORD TSSessionId              (4 bytes)
    //   664 BOOL bRestartable              (4 bytes)
    private const int EntrySize = 668;
    private const int OffProcessId = 0;
    private const int OffAppName = 12;
    private const int OffServiceName = 524;
    private const int OffApplicationType = 652;
    private const int AppNameChars = 256;
    private const int ServiceNameChars = 64;

    /// <summary>Processes that have <paramref name="path"/> open, sorted by process name and PID.
    /// Fails when the file does not exist or the Restart Manager cannot be queried.</summary>
    public static Result<IReadOnlyList<FileLockEntry>> Get(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path))
            return Result.Fail("No file path was given.");
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Result.Fail($"Invalid file path: {path}");
        }
        if (!File.Exists(fullPath))
            return Result.Fail($"File not found: {path}");

        var sessionKey = new char[33];
        uint session = 0;
        uint status = ErrorSemTimeout;
        for (var attempt = 0; attempt < 5 && status == ErrorSemTimeout; attempt++)
        {
            if (attempt > 0)
                Thread.Sleep(100); // another Restart Manager session was starting at the same moment
            cancellationToken.ThrowIfCancellationRequested();
            status = RmStartSession(out session, 0, sessionKey);
        }
        if (status != ErrorSuccess)
            return Failure<IReadOnlyList<FileLockEntry>>("Could not start a Restart Manager session", status);
        try
        {
            status = RmRegisterResources(session, 1, [fullPath], 0, IntPtr.Zero, 0, null);
            if (status != ErrorSuccess)
                return Failure<IReadOnlyList<FileLockEntry>>("Could not register the file with the Restart Manager", status);
            return ListProcesses(session, cancellationToken);
        }
        finally
        {
            _ = RmEndSession(session);
        }
    }

    // RmGetList with no buffer asks how many entries are needed (ERROR_MORE_DATA + needed), then the
    // call repeats with a buffer of that size. The loop covers a process opening the file in between.
    private static Result<IReadOnlyList<FileLockEntry>> ListProcesses(uint session, CancellationToken cancellationToken)
    {
        uint needed = 0, count = 0;
        var buffer = IntPtr.Zero;
        try
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var status = RmGetList(session, ref needed, ref count, buffer, out _);
                if (status == ErrorMoreData)
                {
                    if (needed == 0 || needed > MaxProcesses)
                        return Result.Fail<IReadOnlyList<FileLockEntry>>($"The Restart Manager reported an unreasonable number of processes ({needed}).");
                    count = needed;
                    if (buffer != IntPtr.Zero)
                        Marshal.FreeHGlobal(buffer);
                    buffer = Marshal.AllocHGlobal((int)needed * EntrySize);
                    continue;
                }
                if (status != ErrorSuccess)
                    return Failure<IReadOnlyList<FileLockEntry>>("Could not list the processes using the file", status);
                if (buffer == IntPtr.Zero || count == 0)
                    return Result.Ok<IReadOnlyList<FileLockEntry>>([]);

                var bytes = new byte[(int)count * EntrySize];
                Marshal.Copy(buffer, bytes, 0, bytes.Length);
                return Result.Ok<IReadOnlyList<FileLockEntry>>(ParseEntries(bytes, (int)count));
            }
            return Result.Fail<IReadOnlyList<FileLockEntry>>("The list of processes kept changing; try again.");
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
        }
    }

    private static List<FileLockEntry> ParseEntries(byte[] bytes, int count)
    {
        var names = new Dictionary<int, string>();
        var entries = new List<FileLockEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = i * EntrySize;
            var pid = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + OffProcessId, 4));
            var type = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + OffApplicationType, 4));
            var appName = FixedString(bytes, offset + OffAppName, AppNameChars);
            var processName = ProcessName(pid, names);
            if (processName.Length == 0)
                processName = appName.Length > 0 ? appName : "?"; // exited or access denied: use the Restart Manager name
            entries.Add(new FileLockEntry(
                pid,
                processName,
                appName,
                FixedString(bytes, offset + OffServiceName, ServiceNameChars),
                AppTypeName(type)));
        }
        return entries
            .OrderBy(e => e.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.ProcessId)
            .ToList();
    }

    private static string FixedString(byte[] bytes, int offset, int maxChars)
    {
        var text = Encoding.Unicode.GetString(bytes, offset, maxChars * 2);
        var end = text.IndexOf('\0');
        return end >= 0 ? text[..end] : text;
    }

    private static string AppTypeName(int type) => type switch
    {
        1 => "Main window",
        2 => "Other window",
        3 => "Windows service",
        4 => "Explorer",
        5 => "Console",
        1000 => "Critical process",
        _ => "Other",
    };

    // Best effort: the process may have exited, or belong to another user (access denied).
    private static string ProcessName(int pid, Dictionary<int, string> cache)
    {
        if (cache.TryGetValue(pid, out var name))
            return name;
        name = pid switch
        {
            0 => "System Idle Process",
            4 => "System",
            _ => TryGetProcessName(pid),
        };
        cache[pid] = name;
        return name;
    }

    private static string TryGetProcessName(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return "";
        }
    }

    private static Result<T> Failure<T>(string what, uint status)
    {
        var exception = new Win32Exception((int)status);
        return Result.Fail<T>(new ExceptionalError($"{what}: {exception.Message} (error {status}).", exception));
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RmStartSession(out uint sessionHandle, uint sessionFlags, [Out] char[] sessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RmRegisterResources(uint sessionHandle, uint nFiles, string[] fileNames,
        uint nApplications, IntPtr applications, uint nServices, string[]? serviceNames);

    [DllImport("rstrtmgr.dll", SetLastError = true)]
    private static extern uint RmGetList(uint sessionHandle, ref uint procInfoNeeded, ref uint procInfo,
        IntPtr affectedApps, out uint rebootReasons);

    [DllImport("rstrtmgr.dll")]
    private static extern uint RmEndSession(uint sessionHandle);
}
