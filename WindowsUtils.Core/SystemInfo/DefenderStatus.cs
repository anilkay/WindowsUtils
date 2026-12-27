using System.Globalization;
using System.Runtime.Versioning;
using FluentResults;

namespace WindowsUtils.Core.SystemInfo;

/// <summary>A threat Microsoft Defender detected on this PC.</summary>
public sealed record DefenderThreat(
    string Name,
    string Severity,
    DateTime? Detected,
    string Status,
    string Resources,
    bool IsActive);

/// <summary>Microsoft Defender Antivirus state. Any value may be null when Defender does not report it.
/// <see cref="Threats"/> is null when the detection history could not be read (it needs Administrator).</summary>
public sealed record DefenderReport(
    bool Available,
    string? RunningMode,
    bool? AntivirusEnabled,
    bool? RealTimeProtection,
    bool? BehaviorMonitor,
    bool? TamperProtection,
    string? SignatureVersion,
    DateTime? SignatureUpdated,
    int? SignatureAgeDays,
    string? EngineVersion,
    string? ProductVersion,
    DateTime? LastQuickScan,
    DateTime? LastFullScan,
    IReadOnlyList<DefenderThreat>? Threats,
    IReadOnlyList<string> OtherAntivirus)
{
    /// <summary>Protection is off, signatures are a week old or a threat is still active.</summary>
    public bool NeedsAttention =>
        Available && (AntivirusEnabled == false || RealTimeProtection == false || SignatureAgeDays > 7 || Threats?.Any(t => t.IsActive) == true);
}

/// <summary>
/// Read-only Microsoft Defender status from its WMI provider (root\Microsoft\Windows\Defender:
/// MSFT_MpComputerStatus, MSFT_MpThreat, MSFT_MpThreatDetection; what Get-MpComputerStatus shows), plus
/// other antivirus products from Security Center on client Windows. Slow-ish (WMI): call off the UI thread.
/// </summary>
[SupportedOSPlatform("windows")]
public static class DefenderStatus
{
    private const string DefenderNamespace = @"root\Microsoft\Windows\Defender";

    public static Result<DefenderReport> Get()
    {
        var others = (Wmi.Query(@"root\SecurityCenter2", "SELECT displayName FROM AntiVirusProduct", "displayName") ?? [])
            .Select(r => r[0])
            .OfType<string>()
            .Where(n => !n.Contains("Defender", StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .ToList();

        var status = Wmi.Query(DefenderNamespace,
            "SELECT AMRunningMode, AntivirusEnabled, RealTimeProtectionEnabled, BehaviorMonitorEnabled, IsTamperProtected, "
            + "AntivirusSignatureVersion, AntivirusSignatureLastUpdated, AntivirusSignatureAge, AMEngineVersion, AMProductVersion, "
            + "QuickScanEndTime, FullScanEndTime FROM MSFT_MpComputerStatus",
            "AMRunningMode", "AntivirusEnabled", "RealTimeProtectionEnabled", "BehaviorMonitorEnabled", "IsTamperProtected",
            "AntivirusSignatureVersion", "AntivirusSignatureLastUpdated", "AntivirusSignatureAge", "AMEngineVersion", "AMProductVersion",
            "QuickScanEndTime", "FullScanEndTime");
        if (status is null && others.Count == 0)
            return Result.Fail("Could not read Microsoft Defender status (WMI). Defender may be removed or replaced by another antivirus.");
        if (status is null || status.Count == 0)
            return new DefenderReport(false, null, null, null, null, null, null, null, null, null, null, null, null, null, others);

        var s = status[0];
        return new DefenderReport(
            true,
            Text(s[0]),
            Bool(s[1]),
            Bool(s[2]),
            Bool(s[3]),
            Bool(s[4]),
            Text(s[5]),
            CimDate(s[6]),
            // 65535 = never updated.
            int.TryParse(s[7], out var age) && age < 65535 ? age : null,
            Text(s[8]),
            Text(s[9]),
            CimDate(s[10]),
            CimDate(s[11]),
            ReadThreats(),
            others);
    }

    private static List<DefenderThreat>? ReadThreats()
    {
        var detections = Wmi.Query(DefenderNamespace,
            "SELECT ThreatID, InitialDetectionTime, ThreatStatusID, Resources FROM MSFT_MpThreatDetection",
            "ThreatID", "InitialDetectionTime", "ThreatStatusID", "Resources");
        if (detections is null)
            return null;
        var threats = (Wmi.Query(DefenderNamespace, "SELECT ThreatID, ThreatName, SeverityID, IsActive FROM MSFT_MpThreat",
                "ThreatID", "ThreatName", "SeverityID", "IsActive") ?? [])
            .Where(t => t[0] is not null)
            .GroupBy(t => t[0]!)
            .ToDictionary(g => g.Key, g => g.First());

        return detections
            .Select(d =>
            {
                threats.TryGetValue(d[0] ?? "", out var t);
                return new DefenderThreat(
                    t?[1] ?? $"Threat {d[0]}",
                    SeverityName(t?[2]),
                    CimDate(d[1]),
                    ThreatStatusName(d[2]),
                    d[3] ?? "",
                    Bool(t?[3]) == true);
            })
            .OrderByDescending(t => t.Detected)
            .ToList();
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool? Bool(string? value) => value switch { "True" => true, "False" => false, _ => null };

    // WMI datetimes come as "yyyyMMddHHmmss.ffffff+UUU" (UUU = minutes from UTC) through WbemScripting.
    // Some providers hand back a DateTime instead, which Wmi.Query turns into its ToString text.
    internal static DateTime? CimDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (value.Length >= 14 && DateTime.TryParseExact(value[..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local))
        {
            if (value.Length >= 25 && int.TryParse(value[21..25], out var offsetMinutes))
                local = DateTime.SpecifyKind(local.AddMinutes(-offsetMinutes), DateTimeKind.Utc).ToLocalTime();
            return local.Year < 1980 ? null : local;
        }
        return DateTime.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.None, out var parsed) && parsed.Year >= 1980
            ? parsed
            : null;
    }

    private static string SeverityName(string? id) => id switch
    {
        "1" => "Low",
        "2" => "Moderate",
        "4" => "High",
        "5" => "Severe",
        _ => "Unknown",
    };

    private static string ThreatStatusName(string? id) => id switch
    {
        "1" => "Detected",
        "2" => "Cleaned",
        "3" => "Quarantined",
        "4" => "Removed",
        "5" => "Allowed",
        "6" => "Blocked",
        "102" => "Quarantine failed",
        "103" => "Remove failed",
        "104" => "Allow failed",
        "105" => "Abandoned",
        "107" => "Block failed",
        _ => "Unknown",
    };
}
