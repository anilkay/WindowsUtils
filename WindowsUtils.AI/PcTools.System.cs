using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FluentResults;
using WindowsUtils.Core;
using WindowsUtils.Core.SystemInfo;

namespace WindowsUtils.AI;

public static partial class PcTools
{
    [Description("Gets the current date and time on this PC.")]
    public static string GetCurrentTime() => Run(() => DateTime.Now.ToString("F"));

    [Description("Gets system info: machine, user, OS and architecture, CPU name, logical processors, "
        + "total/available RAM and RAM in use, uptime, system directory, screen resolution, the .NET runtime, "
        + "installed PowerShell versions and whether WSL2 is available.")]
    public static string GetSystemInfo() => Run(() =>
    {
        var lines = new List<string>
        {
            $"Machine: {Environment.MachineName}",
            $"User: {Environment.UserName}",
            $"OS: {Environment.OSVersion} (64-bit OS: {Environment.Is64BitOperatingSystem})",
            $"OS Architecture: {RuntimeInformation.OSArchitecture}",
            $"CPU: {SystemDetails.CpuName()}",
            $"Processors: {Environment.ProcessorCount}",
        };

        var (total, available) = SystemDetails.Memory();
        if (total > 0)
        {
            lines.Add($"Total RAM: {ByteFormatter.FormatBytes((long)total)}");
            lines.Add($"Available RAM: {ByteFormatter.FormatBytes((long)available)}");
            lines.Add($"RAM In Use: {100 - available * 100.0 / total:0.#}%");
        }

        var uptime = SystemDetails.Uptime();
        lines.Add($"System Uptime: {(int)uptime.TotalDays} days, {uptime.Hours}h {uptime.Minutes}m");

        var systemDirectory = SystemDetails.GetSystemDirectory();
        if (systemDirectory.Length > 0)
            lines.Add($"System Directory: {systemDirectory}");

        var (width, height) = SystemDetails.ScreenSize();
        if (width > 0 && height > 0)
            lines.Add($"Screen Resolution: {width} x {height}");

        var powershell = PowerShellDetector.Find();
        lines.Add(powershell.Count == 0
            ? "PowerShell: Not installed"
            : $"PowerShell: {string.Join("; ", powershell.Select(p => $"{p.Display} at {p.Home} [{p.Source}]"))}");
        lines.Add($"WSL: {WslDetector.Get().Display}");

        lines.Add($"Runtime: {Environment.Version}");
        lines.Add($"Framework: {RuntimeInformation.FrameworkDescription}");
        return Lines(lines);
    });

    [Description("Gets the installed .NET Framework version(s) (4.5-4.8.1 from the v4 Release value, plus older "
        + "side-by-side 3.5/3.0/2.0/1.1 installs): version, build number, folder and registry key. "
        + "The first one listed is the newest. This is .NET Framework, not modern .NET (5+). Read-only.")]
    public static string GetNetFrameworkVersion() =>
        DescribeRuntimes(NetFrameworkDetector.Find, ".NET Framework", @"the NET Framework Setup\NDP registry keys");

    [Description("Gets the installed Java version(s) (JDK/JRE): version, vendor, install folder and where it was found "
        + "(JAVA_HOME, registry or PATH). The first one listed is the default. Read-only.")]
    public static string GetJavaVersion() =>
        DescribeRuntimes(JavaDetector.Find, "Java", "JAVA_HOME, the registry or PATH");

    [Description("Gets the installed Python version(s): version, vendor, install folder and where it was found "
        + "(PATH, PEP 514 registry keys as listed by the py launcher, the Python install manager, or pyenv). "
        + "The first one listed is the default. Read-only.")]
    public static string GetPythonVersion() =>
        DescribeRuntimes(PythonDetector.Find, "Python", "PATH, the registry, the Python install manager or pyenv");

    [Description("Gets the installed Node.js version(s): version, install folder and where it was found "
        + "(PATH, installer registry key, nvm, Volta or fnm). The first one listed is the default. Read-only.")]
    public static string GetNodeVersion() =>
        DescribeRuntimes(NodeDetector.Find, "Node.js", "PATH, the registry, nvm, Volta or fnm");

    private static string DescribeRuntimes(Func<IReadOnlyList<RuntimeInstallation>> find, string name, string searched) =>
        Run(() =>
        {
            var installs = find();
            if (installs.Count == 0)
                return $"{name} is not installed (nothing found via {searched}).";
            return Lines(installs.Take(20).Select((r, i) =>
                $"{(i == 0 ? "Default: " : "")}{r.Display} at {r.Home} [{r.Source}]"));
        });

    [Description("Checks which optional Windows features are enabled: Telnet Client/Server, TFTP, IIS (and its W3SVC service), "
        + "IIS FTP, SMB 1.0, Hyper-V, WSL, Virtual Machine Platform, Windows Sandbox, .NET Framework 3.5, OpenSSH Server. Read-only.")]
    public static string GetWindowsFeatures() => Run(() =>
        Result.Ok(WindowsFeatures.Get())
            .Bind(features => features.Count == 0
                ? Result.Fail<string>("(could not read Windows features)")
                : Lines(features.Select(f => $"{f.Name} [{f.Id}]: {f.Display}"))));

    [Description("Lists the top running processes by memory usage.")]
    public static string GetProcesses(
        [Description("Maximum number of processes to return (1-30).")] int maxProcesses = 10) => Run(() =>
    {
        var rows = new List<(string Name, int Id, long Mb)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                long mb;
                try
                {
                    mb = process.WorkingSet64 / 1024 / 1024;
                }
                catch
                {
                    continue;
                }
                rows.Add((process.ProcessName, process.Id, mb));
            }
        }
        return Lines(rows.OrderByDescending(r => r.Mb).Take(Math.Clamp(maxProcesses, 1, 30))
            .Select(r => $"{r.Name} (Id {r.Id}, {r.Mb} MB)"));
    });

    [Description("Battery and power report: power source (AC or battery), charge %, charging state, time remaining, "
        + "battery saver, the active power plan, and per battery its design and full-charge capacity, health % (wear), "
        + "cycle count and chemistry. Read-only.")]
    public static string GetBatteryReport() => Run(() =>
    {
        var report = PowerInfo.Get();
        var lines = new List<string>
        {
            $"Power source: {report.PowerSource}",
            $"Power plan: {report.PowerPlan ?? "unknown"}",
            $"Battery saver: {(report.BatterySaverOn ? "on" : "off")}",
        };
        if (!report.HasBattery)
        {
            lines.Add("Battery: none detected (desktop, server or virtual machine).");
            return Lines(lines);
        }
        lines.Add($"Charge: {(report.ChargePercent is int p ? $"{p}%" : "unknown")}, {report.ChargeState}");
        if (report.TimeRemaining is TimeSpan t)
            lines.Add($"Time remaining: {(int)t.TotalHours}h {t.Minutes}m");
        foreach (var b in report.Batteries)
        {
            lines.Add($"{b.Name}{(b.Manufacturer is null ? "" : $" ({b.Manufacturer})")}{(b.Chemistry is null ? "" : $", {b.Chemistry}")}: "
                + $"design {b.DesignCapacity?.ToString("N0") ?? "?"} mWh, full charge {b.FullChargeCapacity?.ToString("N0") ?? "?"} mWh, "
                + $"health {(b.HealthPercent is double h ? $"{h:0.#}%" : "unknown")}, cycles {b.CycleCount?.ToString() ?? "unknown"}"
                + (b.RateMilliwatts is long r ? $", {b.State?.ToLowerInvariant()} at {r / 1000.0:0.0} W" : ""));
        }
        return Lines(lines);
    });

    [Description("Lists installed programs (as in Apps / Programs and Features, from the registry Uninstall keys): "
        + "name, version, publisher, size and install date. Sort by name, size (largest first) or date (newest first). Read-only.")]
    public static string GetInstalledPrograms(
        [Description("Sort order: name, size or date.")] string sortBy = "name",
        [Description("Only programs whose name or publisher contains this text (empty = all).")] string filter = "",
        [Description("Maximum programs to return (1-200).")] int maxResults = 50) => Run(() =>
    {
        IEnumerable<InstalledProgram> programs = InstalledPrograms.Get();
        if (!string.IsNullOrWhiteSpace(filter))
        {
            var text = filter.Trim();
            programs = programs.Where(p => p.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || p.Publisher.Contains(text, StringComparison.OrdinalIgnoreCase));
        }
        programs = sortBy.Trim().ToLowerInvariant() switch
        {
            "size" => programs.OrderByDescending(p => p.SizeBytes ?? -1),
            "date" or "installed" or "installdate" => programs.OrderByDescending(p => p.InstallDate ?? DateTime.MinValue),
            _ => programs,
        };
        var list = programs.ToList();
        if (list.Count == 0)
            return string.IsNullOrWhiteSpace(filter) ? "(no installed programs found)" : $"(no installed programs match '{filter}')";

        maxResults = Math.Clamp(maxResults, 1, 200);
        var lines = list.Take(maxResults).Select(p =>
            $"{p.Name}{(p.Version.Length > 0 && !p.Name.Contains(p.Version, StringComparison.OrdinalIgnoreCase) ? $" {p.Version}" : "")}"
            + (p.Publisher.Length > 0 ? $" ({p.Publisher})" : "")
            + $", size {(p.SizeBytes is long s ? ByteFormatter.FormatBytes(s) : "unknown")}"
            + $", installed {p.InstallDate?.ToString("d") ?? "unknown"}");
        var more = list.Count > maxResults ? $"{Environment.NewLine}... {list.Count - maxResults} more" : "";
        return $"{list.Count} programs:{Environment.NewLine}" + Lines(lines) + more;
    });

    [Description("Lists programs registered to start with Windows (registry Run and RunOnce keys). Read-only.")]
    public static string GetStartupPrograms() => Run(() =>
    {
        var entries = StartupPrograms.GetEntries();
        if (entries.Count == 0)
            return "(no startup programs found)";
        return Lines(entries.Select(e =>
        {
            var command = e.Command.Length <= 300 ? e.Command : e.Command[..300] + "...";
            return $"{e.Name} [{e.Location}]: {command}";
        }));
    });

    [Description("Lists the local user accounts on this PC: name, full name, enabled/disabled/locked, administrator or not, "
        + "last logon, password last set and description. Read-only.")]
    public static string GetLocalUsers() => Run(() =>
    {
        var accounts = LocalUsers.GetAccounts();
        if (accounts.Count == 0)
            return "(no local user accounts found)";
        return Lines(accounts.Take(100).Select(a =>
            $"{a.Name}{(a.FullName.Length > 0 ? $" ({a.FullName})" : "")}: {LocalUsers.FormatStatus(a)}, {LocalUsers.FormatType(a)}, "
            + $"last logon {a.LastLogon?.ToString("g") ?? "never"}, "
            + $"password set {a.PasswordLastSet?.ToString("g") ?? "unknown"}{(a.PasswordNeverExpires ? " (never expires)" : "")}"
            + (a.Description.Length > 0 ? $", \"{a.Description}\"" : "")));
    });

    [Description("Gets the Windows Update history (newest first): date, update title, KB number, install/uninstall "
        + "and whether it succeeded or failed (with the error code). Read-only.")]
    public static string GetWindowsUpdateHistory(
        [Description("Maximum entries to return (1-200).")] int maxResults = 30,
        [Description("Only failed or aborted updates.")] bool failedOnly = false) => Run(() =>
        OperatingSystem.IsWindows()
            ? WindowsUpdateHistory.Get(failedOnly ? 1000 : Math.Clamp(maxResults, 1, 200))
                .Map(entries => DescribeUpdates(entries, Math.Clamp(maxResults, 1, 200), failedOnly))
            : NotOnWindows("Windows Update"));

    private static string DescribeUpdates(IReadOnlyList<UpdateHistoryEntry> entries, int max, bool failedOnly)
    {
        var rows = entries.Where(e => !failedOnly || !e.Succeeded).Take(max).ToList();
        if (rows.Count == 0)
            return failedOnly ? "(no failed updates in the history)" : "(the Windows Update history is empty)";
        return Lines(rows.Select(e =>
            $"{e.Date:g} {e.Operation} {e.ResultText}{(e.ErrorCode.Length > 0 ? $" ({e.ErrorCode})" : "")}: {e.Title}"));
    }

    [Description("Summarises recent critical/error (and optionally warning) events in the System and Application "
        + "event logs, grouped by log and source: count, event IDs, last time and the latest message. Read-only.")]
    public static string GetEventLogSummary(
        [Description("How many hours back to look (1-720).")] int hours = 24,
        [Description("Also include warnings, not only critical and error events.")] bool includeWarnings = true,
        [Description("Maximum groups to return (1-100).")] int maxResults = 30,
        CancellationToken cancellationToken = default) => Run(() =>
        OperatingSystem.IsWindows()
            ? EventLogSummary.Get(hours, includeWarnings, cancellationToken)
                .Map(groups => DescribeEventGroups(groups, Math.Clamp(hours, 1, 720), includeWarnings, Math.Clamp(maxResults, 1, 100)))
            : NotOnWindows("The event log"));

    private static string DescribeEventGroups(IReadOnlyList<EventSourceSummary> groups, int hours, bool includeWarnings, int max)
    {
        if (groups.Count == 0)
            return $"(no {(includeWarnings ? "critical, error or warning" : "critical or error")} events in the last {hours} hours)";
        var more = groups.Count > max ? $"{Environment.NewLine}... {groups.Count - max} more groups" : "";
        return Lines(groups.Take(max).Select(g =>
            $"{g.Level} x{g.Count} [{g.Log}] {g.Source} (IDs {g.EventIds}, last {g.Latest:g})"
            + (g.LatestMessage.Length > 0 ? $": {Truncate(g.LatestMessage, 240)}" : ""))) + more;
    }

    [Description("Gets drive/disk health for each physical disk: Windows health status, operational status, media and bus type, "
        + "size, and SMART-derived reliability counters (temperature, wear, power-on hours, uncorrected read/write errors, "
        + "failure prediction). Counters need Administrator. Read-only.")]
    public static string GetDiskHealth() => Run(() =>
        OperatingSystem.IsWindows()
            ? DiskHealth.Get().Map(DescribeDisks)
            : NotOnWindows("Disk health"));

    private static string DescribeDisks(IReadOnlyList<DiskHealthInfo> disks)
    {
        if (disks.Count == 0)
            return "(no physical disks reported)";
        var text = Lines(disks.Select(d =>
            $"Disk {d.DeviceId}: {d.Name} ({d.MediaType}, {d.BusType}, {ByteFormatter.FormatBytes(d.SizeBytes)}) "
            + $"health {d.Health}, status {d.OperationalStatus}"
            + (d.PredictsFailure is { } f ? $", SMART failure predicted: {(f ? "YES" : "no")}" : "")
            + (d.TemperatureC is { } t ? $", {t} °C" : "")
            + (d.WearPercent is { } w ? $", wear {w}%" : "")
            + (d.PowerOnHours is { } h ? $", {h} power-on hours" : "")
            + (d.ReadErrorsUncorrected is { } r ? $", uncorrected read errors {r}" : "")
            + (d.WriteErrorsUncorrected is { } we ? $", uncorrected write errors {we}" : "")));
        return disks.All(d => d.TemperatureC is null && d.PowerOnHours is null && d.WearPercent is null)
            ? text + Environment.NewLine + "(no reliability counters: run as Administrator, or the drive does not report them)"
            : text;
    }

}
