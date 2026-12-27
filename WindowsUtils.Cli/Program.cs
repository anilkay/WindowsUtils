using System.Text;
using FluentResults;
using WindowsUtils.AI;

namespace WindowsUtils.Cli;

// A command-line interface to the same read-only PC tools the WindowsUtils app and its AI
// assistant expose (PcTools). Every command inspects this PC and prints the result to stdout;
// nothing is changed — destructive actions stay in the GUI only. Long scans stop with Ctrl+C.
static class Program
{
    private const string CountArgument = "count";

    private sealed record Command(
        string Name,
        string[] Aliases,
        string Usage,
        string Summary,
        Func<string[], CancellationToken, Task<int>> Run);

    private static readonly Command[] Commands =
    [
        new("time", [], "time", "Current date and time.",
            (_, _) => Ok(PcTools.GetCurrentTime())),

        new("system", ["sysinfo"], "system", "OS, CPU, memory, .NET, PowerShell and WSL.",
            (_, _) => Ok(PcTools.GetSystemInfo())),

        new("netfx", [], "netfx", "Installed .NET Framework version(s).",
            (_, _) => Ok(PcTools.GetNetFrameworkVersion())),

        new("java", [], "java", "Installed Java (JDK/JRE).",
            (_, _) => Ok(PcTools.GetJavaVersion())),

        new("python", [], "python", "Installed Python.",
            (_, _) => Ok(PcTools.GetPythonVersion())),

        new("node", [], "node", "Installed Node.js.",
            (_, _) => Ok(PcTools.GetNodeVersion())),

        new("features", [], "features", "Enabled optional Windows features.",
            (_, _) => Ok(PcTools.GetWindowsFeatures())),

        new("processes", [], "processes [n]", "Top processes by memory usage.",
            (a, _) => Respond(OptionalInt(a, 0, "process count", 10).Map(PcTools.GetProcesses))),

        new("disks", [], "disks", "Drives with free/total space.",
            (_, _) => Ok(PcTools.GetDrives())),

        new("network", [], "network", "Network adapters, addresses and MAC.",
            (_, _) => Ok(PcTools.GetNetworkAdapters())),

        new("firewall", [], "firewall", "Enabled inbound firewall ports.",
            (_, _) => Ok(PcTools.GetFirewallPorts())),

        new("ports", ["netstat"], "ports [--all] [filter] [n]", "Open ports with owning process; --all adds connections.",
            (a, _) =>
            {
                var all = a.Any(x => x.Equals("--all", StringComparison.OrdinalIgnoreCase));
                var rest = a.Where(x => !x.Equals("--all", StringComparison.OrdinalIgnoreCase)).ToArray();
                return Respond(OptionalInt(rest, 1, CountArgument, 100)
                    .Map(n => PcTools.GetOpenPorts(!all, rest.Length > 0 ? rest[0] : "", n)));
            }),

        new("updates", ["wu"], "updates [n] [--failed]", "Windows Update history, newest first.",
            (a, _) =>
            {
                var failed = a.Any(x => x.Equals("--failed", StringComparison.OrdinalIgnoreCase));
                var rest = a.Where(x => !x.Equals("--failed", StringComparison.OrdinalIgnoreCase)).ToArray();
                return Respond(OptionalInt(rest, 0, CountArgument, 30).Map(n => PcTools.GetWindowsUpdateHistory(n, failed)));
            }),

        new("events", ["eventlog"], "events [hours] [--errors] [n]", "Recent errors/warnings in the event logs, by source.",
            (a, ct) =>
            {
                var errorsOnly = a.Any(x => x.Equals("--errors", StringComparison.OrdinalIgnoreCase));
                var rest = a.Where(x => !x.Equals("--errors", StringComparison.OrdinalIgnoreCase)).ToArray();
                return Respond(OptionalInt(rest, 0, "hours", 24)
                    .Bind(hours => OptionalInt(rest, 1, CountArgument, 30)
                        .Map(n => PcTools.GetEventLogSummary(hours, !errorsOnly, n, ct))));
            }),

        new("diskhealth", ["smart"], "diskhealth", "Physical disk health and SMART counters (counters need admin).",
            (_, _) => Ok(PcTools.GetDiskHealth())),

        new("ping", [], "ping <host> [n]", "Ping a host (ICMP echo).",
            async (a, ct) =>
            {
                if (a.Length == 0)
                    return Error("Missing host.", "ping <host> [n]");
                var n = OptionalInt(a, 1, CountArgument, 4);
                if (n.IsFailed)
                    return Error(n.Errors[0].Message);
                return Print(await PcTools.PingHost(a[0], n.Value, ct));
            }),

        new("traceroute", ["trace"], "traceroute <host> [port] [hops] [--no-names] [--timeout ms]", "Trace the network path over TCP (needs admin).",
            async (a, ct) =>
            {
                var positional = new List<string>();
                var resolveNames = true;
                var timeoutMs = 2000;
                for (var i = 0; i < a.Length; i++)
                {
                    if (a[i].Equals("--no-names", StringComparison.OrdinalIgnoreCase))
                    {
                        resolveNames = false;
                    }
                    else if (a[i].Equals("--timeout", StringComparison.OrdinalIgnoreCase)
                        && i + 1 < a.Length && int.TryParse(a[i + 1], out var parsedTimeout))
                    {
                        timeoutMs = parsedTimeout;
                        i++;
                    }
                    else
                    {
                        positional.Add(a[i]);
                    }
                }

                var args = positional.ToArray();
                if (args.Length == 0)
                    return Error("Missing host.", "traceroute <host> [port] [hops] [--no-names] [--timeout ms]");
                var limits = OptionalInt(args, 1, "port", 80)
                    .Bind(port => OptionalInt(args, 2, "hops", 10).Map(hops => (Port: port, Hops: hops)));
                if (limits.IsFailed)
                    return Error(limits.Errors[0].Message);
                return Print(await PcTools.TraceTcpRoute(args[0], limits.Value.Port, limits.Value.Hops, resolveNames, timeoutMs, ct));
            }),

        new("tls", ["schannel"], "tls", "SSL/TLS versions enabled in Windows Schannel (client and server).",
            (_, _) => Ok(PcTools.GetTlsProtocolSettings())),

        new("tlscheck", ["cert"], "tlscheck <host> [port]", "TLS version, cipher suite and certificate chain of a server.",
            async (a, ct) =>
            {
                if (a.Length == 0)
                    return Error("Missing host.", "tlscheck <host> [port]");
                var port = OptionalInt(a, 1, "port", 443);
                if (port.IsFailed)
                    return Error(port.Errors[0].Message);
                return Print(await PcTools.CheckTlsEndpoint(a[0], port.Value, ct));
            }),

        new("services", ["svc"], "services [--suspicious] [--running] [filter] [n]", "Windows services with signature check; flags suspicious ones.",
            (a, ct) =>
            {
                var (flags, rest) = SplitFlags(a, "--suspicious", "--running");
                return Respond(OptionalInt(rest, 1, CountArgument, 60)
                    .Map(n => PcTools.GetServices(flags[0], flags[1], rest.Length > 0 ? rest[0] : "", n, ct)));
            }),

        new("tasks", ["schtasks"], "tasks [--suspicious] [--all] [filter] [n]", "Scheduled tasks with signature check; --all adds built-in Microsoft tasks.",
            (a, ct) =>
            {
                var (flags, rest) = SplitFlags(a, "--suspicious", "--all");
                return Respond(OptionalInt(rest, 1, CountArgument, 60)
                    .Map(n => PcTools.GetScheduledTasks(flags[0], flags[1], rest.Length > 0 ? rest[0] : "", n, ct)));
            }),

        new("defender", ["security"], "defender", "Firewall profiles, Microsoft Defender status and inbound rules in use.",
            (_, _) => Ok(PcTools.GetFirewallAndDefenderStatus())),

        new("drivers", [], "drivers [--unsigned] [filter] [n]", "Problem devices and installed device drivers.",
            (a, _) =>
            {
                var (flags, rest) = SplitFlags(a, "--unsigned");
                return Respond(OptionalInt(rest, 1, CountArgument, 60)
                    .Map(n => PcTools.GetDeviceDrivers(rest.Length > 0 ? rest[0] : "", flags[0], n)));
            }),

        new("hardware", ["hw"], "hardware", "Computer, processor, memory, board, BIOS, graphics and disks.",
            (_, _) => Ok(PcTools.GetHardwareSummary())),

        new("programs", ["apps"], "programs [name|size|date] [n] [filter]", "Installed programs, sortable by name, size or date.",
            (a, _) => Respond(OptionalInt(a, 1, CountArgument, 50)
                .Map(n => PcTools.GetInstalledPrograms(a.Length > 0 ? a[0] : "name", a.Length > 2 ? a[2] : "", n)))),

        new("startup", [], "startup", "Programs registered to start with Windows.",
            (_, _) => Ok(PcTools.GetStartupPrograms())),

        new("battery", ["power"], "battery", "Battery health, charge and the active power plan.",
            (_, _) => Ok(PcTools.GetBatteryReport())),

        new("users", [], "users", "Local user accounts and their status.",
            (_, _) => Ok(PcTools.GetLocalUsers())),

        new("env", ["getenv"], "env <name>", "Value of an environment variable.",
            (a, _) => a.Length == 0
                ? Fail("Missing variable name.", "env <name>")
                : Ok(PcTools.GetEnvironmentVariable(a[0]))),

        new("envlist", ["envall"], "envlist [User|Machine|Process] [n]", "List environment variables (values may be sensitive).",
            (a, _) =>
            {
                var target = a.Length > 0 ? a[0] : "Process";
                return Respond(OptionalInt(a, 1, CountArgument, 200).Map(n => PcTools.ListEnvironmentVariables(target, n)));
            }),

        new("files", [], "files <dir> [pattern] [n]", "List files and folders in a directory.",
            (a, _) =>
            {
                if (a.Length == 0)
                    return Fail("Missing directory.", "files <dir> [pattern] [n]");
                return Respond(OptionalInt(a, 2, CountArgument, 50).Map(n => PcTools.ListFiles(a[0], a.Length > 1 ? a[1] : "*.*", n)));
            }),

        new("folders", [], "folders <dir> [pattern] [n]", "List subfolders in a directory.",
            (a, _) =>
            {
                if (a.Length == 0)
                    return Fail("Missing directory.", "folders <dir> [pattern] [n]");
                return Respond(OptionalInt(a, 2, CountArgument, 50).Map(n => PcTools.ListFolders(a[0], a.Length > 1 ? a[1] : "*", n)));
            }),

        new("largest", [], "largest <dir> [n]", "Largest files in a folder, recursive.",
            (a, _) =>
            {
                var dir = a.Length > 0 ? a[0] : ".";
                return Respond(OptionalInt(a, 1, CountArgument, 10).Map(n => PcTools.GetLargestFiles(dir, n, true)));
            }),

        new("foldersize", ["dirsize"], "foldersize <dir> [n]", "What takes space inside a folder.",
            (a, ct) =>
            {
                var dir = a.Length > 0 ? a[0] : ".";
                return Respond(OptionalInt(a, 1, CountArgument, 20).Map(n => PcTools.GetFolderSizes(dir, n, ct)));
            }),

        new("duplicates", ["dup"], "duplicates <dir> [minMb] [n]", "Duplicate files by content (read-only).",
            (a, ct) =>
            {
                var dir = a.Length > 0 ? a[0] : ".";
                return Respond(OptionalInt(a, 1, "minimum size", 1)
                    .Bind(minMb => OptionalInt(a, 2, "groups", 20)
                        .Map(n => PcTools.FindDuplicateFiles(dir, minMb, n, ct))));
            }),

        new("temp", ["tempsize"], "temp", "Space used by temp and cache folders (read-only, deletes nothing).",
            (_, ct) => Ok(PcTools.GetTempCleanupSizes(ct))),

        new("build", ["buildoutputs"], "build [dir] [n]", "bin/obj build folders of .NET projects (read-only, deletes nothing).",
            (a, ct) => Respond(OptionalInt(a, 1, "count", 30)
                .Map(n => PcTools.GetDotNetBuildOutputs(a.Length > 0 ? a[0] : "repos", n, ct)))),

        new("read", [], "read <file> [n]", "Read a text file (first n characters).",
            (a, _) =>
            {
                if (a.Length == 0)
                    return Fail("Missing file.", "read <file> [n]");
                return Respond(OptionalInt(a, 1, "characters", 8000).Map(n => PcTools.ReadTextFile(a[0], n)));
            }),

        new("hash", [], "hash <file> [algorithm]", "Compute a file hash (MD5, SHA-1, SHA-256, SHA-512).",
            (a, _) => a.Length == 0
                ? Fail("Missing file.", "hash <file> [algorithm]")
                : Ok(PcTools.ComputeFileHash(a[0], a.Length > 1 ? a[1] : "SHA-256"))),

        new("verify", [], "verify <file> <hash>", "Check a file against an expected hash.",
            (a, _) => a.Length < 2
                ? Fail("Missing file or expected hash.", "verify <file> <hash>")
                : Ok(PcTools.VerifyFileHash(a[0], a[1]))),
    ];

    // Pulls boolean --flags out of the arguments (case-insensitive); the rest stay positional.
    private static (bool[] Flags, string[] Positional) SplitFlags(string[] args, params string[] names) =>
        (names.Select(n => args.Any(a => a.Equals(n, StringComparison.OrdinalIgnoreCase))).ToArray(),
         args.Where(a => !names.Any(n => a.Equals(n, StringComparison.OrdinalIgnoreCase))).ToArray());

    static async Task<int> Main(string[] args)
    {
        // Best effort: some terminals use a non-Unicode code page; UTF-8 prints names cleanly.
        try { Console.OutputEncoding = Encoding.UTF8; } catch (IOException) { }

        if (args.Length == 0)
        {
            PrintHelp();
            PauseIfStartedFromExplorer();
            return 0;
        }

        var name = args[0].ToLowerInvariant();
        if (name is "help" or "-h" or "--help" or "/?")
        {
            if (args.Length > 1)
                PrintCommandHelp(args[1]);
            else
                PrintHelp();
            return 0;
        }

        var command = FindCommand(name);
        if (command is null)
        {
            Console.Error.WriteLine($"Unknown command '{args[0]}'. Run 'wutils help' to list commands.");
            return 2;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            // Stay alive long enough for the tool to observe the cancellation and stop cleanly.
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            return await command.Run(args[1..], cts.Token);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Cancelled.");
            return 130;
        }
    }

    // Double-clicking wutils.exe opens a console window that closes as soon as the help text is
    // printed, which looks like a crash. When this process is the only one attached to its console
    // (it was not started from a terminal), say how to use it and wait for a key instead.
    private static void PauseIfStartedFromExplorer()
    {
        if (!OperatingSystem.IsWindows() || Console.IsInputRedirected || Console.IsOutputRedirected)
            return;
        try
        {
            if (GetConsoleProcessList(new uint[2], 2) != 1)
                return;
        }
        catch (Exception)
        {
            return;
        }
        Console.WriteLine();
        Console.WriteLine("wutils is a command-line tool: open a terminal (PowerShell or cmd) here and run e.g. 'wutils system'.");
        Console.WriteLine("The desktop app is WindowsUtils.exe. Press any key to close this window.");
        Console.ReadKey(intercept: true);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

    private static Command? FindCommand(string name) =>
        Commands.FirstOrDefault(c => c.Name == name || c.Aliases.Contains(name));

    private static void PrintHelp()
    {
        Console.WriteLine("WindowsUtils CLI — read-only PC inspection and file tools.");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  wutils <command> [arguments]");
        Console.WriteLine("  wutils help [command]");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        foreach (var command in Commands)
            Console.WriteLine($"  {command.Usage,-36} {command.Summary}");
        Console.WriteLine();
        Console.WriteLine("Every command is read-only; nothing is changed. Long scans stop with Ctrl+C.");
    }

    private static void PrintCommandHelp(string name)
    {
        var command = FindCommand(name.ToLowerInvariant());
        if (command is null)
        {
            Console.Error.WriteLine($"Unknown command '{name}'. Run 'wutils help' to list commands.");
            return;
        }
        Console.WriteLine($"Usage: wutils {command.Usage}");
        Console.WriteLine();
        Console.WriteLine(command.Summary);
        if (command.Aliases.Length > 0)
            Console.WriteLine($"Aliases: {string.Join(", ", command.Aliases)}");
    }

    // An optional numeric argument: the fallback when it is absent, a failure when it is not a number.
    private static Result<int> OptionalInt(string[] args, int index, string name, int fallback)
    {
        if (index >= args.Length)
            return fallback;
        return int.TryParse(args[index], out var value)
            ? value
            : Result.Fail<int>($"'{args[index]}' is not a valid number for {name}.");
    }

    private static int Print(string text)
    {
        Console.WriteLine(text);
        return 0;
    }

    private static int Error(string message, string? usage = null)
    {
        Console.Error.WriteLine(message);
        if (usage is not null)
            Console.Error.WriteLine($"Usage: wutils {usage}");
        return 2;
    }

    private static Task<int> Ok(string text) => Task.FromResult(Print(text));

    private static Task<int> Fail(string message, string? usage = null) => Task.FromResult(Error(message, usage));

    // Exit of a command whose arguments went through the Result railway: print the tool's text,
    // or the first argument error on stderr (exit code 2).
    private static Task<int> Respond(Result<string> output) =>
        output.IsSuccess ? Ok(output.Value) : Fail(output.Errors[0].Message);
}
