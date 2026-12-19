using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentResults;
using Microsoft.Win32;
using WindowsUtils.Core.Security;

namespace WindowsUtils.Core.SystemInfo;

/// <summary>One Windows service. <see cref="ExecutablePath"/> is the file that runs its code: the service DLL
/// for services hosted in svchost.exe, otherwise the program in its command line. <see cref="Warnings"/>
/// holds English reasons it looks suspicious (empty = nothing found).</summary>
public sealed record ServiceEntry(
    string Name,
    string DisplayName,
    string State,
    string StartMode,
    string Account,
    string CommandLine,
    string? ExecutablePath,
    FileSignature? Signature,
    IReadOnlyList<string> Warnings)
{
    public bool IsSuspicious => Warnings.Count > 0;
}

/// <summary>One scheduled task. <see cref="Triggers"/> are English trigger kinds ("At logon", "Daily", ...),
/// <see cref="Action"/> the command (or COM handler) it runs.</summary>
public sealed record ScheduledTaskEntry(
    string Name,
    string Path,
    string State,
    IReadOnlyList<string> Triggers,
    DateTime? LastRun,
    DateTime? NextRun,
    string LastResult,
    string Action,
    string RunAs,
    string Author,
    string? ExecutablePath,
    FileSignature? Signature,
    IReadOnlyList<string> Warnings)
{
    public bool IsSuspicious => Warnings.Count > 0;
}

/// <summary>Scheduled tasks plus how many task folders could not be read (they need Administrator).</summary>
public sealed record ScheduledTaskList(IReadOnlyList<ScheduledTaskEntry> Tasks, int UnreadableFolders);

/// <summary>English warning texts shared by services and tasks (the UI translates them with L.V).</summary>
public static class SuspicionReasons
{
    public const string FileNotFound = "File not found";
    public const string Unsigned = "Unsigned";
    public const string InvalidSignature = "Invalid signature";
    public const string UserWritableFolder = "Runs from a user-writable folder";
    public const string UnquotedPath = "Unquoted path with spaces";
    public const string EncodedCommand = "Encoded or downloaded command";

    internal static List<string> For(string? executable, FileSignature? signature)
    {
        var warnings = new List<string>();
        if (executable is null)
            return warnings;
        if (signature?.State == FileSignature.NotFound)
            warnings.Add(FileNotFound);
        else if (signature?.State == FileSignature.Unsigned)
            warnings.Add(Unsigned);
        else if (signature?.State == FileSignature.Invalid)
            warnings.Add(InvalidSignature);
        if (ExecutablePaths.IsInUserWritableFolder(executable))
            warnings.Add(UserWritableFolder);
        return warnings;
    }
}

/// <summary>
/// Read-only list of Windows services from WMI (Win32_Service) with the Authenticode signature of the
/// code each one runs. Slow (signature checks): call off the UI thread.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsServices
{
    public static Result<IReadOnlyList<ServiceEntry>> Get(CancellationToken cancellationToken = default)
    {
        var rows = Wmi.Query(@"root\cimv2",
            "SELECT Name, DisplayName, State, StartMode, DelayedAutoStart, StartName, PathName FROM Win32_Service",
            "Name", "DisplayName", "State", "StartMode", "DelayedAutoStart", "StartName", "PathName");
        if (rows is null)
            return Result.Fail("Could not read the services list from WMI (Win32_Service).");

        var services = rows.Select(r =>
        {
            var name = r[0] ?? "";
            var commandLine = r[6] ?? "";
            var exe = ExecutablePaths.FromCommandLine(commandLine, out var unquoted);
            // svchost.exe only hosts the service: the code that runs is its ServiceDll.
            if (exe is not null && Path.GetFileName(exe).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase)
                && (ServiceDll(name) ?? ServiceDll(TemplateName(name))) is { } dll)
                exe = dll;
            return (Row: r, Name: name, CommandLine: commandLine, Exe: exe, Unquoted: unquoted);
        }).ToList();

        var signatures = SignatureCheck.Run(services.Select(s => s.Exe), cancellationToken);

        return services.Select(s =>
            {
                var signature = s.Exe is null ? null : signatures.GetValueOrDefault(s.Exe);
                var warnings = SuspicionReasons.For(s.Exe, signature);
                if (s.Unquoted)
                    warnings.Add(SuspicionReasons.UnquotedPath);
                return new ServiceEntry(
                    s.Name,
                    s.Row[1] ?? s.Name,
                    s.Row[2] ?? "Unknown",
                    StartModeName(s.Row[3], s.Row[4]),
                    s.Row[5] ?? "",
                    s.CommandLine,
                    s.Exe,
                    signature,
                    warnings);
            })
            .OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static string StartModeName(string? mode, string? delayed) => mode switch
    {
        "Auto" => delayed == "True" ? "Automatic (delayed)" : "Automatic",
        "Manual" => "Manual",
        "Disabled" => "Disabled",
        "Boot" => "Boot",
        "System" => "System",
        _ => mode ?? "Unknown",
    };

    // Per-user services ("CDPUserSvc_5952c") take their settings from the template service ("CDPUserSvc").
    private static string TemplateName(string serviceName) =>
        serviceName.LastIndexOf('_') is > 0 and var underscore ? serviceName[..underscore] : serviceName;

    private static string? ServiceDll(string serviceName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}\Parameters")
                ?? Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            return key?.GetValue("ServiceDll") is string dll ? ExecutablePaths.FromPath(dll) : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

/// <summary>
/// Read-only list of scheduled tasks through the Task Scheduler COM API (Schedule.Service), all folders
/// including hidden tasks. Folders the user may not read are counted, not fatal. Slow: call off the UI thread.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ScheduledTasks
{
    private const int TaskEnumHidden = 1;
    private const int ActionExec = 0;
    private const int ActionComHandler = 5;

    public static Result<ScheduledTaskList> Get(CancellationToken cancellationToken = default)
    {
        var type = Type.GetTypeFromProgID("Schedule.Service");
        if (type is null)
            return Result.Fail("The Task Scheduler COM interface (Schedule.Service) is not available.");

        object? service = null;
        try
        {
            service = Activator.CreateInstance(type);
            dynamic scheduler = service!;
            scheduler.Connect();
            var raw = new List<RawTask>();
            var unreadable = 0;
            Walk((object)scheduler.GetFolder("\\"), raw, ref unreadable, cancellationToken);

            var signatures = SignatureCheck.Run(raw.Select(t => t.Exe), cancellationToken);
            var tasks = raw.Select(t =>
                {
                    var signature = t.Exe is null ? null : signatures.GetValueOrDefault(t.Exe);
                    var warnings = SuspicionReasons.For(t.Exe, signature);
                    if (LooksEncodedOrDownloaded(t.Action))
                        warnings.Add(SuspicionReasons.EncodedCommand);
                    return new ScheduledTaskEntry(t.Name, t.Path, t.State, t.Triggers, t.LastRun, t.NextRun, t.LastResult,
                        t.Action, t.RunAs, t.Author, t.Exe, signature, warnings);
                })
                .OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new ScheduledTaskList(tasks, unreadable);
        }
        catch (COMException ex)
        {
            return Result.Fail(new ExceptionalError($"Could not read the scheduled tasks: {ex.Message}", ex));
        }
        finally
        {
            if (service is not null && Marshal.IsComObject(service))
                Marshal.FinalReleaseComObject(service);
        }
    }

    private sealed record RawTask(string Name, string Path, string State, IReadOnlyList<string> Triggers, DateTime? LastRun,
        DateTime? NextRun, string LastResult, string Action, string RunAs, string Author, string? Exe);

    private static void Walk(object folderObject, List<RawTask> tasks, ref int unreadable, CancellationToken cancellationToken)
    {
        dynamic folder = folderObject;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            foreach (dynamic task in folder.GetTasks(TaskEnumHidden))
            {
                if (Read((object)task) is RawTask entry)
                    tasks.Add(entry);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException)
        {
            unreadable++;
        }

        dynamic subfolders;
        try
        {
            subfolders = folder.GetFolders(0);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException)
        {
            return;
        }
        foreach (dynamic sub in subfolders)
            Walk((object)sub, tasks, ref unreadable, cancellationToken);
    }

    private static RawTask? Read(object taskObject)
    {
        dynamic task = taskObject;
        try
        {
            string name = task.Name;
            string path = task.Path;
            var state = (int)task.State switch { 1 => "Disabled", 2 => "Queued", 3 => "Ready", 4 => "Running", _ => "Unknown" };
            DateTime? lastRun = ValidDate((DateTime)task.LastRunTime);
            DateTime? nextRun = ValidDate((DateTime)task.NextRunTime);
            var lastResult = ResultName((int)task.LastTaskResult, lastRun is null);

            var triggers = new List<string>();
            string action = "", runAs = "", author = "";
            string? exe = null;
            try
            {
                dynamic definition = task.Definition;
                foreach (dynamic trigger in definition.Triggers)
                    triggers.Add(TriggerName((int)trigger.Type));
                foreach (dynamic a in definition.Actions)
                {
                    var kind = (int)a.Type;
                    if (kind == ActionExec)
                    {
                        string program = a.Path ?? "";
                        string arguments = a.Arguments ?? "";
                        action = (program + " " + arguments).Trim();
                        exe = ExecutablePaths.FromPath(program);
                    }
                    else if (kind == ActionComHandler)
                    {
                        string classId = a.ClassId ?? "";
                        action = $"COM handler {classId}";
                        exe = ComServerDll(classId);
                    }
                    break; // the first action is what the task is about; most have only one
                }
                runAs = (string?)definition.Principal.UserId ?? (string?)definition.Principal.GroupId ?? "";
                author = (string?)definition.RegistrationInfo.Author ?? "";
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or COMException)
            {
                // Definition not readable for this user: keep the run times.
            }

            return new RawTask(name, path, state, triggers, lastRun, nextRun, lastResult, action, runAs, author, exe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null;
        }
    }

    // The Task Scheduler reports "never" as 1899-12-30.
    private static DateTime? ValidDate(DateTime value) => value.Year < 1980 ? null : value;

    private static string ResultName(int code, bool neverRun) => (uint)code switch
    {
        0 => neverRun ? "Not yet run" : "Success",
        0x41300 => "Ready",
        0x41301 => "Running",
        0x41302 => "Disabled",
        0x41303 => "Not yet run",
        0x41306 => "Terminated",
        _ => $"0x{code:X8}",
    };

    private static string TriggerName(int type) => type switch
    {
        0 => "On an event",
        1 => "One time",
        2 => "Daily",
        3 => "Weekly",
        4 => "Monthly",
        5 => "Monthly",
        6 => "On idle",
        7 => "At task creation",
        8 => "At startup",
        9 => "At logon",
        11 => "On session change",
        _ => "Custom",
    };

    private static bool LooksEncodedOrDownloaded(string command)
    {
        string[] markers = [" -enc ", " -e ", "-encodedcommand", "frombase64string", "downloadstring", "downloadfile",
            "invoke-webrequest", "iwr ", "mshta", "http://", "https://"];
        var text = " " + command.ToLowerInvariant() + " ";
        return markers.Any(text.Contains);
    }

    private static string? ComServerDll(string classId)
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey($@"CLSID\{classId}\InprocServer32")
                ?? Registry.ClassesRoot.OpenSubKey($@"CLSID\{classId}\LocalServer32");
            return key?.GetValue(null) is string server
                ? ExecutablePaths.FromCommandLine(server, out _)
                : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

/// <summary>Verifies each distinct file once, a few in parallel (WinVerifyTrust is thread-safe).</summary>
[SupportedOSPlatform("windows")]
internal static class SignatureCheck
{
    public static IReadOnlyDictionary<string, FileSignature> Run(IEnumerable<string?> files, CancellationToken cancellationToken)
    {
        var distinct = files.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var results = new ConcurrentDictionary<string, FileSignature>(StringComparer.OrdinalIgnoreCase);
        Parallel.ForEach(distinct, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken },
            file => results[file] = FileSignatureVerifier.Verify(file));
        return results;
    }
}
