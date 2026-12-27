using System.ComponentModel;
using System.Security.Cryptography;
using FluentResults;
using WindowsUtils.Core;
using WindowsUtils.Core.Hashing;
using WindowsUtils.Core.IO;

namespace WindowsUtils.AI;

public static partial class PcTools
{
    [Description("Lists drives with type, volume label, file system and free/total space (and free %).")]
    public static string GetDrives() => Run(() => Lines(DriveInfo.GetDrives().Select(d =>
    {
        if (!d.IsReady)
            return $"{d.Name} ({d.DriveType}, not ready)";
        try
        {
            var freePercent = d.TotalSize > 0 ? d.AvailableFreeSpace * 100.0 / d.TotalSize : 0;
            return $"{d.Name} ({d.DriveType}, {d.VolumeLabel}, {d.DriveFormat}) "
                + $"free {ByteFormatter.FormatBytes(d.AvailableFreeSpace)} of {ByteFormatter.FormatBytes(d.TotalSize)} "
                + $"({freePercent:0.#}% free)";
        }
        catch (Exception)
        {
            return $"{d.Name} ({d.DriveType}, not readable)";
        }
    })));

    [Description("Lists files and folders in a directory. Read-only.")]
    public static string ListFiles(
        [Description("Directory path (e.g. C:\\Temp) or a shortcut: Documents, Desktop, Downloads.")] string directory,
        [Description("Search pattern, e.g. *.log.")] string pattern = "*.*",
        [Description("Maximum entries to return (1-100).")] int maxResults = 50) => Run(() =>
        RequireDirectory(directory)
            .Map(resolved => Directory.EnumerateFileSystemEntries(resolved, OrDefault(pattern, "*.*"))
                .Take(Math.Clamp(maxResults, 1, 100)).ToArray())
            .Map(entries => entries.Length == 0 ? "(empty)" : Lines(entries)));

    [Description("Lists subfolders in a directory. Read-only.")]
    public static string ListFolders(
        [Description("Directory path (e.g. C:\\Temp) or a shortcut: Documents, Desktop, Downloads.")] string directory,
        [Description("Search pattern, e.g. Proj*.")] string pattern = "*",
        [Description("Maximum entries to return (1-100).")] int maxResults = 50) => Run(() =>
        RequireDirectory(directory)
            .Map(resolved => Directory.EnumerateDirectories(resolved, OrDefault(pattern, "*"))
                .Take(Math.Clamp(maxResults, 1, 100)).ToArray())
            .Map(entries => entries.Length == 0 ? "(empty)" : Lines(entries)));

    [Description("Lists the largest files in a folder, sorted by size descending. Use for 'biggest files' questions.")]
    public static string GetLargestFiles(
        [Description("Directory path (e.g. C:\\Temp) or a shortcut: Documents, Desktop, Downloads.")] string directory = "Documents",
        [Description("How many files to return (1-50).")] int top = 10,
        [Description("Search subfolders too.")] bool recursive = true) => Run(() =>
        RequireDirectory(directory)
            .Bind(resolved => WithoutScanErrors(FileScanner.FindLargestFiles([resolved], Math.Clamp(top, 1, 50), recursive: recursive)))
            .Map(scan => scan.Items.Count == 0
                ? "(empty)"
                : Lines(scan.Items.Select(f => $"{ByteFormatter.FormatBytes(f.Size),-10} {f.FullPath}"))));

    [Description("Finds duplicate files (identical content, confirmed by SHA-256) in a folder and its subfolders. "
        + "Returns groups sorted by space that could be freed. Read-only: it never deletes anything.")]
    public static string FindDuplicateFiles(
        [Description("Directory path (e.g. C:\\Temp) or a shortcut: Documents, Desktop, Downloads, UserProfile.")] string directory = "Documents",
        [Description("Ignore files smaller than this many megabytes (0 = any size).")] int minSizeMb = 1,
        [Description("Maximum number of duplicate groups to return (1-50).")] int maxGroups = 20,
        CancellationToken cancellationToken = default) => Run(() =>
        RequireDirectory(directory)
            .Bind(resolved => WithoutScanErrors(DuplicateFinder.FindDuplicates(
                [resolved], Math.Max(0, minSizeMb) * 1024L * 1024L, cancellationToken: cancellationToken)))
            .Map(scan => DescribeDuplicates(scan.Items, scan.Scanned, Math.Clamp(maxGroups, 1, 50))));

    private static string DescribeDuplicates(IReadOnlyList<DuplicateGroup> groups, long scanned, int maxGroups)
    {
        if (groups.Count == 0)
            return $"No duplicates found ({scanned:N0} files scanned).";

        var lines = new List<string>
        {
            $"{groups.Count:N0} duplicate groups in {scanned:N0} files; "
                + $"{ByteFormatter.FormatBytes(groups.Sum(g => g.WastedBytes))} could be freed by keeping one copy of each."
                + (groups.Count > maxGroups ? $" Showing the top {maxGroups}." : ""),
        };
        foreach (var group in groups.Take(maxGroups))
        {
            lines.Add($"- {group.Files.Count} copies of {ByteFormatter.FormatBytes(group.Size)} "
                + $"(wastes {ByteFormatter.FormatBytes(group.WastedBytes)}), oldest first:");
            lines.AddRange(group.Files.Take(10).Select(f => $"    {f.FullPath}  ({f.Modified:g})"));
            if (group.Files.Count > 10)
                lines.Add($"    ...and {group.Files.Count - 10} more");
        }
        return Lines(lines);
    }

    [Description("Shows what takes up space inside a folder: its direct subfolders (with total size) and files, largest first. Read-only.")]
    public static string GetFolderSizes(
        [Description("Directory path (e.g. C:\\Temp) or a shortcut: Documents, Desktop, Downloads, UserProfile.")] string directory = "Documents",
        [Description("Maximum items to return (1-50).")] int top = 20,
        CancellationToken cancellationToken = default) => Run(() =>
        RequireDirectory(directory)
            .Map(resolved => (Folder: resolved, Items: FileScanner.GetFolderContents(resolved, cancellationToken)))
            .Map(scan =>
            {
                if (scan.Items.Count == 0)
                    return "(empty)";
                var shown = Math.Clamp(top, 1, 50);
                var lines = new List<string>
                {
                    $"{scan.Folder}: {scan.Items.Count} items, total {ByteFormatter.FormatBytes(scan.Items.Sum(i => i.Size))}"
                        + (scan.Items.Count > shown ? $". Showing the largest {shown}." : "."),
                };
                lines.AddRange(scan.Items.Take(shown).Select(i =>
                    $"{ByteFormatter.FormatBytes(i.Size),-10} {(i.IsFolder ? "[folder]" : "[file]  ")} {i.Name}"));
                return Lines(lines);
            }));

    [Description("Reports how much space temporary and cache files take in the safe cleanup locations (user and Windows Temp, "
        + "Windows Update download cache, thumbnail cache, Edge/Chrome/Firefox caches, error reports, crash dumps), "
        + "and how much could be cleaned (files older than 24 hours). Windows Update cache is left out while a restart is pending "
        + "and shows nothing cleanable without Administrator. Read-only: it never deletes anything; cleaning is done by the user on the Temp Cleaner screen.")]
    public static string GetTempCleanupSizes(CancellationToken cancellationToken = default) => Run(() =>
    {
        var sizes = TempCleaner.GetLocations().Select(l => TempCleaner.Measure(l, cancellationToken)).ToList();
        if (sizes.Count == 0)
            return "(no temp or cache locations found)";
        var lines = new List<string>
        {
            $"Total {ByteFormatter.FormatBytes(sizes.Sum(s => s.Bytes))}; "
                + $"{ByteFormatter.FormatBytes(sizes.Sum(s => s.CleanableBytes))} could be cleaned (older than 24 hours).",
        };
        lines.AddRange(sizes.Select(s =>
            $"{s.Location.Name}: {ByteFormatter.FormatBytes(s.Bytes)} in {s.Files:N0} files, "
            + $"cleanable {ByteFormatter.FormatBytes(s.CleanableBytes)} ({string.Join("; ", s.Location.Roots.Take(3))}"
            + (s.Location.Roots.Count > 3 ? $"; +{s.Location.Roots.Count - 3} more" : "") + ")"));
        return Lines(lines);
    });

    [Description("Reports how much space developer package caches take (NuGet, npm, pnpm, Yarn, pip, uv, Poetry, Cargo, "
        + "Go, Gradle, Composer, Pub), with file counts and folders. Read-only: it never deletes anything; "
        + "cleaning is done by the user on the Dev Cache Cleaner screen.")]
    public static string GetDevCacheSizes(CancellationToken cancellationToken = default) => Run(() =>
    {
        var sizes = DevCacheCleaner.GetLocations().Select(l => DevCacheCleaner.Measure(l, cancellationToken)).ToList();
        if (sizes.Count == 0)
            return "(no developer package caches found)";
        var lines = new List<string>
        {
            $"Total {ByteFormatter.FormatBytes(sizes.Sum(s => s.Bytes))} in {sizes.Count} cache(s).",
        };
        lines.AddRange(sizes.Select(s =>
            $"{s.Location.Name}: {ByteFormatter.FormatBytes(s.Bytes)} in {s.Files:N0} files "
            + $"({string.Join("; ", s.Location.Roots.Take(3))}{(s.Location.Roots.Count > 3 ? $"; +{s.Location.Roots.Count - 3} more" : "")})"));
        return Lines(lines);
    });

    [Description("Finds the build output folders (bin and obj) of .NET projects under a source folder and reports how much "
        + "space they use. A folder only counts when it sits next to a .csproj, .fsproj, .vbproj or .vcxproj file. "
        + "Read-only: it never deletes anything; deleting is done by the user on the Build Cleaner screen.")]
    public static string GetDotNetBuildOutputs(
        [Description("Folder that holds your projects or repositories (e.g. C:\\Users\\me\\source\\repos) or a shortcut: repos.")] string directory = "repos",
        [Description("Maximum folders to list (1-100).")] int maxResults = 30,
        CancellationToken cancellationToken = default) => Run(() =>
        RequireDirectory(directory)
            .Bind(resolved => BuildArtifactCleaner.Scan(resolved, cancellationToken: cancellationToken))
            .Map(scan => DescribeBuildOutputs(scan, Math.Clamp(maxResults, 1, 100))));

    private static string DescribeBuildOutputs(BuildArtifactScan scan, int maxResults)
    {
        if (scan.Artifacts.Count == 0)
            return $"No bin or obj folders found under {scan.Root} ({scan.ProjectsScanned:N0} projects).";
        var lines = new List<string>
        {
            $"{scan.Artifacts.Count:N0} bin/obj folders in {scan.ProjectsScanned:N0} projects under {scan.Root}: "
                + $"{ByteFormatter.FormatBytes(scan.Bytes)} in {scan.Files:N0} files."
                + (scan.Artifacts.Count > maxResults ? $" Showing the largest {maxResults}." : ""),
        };
        lines.AddRange(scan.Artifacts.Take(maxResults).Select(a =>
            $"{ByteFormatter.FormatBytes(a.Bytes),-10} {a.Folder}"));
        if (scan.Errors.Count > 0)
            lines.Add($"Could not read some of the folder: {scan.Errors[0].Message}");
        return Lines(lines);
    }

    [Description("Lists the processes that currently have a file open (Windows Restart Manager): process name, PID, "
        + "service short name, application name and type. Read-only: nothing is closed or restarted. Local drive paths only.")]
    public static string GetFileLocks(
        [Description("Full file path.")] string path,
        CancellationToken cancellationToken = default) => Run(() =>
        RequireLocalFile(path).Bind(local =>
            OperatingSystem.IsWindows()
                ? FileLocks.Get(local, cancellationToken).Map(locks => DescribeFileLocks(local, locks))
                : NotOnWindows("File locks")));

    private static string DescribeFileLocks(string path, IReadOnlyList<FileLockEntry> locks)
    {
        if (locks.Count == 0)
            return $"No process is using {path}.";
        return $"{locks.Count} process(es) are using {path}:{Environment.NewLine}" + Lines(locks.Select(l =>
            $"{l.ProcessName} (PID {l.ProcessId})"
            + (l.ServiceName.Length > 0 ? $", service {l.ServiceName}" : "")
            + (l.AppName.Length > 0 ? $", {l.AppName}" : "")
            + $" [{l.ApplicationType}]"));
    }

    [Description("Reads a text file. Read-only. The user is asked to allow each call.")]
    public static string ReadTextFile(
        [Description("Full file path.")] string path,
        [Description("Maximum characters to return (max 20000).")] int maxChars = 8000) => Run(() =>
        RequireLocalFile(path).Map(local => ReadStart(local, Math.Clamp(maxChars, 1, 20000))));

    // Read only what will be returned: an approved multi-GB log must not be pulled into
    // memory in full just to show its first 20,000 characters.
    private static string ReadStart(string path, int maxChars)
    {
        using var reader = new StreamReader(path);
        var buffer = new char[maxChars];
        var read = reader.Read(buffer, 0, maxChars);
        var text = new string(buffer, 0, read);
        return reader.Peek() >= 0 ? text + "\n...(truncated)" : text;
    }

    [Description("Computes the hash of a file. Read-only.")]
    public static string ComputeFileHash(
        [Description("Full file path.")] string path,
        [Description("Algorithm: MD5, SHA-1, SHA-256, or SHA-512.")] string algorithm = "SHA-256") => Run(() =>
        RequireLocalFile(path).Bind(local =>
            RequireAlgorithm(algorithm).Bind(parsed =>
                FileHasher.ComputeHashes(local, [parsed])
                    .Map(hashes => $"{DisplayName(parsed)}: {hashes[parsed]}"))));

    [Description("Checks whether a file matches an expected hash. Picks the algorithm from the hash length.")]
    public static string VerifyFileHash(
        [Description("Full file path.")] string path,
        [Description("Expected hash in hex (MD5=32 chars, SHA-1=40, SHA-256=64, SHA-512=128).")] string expectedHash) => Run(() =>
        RequireLocalFile(path).Bind(local =>
        {
            var expected = expectedHash.Trim().ToLowerInvariant();
            return AlgorithmFromLength(expected).Bind(parsed =>
                FileHasher.ComputeHashes(local, [parsed]).Map(hashes =>
                    FileHasher.FindMatch(hashes, expected) is not null
                        ? $"MATCH ({DisplayName(parsed)})"
                        : $"NO MATCH ({DisplayName(parsed)}). Expected {expected}, got {hashes[parsed]}."));
        }));

    // ---- Railway plumbing -------------------------------------------------------------------

    // Exit of every tool: success is the text itself, a failure is its first error's message.
    // Errors that wrap an exception (ExceptionalError, e.g. an unreadable file from FileHasher)
    // read "Error: ..." like an exception caught here; check failures keep their own wording.
    // Cancellation is not a failure: it propagates so the chat can cancel the whole request.
    private static Result<(IReadOnlyList<T> Items, long Scanned)> WithoutScanErrors<T>(
        (IReadOnlyList<T> Items, long Scanned, IReadOnlyList<ScanError> Errors) scan)
    {
        if (scan.Errors.Count > 0)
            return Result.Fail($"Error: {scan.Errors[0].Message}");
        return (scan.Items, scan.Scanned);
    }

    private static Result<HashAlgorithmName> RequireAlgorithm(string algorithm)
    {
        if (ParseAlgorithm(algorithm) is { } parsed)
            return parsed;
        return Result.Fail<HashAlgorithmName>($"Unknown algorithm '{algorithm}'. Use MD5, SHA-1, SHA-256, or SHA-512.");
    }

    private static Result<HashAlgorithmName> AlgorithmFromLength(string expected)
    {
        if (expected.Length == 32)
            return HashAlgorithmName.MD5;
        if (expected.Length == 40)
            return HashAlgorithmName.SHA1;
        if (expected.Length == 64)
            return HashAlgorithmName.SHA256;
        if (expected.Length == 128)
            return HashAlgorithmName.SHA512;
        return Result.Fail<HashAlgorithmName>($"Cannot tell the algorithm from a {expected.Length}-character hash.");
    }

    // NOTE: plain if-chain (not a switch expression with a `_ => null` arm). Roslyn compiles
    // the null arm of a nullable-struct switch through the struct's implicit string operator
    // with a null string, which throws ArgumentNullException.
    private static HashAlgorithmName? ParseAlgorithm(string algorithm)
    {
        var key = algorithm.Trim().ToUpperInvariant().Replace("-", "", StringComparison.Ordinal);
        if (key == "MD5")
            return HashAlgorithmName.MD5;
        if (key == "SHA1")
            return HashAlgorithmName.SHA1;
        if (key == "SHA256")
            return HashAlgorithmName.SHA256;
        if (key == "SHA512")
            return HashAlgorithmName.SHA512;
        return null;
    }

    private static string DisplayName(HashAlgorithmName algorithm)
    {
        if (algorithm == HashAlgorithmName.MD5)
            return "MD5";
        if (algorithm == HashAlgorithmName.SHA1)
            return "SHA-1";
        if (algorithm == HashAlgorithmName.SHA256)
            return "SHA-256";
        if (algorithm == HashAlgorithmName.SHA384)
            return "SHA-384";
        if (algorithm == HashAlgorithmName.SHA512)
            return "SHA-512";
        return algorithm.Name ?? "Unknown";
    }
}
