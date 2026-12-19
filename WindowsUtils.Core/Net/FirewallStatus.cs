using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentResults;

namespace WindowsUtils.Core.Net;

/// <summary>Windows Firewall settings of one network profile (Domain, Private, Public).</summary>
public sealed record FirewallProfileState(
    string Profile,
    bool IsActive,
    bool Enabled,
    string DefaultInbound,
    string DefaultOutbound,
    bool BlockAllInbound,
    bool NotificationsDisabled)
{
    /// <summary>The firewall is off for a network this PC is connected to.</summary>
    public bool NeedsAttention => IsActive && !Enabled;
}

/// <summary>An enabled inbound allow rule, and the listening ports (with process) it currently lets in.</summary>
public sealed record FirewallRuleUsage(FirewallPortRule Rule, IReadOnlyList<PortEntry> Listeners)
{
    public bool IsInUse => Listeners.Count > 0;
}

/// <summary>
/// Firewall profile state from HNetCfg.FwPolicy2 (read-only), plus a match of the inbound allow rules
/// against the ports that are listening right now (<see cref="OpenPorts"/>).
/// </summary>
[SupportedOSPlatform("windows")]
public static class FirewallStatus
{
    private static readonly (int Bit, string Name)[] Profiles = [(1, "Domain"), (2, "Private"), (4, "Public")];

    public static Result<IReadOnlyList<FirewallProfileState>> GetProfiles()
    {
        var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
        if (type is null)
            return Result.Fail("Windows Firewall COM interface (HNetCfg.FwPolicy2) is not available.");

        object? instance = null;
        try
        {
            instance = Activator.CreateInstance(type);
            dynamic policy = instance!;
            var current = (int)policy.CurrentProfileTypes;
            return Profiles.Select(p => new FirewallProfileState(
                    p.Name,
                    (current & p.Bit) != 0,
                    (bool)policy.FirewallEnabled[p.Bit],
                    ActionName((int)policy.DefaultInboundAction[p.Bit]),
                    ActionName((int)policy.DefaultOutboundAction[p.Bit]),
                    (bool)policy.BlockAllInboundTraffic[p.Bit],
                    (bool)policy.NotificationsDisabled[p.Bit]))
                .ToList();
        }
        catch (COMException ex)
        {
            return Result.Fail(new ExceptionalError($"Could not read the firewall profiles: {ex.Message}", ex));
        }
        finally
        {
            if (instance is not null && Marshal.IsComObject(instance))
                Marshal.FinalReleaseComObject(instance);
        }
    }

    /// <summary>Enabled inbound allow rules with the listeners each one matches (protocol + port, or the
    /// rule's program for "All ports" rules). Rules that are in use come first.</summary>
    public static Result<IReadOnlyList<FirewallRuleUsage>> GetRuleUsage()
    {
        Result<IReadOnlyList<FirewallPortRule>> rules;
        try
        {
            rules = Result.Ok(FirewallRules.GetInboundAllowRules());
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            rules = Result.Fail(new ExceptionalError(ex.Message, ex));
        }

        return rules.Bind(r => OpenPorts.Get().Map(ports => Match(r, ports)));
    }

    private static IReadOnlyList<FirewallRuleUsage> Match(IReadOnlyList<FirewallPortRule> rules, IReadOnlyList<PortEntry> ports)
    {
        var listeners = ports.Where(p => p.IsListening).ToList();
        return rules
            .Select(rule => new FirewallRuleUsage(rule, listeners.Where(l => Matches(rule, l))
                .DistinctBy(l => (l.Protocol[..3], l.LocalPort, l.ProcessId)) // IPv4 and IPv6 listeners of one socket
                .ToList()))
            .OrderByDescending(u => u.IsInUse)
            .ToList();
    }

    private static bool Matches(FirewallPortRule rule, PortEntry listener)
    {
        // OpenPorts says "TCP"/"TCPv6"/"UDP"/"UDPv6".
        if (rule.Protocol != "Any" && !listener.Protocol.StartsWith(rule.Protocol, StringComparison.OrdinalIgnoreCase))
            return false;
        var program = Path.GetFileName(rule.Application);
        var programMatches = program.Length == 0 || !program.Contains('.')
            || program.Equals(listener.ProcessName, StringComparison.OrdinalIgnoreCase)
            || Path.GetFileNameWithoutExtension(program).Equals(listener.ProcessName, StringComparison.OrdinalIgnoreCase);
        if (rule.LocalPorts == "All ports")
        {
            // An svchost rule is really scoped to one service, which the rule list does not carry:
            // matching every svchost listener would be wrong, so such rules match nothing.
            return program.Contains('.') && programMatches
                && !program.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase);
        }
        return PortListContains(rule.LocalPorts, listener.LocalPort) && programMatches;
    }

    // "80", "80,443", "5000-6000"; keywords such as RPC or IPHTTPS match nothing.
    internal static bool PortListContains(string list, int port)
    {
        foreach (var part in list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var dash = part.IndexOf('-');
            if (dash < 0)
            {
                if (int.TryParse(part, out var single) && single == port)
                    return true;
            }
            else if (int.TryParse(part[..dash], out var from) && int.TryParse(part[(dash + 1)..], out var to)
                && port >= from && port <= to)
            {
                return true;
            }
        }
        return false;
    }

    private static string ActionName(int action) => action == 0 ? "Block" : "Allow";
}
