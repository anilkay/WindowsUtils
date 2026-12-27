using System.ClientModel;
using FluentResults;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Chat;

namespace WindowsUtils.AI;

/// <summary>
/// Read-only PC inspection tools exposed to the AI agent. All methods are plain
/// static functions, so they are also directly usable from console apps and tests.
/// Each tool is a railway: checks (<see cref="RequireDirectory"/>, <see cref="RequireLocalFile"/>, ...)
/// and Core calls are chained with Bind/Map over <see cref="Result{TValue}"/>, and <see cref="Run"/>
/// turns the outcome, or any unexpected exception, into the text the model sees.
/// </summary>
public static partial class PcTools
{
    internal static ChatClient CreateChatClient(string model, string apiKey, Uri endpoint) =>
        new(model, new ApiKeyCredential(apiKey), new OpenAIClientOptions { Endpoint = endpoint });

    // One tool for the AI agent: the function itself, plus whether it reads private data
    // (file contents or environment variable values) and must ask the user before each run,
    // and whether it talks to the outside world (network/LLM) rather than this PC only.
    internal readonly record struct PcTool(AIFunction Function, bool NeedsApproval, bool OpenWorld = false);

    // AIFunctionFactory marshals results to JsonElement by default. Over MCP the SDK would then
    // serialize that JsonElement a second time, so text arrived quoted with visible \n escapes
    // (McpServerHost.cs). Pass the raw result through instead; every consumer gets the plain string.
    // Use this factory for every tool exposed to the agent or over MCP.
    internal static AIFunction CreateFunction(Delegate method, string? name = null, string? description = null) =>
        AIFunctionFactory.Create(method, new AIFunctionFactoryOptions
        {
            Name = name,
            Description = description,
            MarshalResult = static (result, _, _) => new ValueTask<object?>(result),
        });

    /// <summary>The read-only PC inspection tools. Single source of truth: the chat agent
    /// (<see cref="ChatSession"/>) and the MCP server (<see cref="McpServerHost"/>) both use this list.</summary>
    internal static PcTool[] CreateTools() =>
    [
        new(CreateFunction(new Func<string>(GetCurrentTime)), false),
        new(CreateFunction(new Func<string>(GetSystemInfo)), false),
        new(CreateFunction(new Func<string>(GetNetFrameworkVersion)), false),
        new(CreateFunction(new Func<string>(GetJavaVersion)), false),
        new(CreateFunction(new Func<string>(GetPythonVersion)), false),
        new(CreateFunction(new Func<string>(GetNodeVersion)), false),
        new(CreateFunction(new Func<string>(GetWindowsFeatures)), false),
        new(CreateFunction(new Func<int, string>(GetProcesses)), false),
        new(CreateFunction(new Func<string>(GetDrives)), false),
        new(CreateFunction(new Func<string, string, int, string>(ListFiles)), false),
        new(CreateFunction(new Func<string, string, int, string>(ListFolders)), false),
        new(CreateFunction(new Func<string, int, bool, string>(GetLargestFiles)), false),
        new(CreateFunction(new Func<string, int, int, CancellationToken, string>(FindDuplicateFiles)), false),
        new(CreateFunction(new Func<string, int, CancellationToken, string>(GetFolderSizes)), false),
        new(CreateFunction(new Func<CancellationToken, string>(GetTempCleanupSizes)), false),
        new(CreateFunction(new Func<CancellationToken, string>(GetDevCacheSizes)), false),
        new(CreateFunction(new Func<string, int, CancellationToken, string>(GetDotNetBuildOutputs)), false),
        new(CreateFunction(new Func<string>(GetStartupPrograms)), false),
        new(CreateFunction(new Func<string>(GetBatteryReport)), false),
        new(CreateFunction(new Func<string, string, int, string>(GetInstalledPrograms)), false),
        new(CreateFunction(new Func<string>(GetLocalUsers)), false),
        new(CreateFunction(new Func<string>(GetNetworkAdapters)), false),
        new(CreateFunction(new Func<string>(GetFirewallPorts)), false),
        new(CreateFunction(new Func<bool, string, int, string>(GetOpenPorts)), false),
        new(CreateFunction(new Func<string, CancellationToken, string>(GetFileLocks)), false),
        new(CreateFunction(new Func<string>(GetHostsFile)), true),
        new(CreateFunction(new Func<string, int, string>(GetDnsCache)), false),
        new(CreateFunction(new Func<string, CancellationToken, Task<string>>(ResolveHost)), true, true),
        new(CreateFunction(new Func<int, bool, string>(GetWindowsUpdateHistory)), false),
        new(CreateFunction(new Func<int, bool, int, CancellationToken, string>(GetEventLogSummary)), false),
        new(CreateFunction(new Func<string>(GetDiskHealth)), false),
        new(CreateFunction(new Func<string>(GetTlsProtocolSettings)), false),
        // Outbound network calls deserve the same gate as private-data reads: the host name is
        // resolved via DNS, so embedded data (e.g. exfiltrated from an approved file) reaches the
        // attacker's own server, and traceroute probes inner networks. Reads of file contents and
        // environment values (which can hold secrets) come with the same rule. Chat wraps these in
        // ApprovalRequiredAIFunction; the MCP server in its approval gate.
        new(CreateFunction(new Func<string, int, CancellationToken, Task<string>>(PingHost)), true, true),
        new(CreateFunction(new Func<string, int, int, bool, int, CancellationToken, Task<string>>(TraceTcpRoute)), true, true),
        // A TLS check opens a TCP connection to any host:port the model names, so it can probe
        // inner services (SSRF) as well as leak data through DNS: same gate as ping/traceroute.
        new(CreateFunction(new Func<string, int, CancellationToken, Task<string>>(CheckTlsEndpoint)), true, true),
        new(CreateFunction(new Func<string, int, string>(ReadTextFile)), true),
        new(CreateFunction(new Func<string, string>(GetEnvironmentVariable)), true),
        new(CreateFunction(new Func<string, int, string>(ListEnvironmentVariables)), true),
        new(CreateFunction(new Func<string, string, string>(ComputeFileHash)), false),
        new(CreateFunction(new Func<string, string, string>(VerifyFileHash)), false),
    ];

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "...";

    private static Result<string> NotOnWindows(string feature) => Result.Fail($"Error: {feature} is only available on Windows.");

    internal static string? ResolveDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return null;
        var key = directory.Trim().Trim('"');
        var candidate = key.ToLowerInvariant() switch
        {
            "documents" or "mydocuments" or "my documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            "downloads" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            "repos" or "sourcerepos" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos"),
            "userprofile" or "home" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            _ => ToLocalPath(key),
        };
        return candidate is not null && Directory.Exists(candidate) ? candidate : null;
    }

    // The model chooses tool paths, so they are untrusted. Only paths on known-local drives
    // (C:\...) are allowed: touching a UNC (\\host\share) or device path (\\?\, \\.\, \??\) makes
    // Windows connect to that host over SMB/WebDAV and send the user's NTLM credentials, and a
    // mapped drive letter points at the same kind of share. The lexical check runs first so no
    // file-system call happens for those; the root's drive type is then read from the system.
    internal static string? ToLocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        string full;
        try
        {
            full = Path.GetFullPath(path.Trim().Trim('"'));
        }
        catch (Exception)
        {
            return null;
        }
        if (full.Length < 3 || !char.IsAsciiLetter(full[0]) || full[1] != ':' || full[2] != '\\')
            return null;
        return IsKnownLocalDrive(full[..3]) ? full : null;
    }

    // Mapped drives must be refused even when they look like ordinary letters. Only drive types
    // that stay on this machine pass; a subst drive reports itself as Fixed and can't be detected.
    private static bool IsKnownLocalDrive(string driveRoot)
    {
        try
        {
            return new DriveInfo(driveRoot).DriveType
                is not (DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown);
        }
        catch (Exception)
        {
            return true;
        }
    }

    // Exit of every tool: success is the text itself, a failure is its first error's message.
    // Errors that wrap an exception (ExceptionalError, e.g. an unreadable file from FileHasher)
    // read "Error: ..." like an exception caught here; check failures keep their own wording.
    // Cancellation is not a failure: it propagates so the chat can cancel the whole request.
    private static string Run(Func<Result<string>> tool, Func<Exception, string>? describeException = null)
    {
        try
        {
            return Render(tool());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (describeException ?? DescribeException)(ex);
        }
    }

    private static async Task<string> RunAsync(Func<Task<Result<string>>> tool, Func<Exception, string> describeException)
    {
        try
        {
            return Render(await tool());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return describeException(ex);
        }
    }

    private static string Render(Result<string> result) =>
        result.IsSuccess ? result.Value : Describe(result.Errors[0]);

    private static string Describe(IError error) =>
        error is ExceptionalError ? $"Error: {error.Message}" : error.Message;

    private static string DescribeException(Exception ex) => $"Error: {ex.Message}";

    private static string Lines(IEnumerable<string> lines) => string.Join(Environment.NewLine, lines);

    private static string OrDefault(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static Result<string> RequireDirectory(string directory) =>
        ResolveDirectory(directory) is { } resolved
            ? resolved
            : Result.Fail<string>($"Directory not found (only local drive paths are allowed): {directory}");

    private static Result<string> RequireLocalFile(string path)
    {
        if (ToLocalPath(path) is not { } local)
            return Result.Fail<string>(
                $"Only local drive paths (e.g. C:\\Temp\\file.txt) are allowed; network and device paths are blocked: {path}");
        return File.Exists(local) ? local : Result.Fail<string>($"File not found: {path}");
    }

    private static Result<string> RequireHost(string host) =>
        string.IsNullOrWhiteSpace(host) || host.Trim().Length > 253
            ? Result.Fail<string>("Enter a host name or IP address.")
            : host;
}
