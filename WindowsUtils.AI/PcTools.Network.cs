using System.ComponentModel;
using FluentResults;
using WindowsUtils.Core.Net;

namespace WindowsUtils.AI;

public static partial class PcTools
{
    [Description("Lists network adapters with type, status, IPv4/IPv6 addresses and MAC address.")]
    public static string GetNetworkAdapters() => Run(() =>
    {
        var adapters = NetworkInfo.GetAdapters();
        if (adapters.Count == 0)
            return "(no network adapters)";
        return Lines(adapters.Select(a =>
            $"{a.Name} ({a.Type}, {a.Status})"
            + (a.IPv4.Length > 0 ? $" IPv4 {a.IPv4}" : "")
            + (a.IPv6.Length > 0 ? $" IPv6 {a.IPv6}" : "")
            + (a.Mac.Length > 0 ? $" MAC {a.Mac}" : "")));
    });

    [Description("Pings a host name or IP address to check connectivity and latency (ICMP echo, 3 s timeout each).")]
    public static Task<string> PingHost(
        [Description("Host name or IP address, e.g. 8.8.8.8 or example.com.")] string host,
        [Description("Number of pings (1-4).")] int count = 4,
        CancellationToken cancellationToken = default) => RunAsync(
        () => RequireHost(host).Bind(h => PingAsync(h, Math.Clamp(count, 1, 4), cancellationToken)),
        ex => $"Ping failed: {ex.GetBaseException().Message}");

    private static async Task<Result<string>> PingAsync(string host, int count, CancellationToken cancellationToken)
    {
        var results = await NetworkInfo.PingAsync(host, count, cancellationToken);
        var ok = results.Where(r => r.Success).ToList();
        var summary = $"{ok.Count}/{results.Count} replies"
            + (ok.Count > 0 ? $", avg {ok.Average(r => r.RoundtripMs):0} ms" : "");
        return summary + Environment.NewLine + Lines(results.Select(r =>
            r.Success ? $"Reply from {r.Address}: time={r.RoundtripMs}ms" : $"Request failed: {r.Status}"));
    }

    [Description("Lists TCP/UDP ports opened by enabled inbound Windows Firewall allow rules. Read-only.")]
    public static string GetFirewallPorts()
    {
        if (!OperatingSystem.IsWindows())
            return "Error: Windows Firewall is only available on Windows.";
        return Run(DescribeFirewallPorts, ex => $"Error: {ex.GetBaseException().Message}");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Result<string> DescribeFirewallPorts()
    {
        var rules = FirewallRules.GetInboundAllowRules();
        if (rules.Count == 0)
            return "(no enabled inbound allow rules with TCP/UDP ports)";
        var more = rules.Count > 40 ? $"{Environment.NewLine}... {rules.Count - 40} more" : "";
        return Lines(rules.Take(40).Select(r => $"{r.Protocol,-4} {r.LocalPorts,-24} {r.Name}")) + more;
    }

    [Description("Lists open ports and network connections (TCP listeners/connections and UDP endpoints, IPv4 and IPv6) "
        + "with local/remote address, state and the owning process name and PID, like netstat -ano. Read-only.")]
    public static string GetOpenPorts(
        [Description("Only listening TCP ports and UDP endpoints (true), or also established/other TCP connections (false).")] bool listeningOnly = true,
        [Description("Optional filter: matches process name, port number or address. Empty for all.")] string filter = "",
        [Description("Maximum rows to return (1-300).")] int maxResults = 100) => Run(() =>
        OperatingSystem.IsWindows()
            ? OpenPorts.Get().Map(ports => DescribePorts(ports, listeningOnly, (filter ?? "").Trim(), Math.Clamp(maxResults, 1, 300)))
            : NotOnWindows("Open ports"));

    private static string DescribePorts(IReadOnlyList<PortEntry> ports, bool listeningOnly, string filter, int max)
    {
        var rows = ports.Where(p => !listeningOnly || p.IsListening)
            .Where(p => filter.Length == 0
                || p.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || p.LocalPort.ToString() == filter
                || p.RemotePort?.ToString() == filter
                || p.LocalAddress.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || p.RemoteAddress.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (rows.Count == 0)
            return "(no matching ports)";
        var more = rows.Count > max ? $"{Environment.NewLine}... {rows.Count - max} more" : "";
        return $"{rows.Count} entries:{Environment.NewLine}" + Lines(rows.Take(max).Select(p =>
            $"{p.Protocol,-5} {Endpoint(p.LocalAddress, p.LocalPort),-30} "
            + (p.RemotePort is { } rp ? $"-> {Endpoint(p.RemoteAddress, rp),-30} " : "")
            + (p.State.Length > 0 ? $"{p.State,-11} " : "")
            + $"{OrDefault(p.ProcessName, "?")} (PID {p.ProcessId})")) + more;
    }

    private static string Endpoint(string address, int port) =>
        address.Contains(':') ? $"[{address}]:{port}" : $"{address}:{port}";

    [Description("Reads the Windows hosts file (System32\\drivers\\etc\\hosts): path, active entry count and content. "
        + "Read-only. The user is asked to allow each call because it returns file contents.")]
    public static string GetHostsFile() => Run(() =>
        OperatingSystem.IsWindows()
            ? HostsFile.Read().Map(DescribeHostsFile)
            : NotOnWindows("Hosts file"));

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string DescribeHostsFile(string content) => Lines([
        $"Path: {HostsFile.FilePath}",
        $"Active entries: {HostsFile.Parse(content).Count}",
        "",
        Truncate(content, 20000),
    ]);

    [Description("Lists the Windows DNS client cache entries: name, record type, data, TTL in seconds and status. Read-only.")]
    public static string GetDnsCache(
        [Description("Optional filter: matches name, record type, data or status. Empty for all.")] string filter = "",
        [Description("Maximum entries to return (1-300).")] int maxResults = 100) => Run(() =>
        OperatingSystem.IsWindows()
            ? DnsTools.GetCache().Map(entries => DescribeDnsCache(entries, (filter ?? "").Trim(), Math.Clamp(maxResults, 1, 300)))
            : NotOnWindows("DNS cache"));

    private static string DescribeDnsCache(IReadOnlyList<DnsCacheEntry> entries, string filter, int max)
    {
        var rows = entries.Where(e => filter.Length == 0
            || e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || e.Data.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || e.Type.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || e.Status.ToString() == filter).ToList();
        if (rows.Count == 0)
            return "(no matching DNS cache entries)";
        var more = rows.Count > max ? $"{Environment.NewLine}... {rows.Count - max} more" : "";
        return $"{rows.Count} entries:{Environment.NewLine}" + Lines(rows.Take(max).Select(e =>
            $"{e.Name,-40} {e.Type,-8} {(e.Status == 0 ? "OK" : e.Status.ToString()),-8} {e.Ttl,6}s  {e.Data}")) + more;
    }

    [Description("Resolves a host name to its IP addresses (or an IP address to its host name) through the OS DNS resolver, "
        + "which also uses the hosts file and the DNS cache.")]
    public static Task<string> ResolveHost(
        [Description("Host name or IP address, e.g. example.com or 8.8.8.8.")] string host,
        CancellationToken cancellationToken = default) => RunAsync(
        () => ResolveHostAsync(host, cancellationToken),
        ex => $"DNS lookup failed: {ex.GetBaseException().Message}");

    private static async Task<Result<string>> ResolveHostAsync(string host, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            return Result.Fail<string>("Error: DNS lookup is only available on Windows.");
        var valid = RequireHost(host);
        if (valid.IsFailed)
            return Result.Fail<string>(valid.Errors[0]);
        var result = await DnsTools.ResolveAsync(valid.Value.Trim(), cancellationToken);
        return result.Map(DescribeResolution);
    }

    private static string DescribeResolution(DnsLookupResult result)
    {
        if (result.Addresses.Count == 0)
            return $"No addresses found for {result.HostName}.";
        var text = $"{result.HostName}: {string.Join(", ", result.Addresses)}";
        return result.Aliases.Count > 0 ? text + $" (aliases: {string.Join(", ", result.Aliases)})" : text;
    }

    [Description("Traces the network path to a host over TCP, hop by hop with latency. Needs Administrator.")]
    public static Task<string> TraceTcpRoute(
        [Description("Host name or IP address, e.g. example.com.")] string host,
        [Description("TCP port to probe (1-65535).")] int port = 80,
        [Description("Maximum hops to trace (1-64).")] int maxHops = 10,
        [Description("Resolve each hop's IP address to a host name (slower).")] bool resolveHostNames = true,
        [Description("Per-probe timeout in milliseconds (500-10000).")] int timeoutMs = 2000,
        CancellationToken cancellationToken = default) => RunAsync(
        () => RequireHost(host).Bind(h => TraceAsync(h.Trim(), Math.Clamp(port, 1, 65535), Math.Clamp(maxHops, 1, 64),
            Math.Clamp(timeoutMs, 500, 10000), resolveHostNames, cancellationToken)),
        ex => $"Traceroute failed: {ex.GetBaseException().Message}");

    private static async Task<Result<string>> TraceAsync(
        string host, int port, int maxHops, int timeoutMs, bool resolveHostNames, CancellationToken cancellationToken)
    {
        var hops = await TcpTraceroute.TraceAsync(host, port, maxHops, timeoutMs, resolveHostNames, progress: null,
            cancellationToken: cancellationToken);
        if (hops.Count == 0)
            return "(no hops)";
        return Lines(hops.Select(h =>
            $"{h.Ttl,2}  {(h.Address ?? "*"),-15} {(h.HostName ?? ""),-30} {FormatRtt(h.Rtt1Ms),-8} {FormatRtt(h.Rtt2Ms),-8} {FormatRtt(h.Rtt3Ms),-8} {h.Note ?? ""}".TrimEnd()));
    }

    [Description("Lists which SSL/TLS protocol versions (SSL 3.0, TLS 1.0-1.3) Windows Schannel has enabled, "
        + "for the client and the server side, from the SCHANNEL\\Protocols registry keys or the OS default. Read-only.")]
    public static string GetTlsProtocolSettings() => Run(() =>
        OperatingSystem.IsWindows()
            ? SchannelProtocols.Get().Map(DescribeSchannel)
            : NotOnWindows("Schannel"));

    private static string DescribeSchannel(IReadOnlyList<SchannelProtocolSetting> settings) =>
        Lines(settings.GroupBy(s => s.Protocol).Select(g =>
            $"{g.Key,-8} " + string.Join("  ", g.Select(s => $"{s.Side}: {s.State} ({s.Source})"))));

    [Description("Connects to host:port and does a TLS handshake with the OS defaults to report the negotiated "
        + "TLS version, cipher suite, the certificate's subject, names, expiry date and its chain. Sends no data.")]
    public static Task<string> CheckTlsEndpoint(
        [Description("Host name or IP address, e.g. example.com.")] string host,
        [Description("TCP port (1-65535), usually 443.")] int port = 443,
        CancellationToken cancellationToken = default) => RunAsync(
        () => CheckTlsAsync(host, port, cancellationToken),
        ex => $"TLS check failed: {ex.GetBaseException().Message}");

    // ProbeAsync validates host and port first (no URLs or user@ parts), so a bad value never connects.
    private static async Task<Result<string>> CheckTlsAsync(string host, int port, CancellationToken cancellationToken) =>
        (await TlsProbe.ProbeAsync(host, port, 10000, cancellationToken)).Map(DescribeTls);

    private static string DescribeTls(TlsProbeResult r)
    {
        var lines = new List<string>
        {
            $"Endpoint:   {r.Host}:{r.Port} ({r.RemoteAddress})",
            $"Protocol:   {r.Protocol}",
            $"Cipher:     {r.CipherSuite}",
            $"Subject:    {r.Subject}",
            $"Issuer:     {r.Issuer}",
            $"DNS names:  {(r.DnsNames.Count == 0 ? "(none)" : Truncate(string.Join(", ", r.DnsNames), 400))}",
            $"Valid:      {r.NotBefore:yyyy-MM-dd} to {r.NotAfter:yyyy-MM-dd} "
                + (r.DaysLeft < 0 ? $"(EXPIRED {-r.DaysLeft} days ago)" : $"({r.DaysLeft} days left)"),
            $"Validation: {r.ValidationErrors}",
            "Chain:",
        };
        lines.AddRange(r.Chain.Take(10).Select((c, i) =>
            $"  {i + 1}. {c.Subject} | issuer {c.Issuer} | expires {c.NotAfter:yyyy-MM-dd} | {c.Status}"));
        return Lines(lines);
    }

    private static string FormatRtt(long? ms) => ms.HasValue ? $"{ms.Value} ms" : "*";

}
