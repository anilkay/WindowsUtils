using System.Runtime.Versioning;
using FluentResults;

namespace WindowsUtils.Core.SystemInfo;

/// <summary>An installed device driver (one per device that uses it).</summary>
public sealed record DriverEntry(
    string Device,
    string DeviceClass,
    string Provider,
    string Version,
    DateTime? Date,
    bool? IsSigned,
    string Signer,
    string InfName);

/// <summary>A device Device Manager shows with a warning: <see cref="Problem"/> is the English text for its
/// ConfigManagerErrorCode (<see cref="ErrorCode"/>).</summary>
public sealed record ProblemDevice(string Name, string DeviceClass, int ErrorCode, string Problem, string DeviceId);

/// <summary>One line of the hardware summary: an English component name ("Processor", "Memory", ...) and its value.</summary>
public sealed record HardwareItem(string Component, string Value);

/// <summary>
/// Read-only device and hardware inventory from WMI (root\cimv2): Win32_PnPSignedDriver for drivers,
/// Win32_PnPEntity for devices with a problem code, and the usual Win32_* classes for the summary.
/// Slow-ish (WMI): call off the UI thread.
/// </summary>
[SupportedOSPlatform("windows")]
public static class HardwareReport
{
    private const string CimNamespace = @"root\cimv2";
    private const string ManufacturerColumn = "Manufacturer";

    public static Result<IReadOnlyList<DriverEntry>> GetDrivers()
    {
        var rows = Wmi.Query(CimNamespace,
            "SELECT DeviceName, DeviceClass, DriverProviderName, DriverVersion, DriverDate, IsSigned, Signer, InfName FROM Win32_PnPSignedDriver",
            "DeviceName", "DeviceClass", "DriverProviderName", "DriverVersion", "DriverDate", "IsSigned", "Signer", "InfName");
        if (rows is null)
            return Result.Fail("Could not read the device drivers from WMI (Win32_PnPSignedDriver).");

        return rows
            .Where(r => !string.IsNullOrWhiteSpace(r[0]))
            .Select(r => new DriverEntry(
                r[0]!.Trim(),
                ClassName(r[1]),
                r[2]?.Trim() ?? "",
                r[3]?.Trim() ?? "",
                DefenderStatus.CimDate(r[4]),
                r[5] switch { "True" => true, "False" => false, _ => null },
                r[6]?.Trim() ?? "",
                r[7]?.Trim() ?? ""))
            .OrderBy(d => d.DeviceClass, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.Device, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static Result<IReadOnlyList<ProblemDevice>> GetProblemDevices()
    {
        var rows = Wmi.Query(CimNamespace,
            "SELECT Name, PNPClass, ConfigManagerErrorCode, DeviceID FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0",
            "Name", "PNPClass", "ConfigManagerErrorCode", "DeviceID");
        if (rows is null)
            return Result.Fail("Could not read the devices from WMI (Win32_PnPEntity).");

        return rows
            .Select(r =>
            {
                var code = int.TryParse(r[2], out var c) ? c : -1;
                return new ProblemDevice(
                    string.IsNullOrWhiteSpace(r[0]) ? r[3] ?? "(unknown device)" : r[0]!.Trim(),
                    ClassName(r[1]),
                    code,
                    ProblemName(code),
                    r[3] ?? "");
            })
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Values hold names and numbers only (no English words), so the UI shows them as they are.
    /// Processor, memory, board, BIOS, graphics and disks. Parts WMI does not answer are left out.</summary>
    public static Result<IReadOnlyList<HardwareItem>> GetSummary()
    {
        var system = Wmi.Query(CimNamespace, "SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem",
            ManufacturerColumn, "Model", "TotalPhysicalMemory");
        if (system is null)
            return Result.Fail("Could not read the hardware summary from WMI (Win32_ComputerSystem).");

        var items = new List<HardwareItem>();
        foreach (var s in system)
            items.Add(new("Computer", Join(s[0], s[1])));
        AddProcessors(items);
        AddMemory(items, system.Count > 0 ? system[0][2] : null);
        AddMotherboards(items);
        AddBios(items);
        AddGraphics(items);
        AddDisks(items);
        return items.Where(i => i.Value.Length > 0).ToList();
    }

    private static void AddProcessors(List<HardwareItem> items)
    {
        foreach (var cpu in Wmi.Query(CimNamespace, "SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor",
                     "Name", "NumberOfCores", "NumberOfLogicalProcessors", "MaxClockSpeed") ?? [])
            items.Add(new("Processor", Join(cpu[0], $"{cpu[1]}C/{cpu[2]}T", $"{cpu[3]} MHz")));
    }

    private static void AddMemory(List<HardwareItem> items, string? totalMemory)
    {
        var modules = Wmi.Query(CimNamespace, "SELECT Capacity, Speed, Manufacturer, DeviceLocator FROM Win32_PhysicalMemory",
            "Capacity", "Speed", ManufacturerColumn, "DeviceLocator") ?? [];
        if (long.TryParse(totalMemory, out var bytes))
            items.Add(new("Memory", ByteFormatter.FormatBytes(bytes)));
        foreach (var m in modules)
        {
            var size = long.TryParse(m[0], out var moduleBytes) ? ByteFormatter.FormatBytes(moduleBytes) : "?";
            items.Add(new("Memory module", Join(m[3], size, m[1] is { Length: > 0 } speed && speed != "0" ? $"{speed} MT/s" : null, m[2])));
        }
    }

    private static void AddMotherboards(List<HardwareItem> items)
    {
        foreach (var board in Wmi.Query(CimNamespace, "SELECT Manufacturer, Product FROM Win32_BaseBoard", ManufacturerColumn, "Product") ?? [])
            items.Add(new("Motherboard", Join(board[0], board[1])));
    }

    private static void AddBios(List<HardwareItem> items)
    {
        foreach (var bios in Wmi.Query(CimNamespace, "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS",
                     ManufacturerColumn, "SMBIOSBIOSVersion", "ReleaseDate") ?? [])
            items.Add(new("BIOS", Join(bios[0], bios[1], DefenderStatus.CimDate(bios[2])?.ToShortDateString())));
    }

    private static void AddGraphics(List<HardwareItem> items)
    {
        foreach (var gpu in Wmi.Query(CimNamespace, "SELECT Name, DriverVersion FROM Win32_VideoController", "Name", "DriverVersion") ?? [])
            items.Add(new("Graphics", Join(gpu[0], gpu[1])));
    }

    private static void AddDisks(List<HardwareItem> items)
    {
        foreach (var disk in Wmi.Query(CimNamespace, "SELECT Model, Size, InterfaceType FROM Win32_DiskDrive", "Model", "Size", "InterfaceType") ?? [])
            items.Add(new("Disk", Join(disk[0], long.TryParse(disk[1], out var size) ? ByteFormatter.FormatBytes(size) : null, disk[2])));
    }

    private static string Join(params string?[] parts) =>
        string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));

    private static string ClassName(string? value) => string.IsNullOrWhiteSpace(value) ? "Other" : value.Trim();

    // Device Manager's problem codes (ConfigManagerErrorCode / CM_PROB_*).
    private static string ProblemName(int code) => code switch
    {
        1 => "Not configured correctly",
        3 => "Driver may be corrupted",
        10 => "Cannot start",
        12 => "Not enough free resources",
        14 => "Needs a restart",
        18 => "Drivers need reinstalling",
        19 => "Registry configuration is damaged",
        21 => "Being removed",
        22 => "Disabled",
        24 => "Not present or not working",
        28 => "No driver installed",
        29 => "Disabled by the firmware",
        31 => "Not working properly",
        32 => "Driver service is disabled",
        39 => "Driver cannot be loaded",
        43 => "Stopped after reporting problems",
        45 => "Not connected",
        48 => "Driver blocked from starting",
        52 => "Driver signature cannot be verified",
        _ => $"Problem code {code}",
    };
}
