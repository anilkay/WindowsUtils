using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentResults;
using WindowsUtils.Core.SystemInfo;

namespace WindowsUtils.Core.Net;

/// <summary>A record in the Windows DNS Client cache.</summary>
public sealed record DnsCacheEntry(string Name, string Type, string Data, int Ttl, int Status);

/// <summary>Result of resolving a host name or IP address: canonical name, aliases and addresses.</summary>
public sealed record DnsLookupResult(string HostName, IReadOnlyList<string> Aliases, IReadOnlyList<string> Addresses);

/// <summary>
/// DNS helpers: the Windows DNS Client cache (the MSFT_DNSClientCache WMI class, read-only), flushing
/// the cache (DnsFlushResolverCache) and a resolve test through the OS resolver, which also honors
/// the hosts file and the cache.
/// </summary>
[SupportedOSPlatform("windows")]
public static class DnsTools
{
    /// <summary>All records in the DNS Client cache, sorted by name, type and data.</summary>
    public static Result<IReadOnlyList<DnsCacheEntry>> GetCache()
    {
        var rows = Wmi.Query(@"root\StandardCimv2",
            "SELECT Name, Type, Data, TimeToLive, Status FROM MSFT_DNSClientCache",
            "Name", "Type", "Data", "TimeToLive", "Status");
        if (rows is null)
            return Result.Fail("Could not read the DNS cache (the DNS Client service or its WMI class is not available).");

        var entries = new List<DnsCacheEntry>(rows.Count);
        foreach (var row in rows)
        {
            var name = row[0] ?? "";
            if (name.Length == 0)
                continue;
            var type = int.TryParse(row[1], out var typeNumber) ? DnsRecordTypeName(typeNumber) : row[1] ?? "";
            var data = row[2] ?? "";
            var ttl = int.TryParse(row[3], out var ttlSeconds) ? ttlSeconds : 0;
            var status = int.TryParse(row[4], out var statusCode) ? statusCode : 0;
            entries.Add(new DnsCacheEntry(name, type, data, ttl, status));
        }
        return Result.Ok<IReadOnlyList<DnsCacheEntry>>(entries
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Type, StringComparer.Ordinal)
            .ThenBy(e => e.Data, StringComparer.OrdinalIgnoreCase)
            .ToList());
    }

    /// <summary>Flushes the Windows DNS Client cache. Fails when Windows refuses (e.g. access denied).</summary>
    public static Result FlushCache()
    {
        if (DnsFlushResolverCache())
            return Result.Ok();
        var error = Marshal.GetLastPInvokeError();
        if (error == 0)
            return Result.Fail("Could not flush the DNS cache (it may need Administrator privileges).");
        var exception = new Win32Exception(error);
        return Result.Fail(new ExceptionalError($"Could not flush the DNS cache: {exception.Message}", exception));
    }

    /// <summary>
    /// Resolves <paramref name="host"/> (a host name or an IP address) through the OS resolver, so
    /// hosts file entries and the DNS cache are used. Fails on an invalid name or a lookup error.
    /// </summary>
    public static async Task<Result<DnsLookupResult>> ResolveAsync(string host, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(host))
            return Result.Fail<DnsLookupResult>("Enter a host name or IP address.");
        var query = host.Trim();
        try
        {
            var entry = await Dns.GetHostEntryAsync(query, cancellationToken).ConfigureAwait(false);
            return Result.Ok(new DnsLookupResult(entry.HostName, entry.Aliases.ToList(),
                entry.AddressList.Select(address => address.ToString()).ToList()));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            return Result.Fail<DnsLookupResult>(new ExceptionalError($"Could not resolve {query}: {ex.Message}", ex));
        }
    }

    /// <summary>DNS record type mnemonic for the numeric type stored in the cache (e.g. 1 -> A, 28 -> AAAA).</summary>
    public static string DnsRecordTypeName(int type) => type switch
    {
        1 => "A",
        2 => "NS",
        5 => "CNAME",
        6 => "SOA",
        12 => "PTR",
        15 => "MX",
        16 => "TXT",
        28 => "AAAA",
        33 => "SRV",
        65 => "HTTPS",
        64 => "SVCB",
        257 => "CAA",
        _ => $"TYPE {type}",
    };

    [DllImport("dnsapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DnsFlushResolverCache();
}
