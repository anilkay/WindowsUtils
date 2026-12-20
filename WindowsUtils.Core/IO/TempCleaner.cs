using System.Security;
using FluentResults;
using Microsoft.Win32;

namespace WindowsUtils.Core.IO;

/// <summary>A fixed, known-safe place for temporary or cache files. <paramref name="Pattern"/> limits
/// which files count (e.g. <c>thumbcache_*.db</c>); <paramref name="Recursive"/> includes subfolders.
/// <paramref name="NeedsElevation"/> marks system folders whose files only an elevated process can delete.</summary>
public sealed record CleanupLocation(string Name, string Description, IReadOnlyList<string> Roots, string Pattern = "*", bool Recursive = true, bool NeedsElevation = false);

/// <summary>Size of a <see cref="CleanupLocation"/>: everything in it, and the part old enough to be cleaned.</summary>
public sealed record CleanupSize(CleanupLocation Location, long Files, long Bytes, long CleanableFiles, long CleanableBytes);

/// <summary>Outcome of <see cref="TempCleaner.Clean"/>. Skipped files were recent, in use, read-only,
/// access denied, or no longer inside the location's folder.</summary>
public sealed record CleanupResult(long DeletedFiles, long FreedBytes, long SkippedFiles);

/// <summary>
/// Temp and cache cleaner limited to a fixed list of safe locations (temp folders, the Windows Update
/// download cache, browser and thumbnail caches, error reports, crash dumps). <see cref="Clean"/> only accepts folders that <see cref="GetLocations"/>
/// returns right now. Only files untouched for <see cref="MinimumAge"/> are deleted, so files a running program
/// just wrote stay; files in use are skipped. Reparse points (junctions, symlinks) are never followed: each file
/// is opened, checked to still lie inside its cleanup folder, and deleted through that same handle.
/// Deletion is permanent. The Windows Update cache is left out while a restart is pending, and a location
/// that needs Administrator shows nothing cleanable (and refuses to clean) in a non-elevated process.
/// The folder validation and handle-based deletion live in <see cref="SafeCleanup"/>.
/// </summary>
public static class TempCleaner
{
    /// <summary>Files modified more recently than this are kept (an installer may still be using them).</summary>
    public static readonly TimeSpan MinimumAge = TimeSpan.FromHours(24);

    /// <summary>The safe locations that exist on this PC. Locations whose folders are all missing are left out,
    /// and so is the Windows Update cache while a restart is pending.</summary>
    public static IReadOnlyList<CleanupLocation> GetLocations()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var userTemp = Path.GetTempPath();

        var candidates = new List<CleanupLocation>
        {
            // %TEMP% is a user setting: it is only cleaned when it looks like a temp folder, so a TEMP
            // pointing at Documents or D:\Projects can never get its files deleted.
            new("User Temp", "Your temporary files (%TEMP%).", IsTempFolder(userTemp, local) ? [userTemp] : []),
            new("Windows Temp", "System temporary files (needs Administrator to clean most of them).", [Path.Combine(windows, "Temp")]),
        };
        // A pending restart may still need the downloaded update files, so clean the cache only between restarts.
        if (!IsRestartPending())
        {
            candidates.Add(new("Windows Update Cache", "Downloaded Windows Update files (SoftwareDistribution\\Download); Windows Update downloads them again when needed. Cleaning needs Administrator.",
                [Path.Combine(windows, @"SoftwareDistribution\Download")], NeedsElevation: true));
        }
        candidates.AddRange(new CleanupLocation[]
        {
            new("Thumbnail Cache", "Explorer thumbnail cache; rebuilt automatically.",
                [Path.Combine(local, @"Microsoft\Windows\Explorer")], "thumbcache_*.db", Recursive: false),
            new("Edge Cache", "Microsoft Edge web cache (all profiles).", ChromiumCaches(Path.Combine(local, @"Microsoft\Edge\User Data"))),
            new("Chrome Cache", "Google Chrome web cache (all profiles).", ChromiumCaches(Path.Combine(local, @"Google\Chrome\User Data"))),
            new("Firefox Cache", "Mozilla Firefox web cache (all profiles).", Subfolders(Path.Combine(local, @"Mozilla\Firefox\Profiles"), "cache2")),
            new("Error Reports", "Windows Error Reporting archives and queues.",
                [Path.Combine(local, @"Microsoft\Windows\WER"), Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive"),
                 Path.Combine(programData, @"Microsoft\Windows\WER\ReportQueue")]),
            new("Crash Dumps", "Memory dumps written when programs crash.", [Path.Combine(local, "CrashDumps")]),
        });

        return candidates
            .Select(c => c with { Roots = c.Roots.Where(SafeCleanup.IsSafeRoot).Distinct(StringComparer.OrdinalIgnoreCase).ToList() })
            .Where(c => c.Roots.Count > 0)
            .ToList();
    }

    /// <summary>Measures a location without changing anything. Nothing counts as cleanable in a location that
    /// needs Administrator when this process is not elevated.</summary>
    public static CleanupSize Measure(CleanupLocation location, CancellationToken cancellationToken = default) =>
        SafeCleanup.Measure(location, DateTime.UtcNow - MinimumAge, cancellationToken);

    /// <summary>
    /// Permanently deletes the files in <paramref name="location"/> older than <see cref="MinimumAge"/>,
    /// then removes subfolders left empty. Files that cannot be deleted are counted as skipped. Fails when
    /// none of the location's folders is a current, safe cleanup folder (then nothing is touched).
    /// </summary>
    public static Result<CleanupResult> Clean(CleanupLocation location, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            return Result.Fail("Temp cleaning is only available on Windows.");
        if (location.NeedsElevation && !Environment.IsPrivilegedProcess)
            return Result.Fail($"{location.Name}: needs Administrator privileges to clean.");
        return SafeCleanup.Clean(location, GetLocations, DateTime.UtcNow - MinimumAge, clearReadOnly: false, cancellationToken);
    }

    // Chromium keeps one folder per profile ("Default", "Profile 1", ...), each with a Cache and Code Cache.
    private static List<string> ChromiumCaches(string userData)
    {
        var caches = new List<string>();
        foreach (var profile in SafeSubdirectories(userData))
        {
            caches.Add(Path.Combine(profile, @"Cache\Cache_Data"));
            caches.Add(Path.Combine(profile, "Code Cache"));
        }
        return caches;
    }

    private static List<string> Subfolders(string parent, string child) =>
        SafeSubdirectories(parent).Select(p => Path.Combine(p, child)).ToList();

    private static IEnumerable<string> SafeSubdirectories(string parent)
    {
        try
        {
            return Directory.Exists(parent)
                ? Directory.EnumerateDirectories(parent, "*", SafeCleanup.CreateOptions(recursive: false)).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // Windows Update may still need the downloaded update files to finish an install: a restart is
    // pending when Windows Update asks for one or servicing (CBS) has one waiting. If the registry
    // cannot be read, assume one is pending so the cache is left alone.
    private static bool IsRestartPending()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var updateRestart = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            if (updateRestart is not null)
                return true;
            using var servicingRestart = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            return servicingRestart is not null;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    // %TEMP% counts as a temp folder when it is %LOCALAPPDATA%\Temp (or a folder below it, as in
    // remote sessions) or its own name is Temp/Tmp, e.g. D:\Temp.
    private static bool IsTempFolder(string path, string localAppData)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (localAppData.Length > 0)
            {
                var localTemp = Path.Combine(localAppData, "Temp");
                if (full.Equals(localTemp, StringComparison.OrdinalIgnoreCase)
                    || full.StartsWith(localTemp + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return Path.GetFileName(full) is { } name
                && (name.Equals("Temp", StringComparison.OrdinalIgnoreCase) || name.Equals("Tmp", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            return false;
        }
    }
}
