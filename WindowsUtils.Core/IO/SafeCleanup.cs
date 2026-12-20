using System.ComponentModel;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using FluentResults;
using Microsoft.Win32.SafeHandles;

namespace WindowsUtils.Core.IO;

/// <summary>
/// Shared hardened deletion engine for fixed safe cleanup folders (Temp Cleaner, Dev Cache Cleaner).
/// A folder only counts when it is in the caller's current location list, so a stale row can never
/// delete anything else. Reparse points (junctions, symlinks) are never followed: each file is opened,
/// checked to still lie inside its cleanup folder, checked against the cutoff, and deleted through
/// that same handle. With <c>clearReadOnly</c> a file's read-only attribute is cleared through the
/// handle first (Go's module cache marks files read-only).
/// </summary>
internal static class SafeCleanup
{
    /// <summary>Measures a location without changing anything.</summary>
    public static CleanupSize Measure(CleanupLocation location, DateTime? cutoffUtc, CancellationToken cancellationToken = default)
    {
        var canClean = !location.NeedsElevation || Environment.IsPrivilegedProcess;
        long files = 0, bytes = 0, cleanableFiles = 0, cleanableBytes = 0;
        foreach (var file in EnumerateFiles(location.Roots, location.Pattern, location.Recursive))
        {
            cancellationToken.ThrowIfCancellationRequested();
            files++;
            bytes += file.Size;
            if (canClean && (cutoffUtc is not { } cutoff || file.ModifiedUtc < cutoff))
            {
                cleanableFiles++;
                cleanableBytes += file.Size;
            }
        }
        return new CleanupSize(location, files, bytes, cleanableFiles, cleanableBytes);
    }

    /// <summary>
    /// Permanently deletes the eligible files in <paramref name="location"/>, then removes subfolders
    /// left empty. Files that cannot be deleted are counted as skipped. Fails when none of the
    /// location's folders is in <paramref name="currentLocations"/> right now (then nothing is touched).
    /// </summary>
    public static Result<CleanupResult> Clean(
        CleanupLocation location,
        Func<IReadOnlyList<CleanupLocation>> currentLocations,
        DateTime? cutoffUtc,
        bool clearReadOnly,
        CancellationToken cancellationToken = default)
    {
        return ResolveRoots(location, currentLocations)
            .Map(roots => CleanRoots(roots, location, cutoffUtc, clearReadOnly, cancellationToken));
    }

    // A folder measured earlier may have been swapped for a junction since, and a caller may build its
    // own location: only roots that currentLocations returns right now (which re-runs IsSafeRoot) are
    // used, each pinned to its final path so every file can be checked against it.
    private static Result<IReadOnlyList<CleanupRoot>> ResolveRoots(CleanupLocation location, Func<IReadOnlyList<CleanupLocation>> currentLocations)
    {
        var known = currentLocations().SelectMany(l => l.Roots).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var resolved = location.Roots.Select(root => RequireKnownRoot(root, known).Bind(ResolveRoot)).ToList();
        var roots = resolved.Where(r => r.IsSuccess).Select(r => r.Value).ToList();
        if (roots.Count > 0)
            return roots;
        return Result.Fail($"{location.Name}: nothing was cleaned. "
            + (resolved.Count > 0 ? resolved[0].Errors[0].Message : "It has no folders."));
    }

    private static Result<string> RequireKnownRoot(string root, IReadOnlySet<string> known) =>
        known.Contains(root) ? root : Result.Fail<string>($"'{root}' is not a safe cleanup folder.");

    private static Result<CleanupRoot> ResolveRoot(string root)
    {
        // Read attributes only: the root itself is never deleted, and a non-admin may lack Delete on it.
        using var handle = Open(root, FileReadAttributes, FileFlagBackupSemantics, directory: true);
        if (handle.IsInvalid)
            return Win32Failure($"Could not open '{root}'");
        return FinalPath(handle).Map(final => new CleanupRoot(root, final));
    }

    private static CleanupResult CleanRoots(IReadOnlyList<CleanupRoot> roots, CleanupLocation location, DateTime? cutoffUtc,
        bool clearReadOnly, CancellationToken cancellationToken)
    {
        long deleted = 0, freed = 0, skipped = 0;
        foreach (var root in roots)
        {
            // Listed first so deleting does not disturb the enumeration.
            var candidates = new List<CacheFile>();
            foreach (var file in EnumerateFiles([root.Path], location.Pattern, location.Recursive))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (cutoffUtc is not { } cutoff || file.ModifiedUtc < cutoff)
                    candidates.Add(file);
            }

            foreach (var file in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = DeleteIfEligible(file.Path, root, cutoffUtc, directory: false, clearReadOnly);
                if (result.IsSuccess)
                {
                    deleted++;
                    freed += result.Value;
                }
                else
                {
                    skipped++;
                }
            }

            if (location.Recursive)
                RemoveEmptyFolders(root, cutoffUtc, clearReadOnly, cancellationToken);
        }
        return new CleanupResult(deleted, freed, skipped);
    }

    // One file or folder, as a railway on a single handle: open it without following a final link →
    // its real path must still be inside the root (a folder above it may have been swapped for a
    // junction since the scan) → old enough (when there is a cutoff), read from the handle → optionally
    // clear the read-only attribute on that handle → mark for deletion on that handle. Files are opened
    // sharing Delete only, so no program can rewrite one between the checks and the deletion; Windows
    // removes it when the handle closes. Returns the freed size.
    private static Result<long> DeleteIfEligible(string path, CleanupRoot root, DateTime? cutoffUtc, bool directory, bool clearReadOnly)
    {
        var access = Delete | FileReadAttributes;
        if (clearReadOnly && !directory)
            access |= FileWriteAttributes;
        using var handle = Open(path, access, FileFlagOpenReparsePoint | (directory ? FileFlagBackupSemantics : 0), directory);
        if (handle.IsInvalid)
            return Win32Failure($"Could not open '{path}'");
        return FinalPath(handle)
            .Bind(final => RequireInside(final, root))
            .Bind(() => RequireOld(handle, cutoffUtc, directory))
            .Bind(size => (clearReadOnly && !directory ? ClearReadOnly(handle) : Result.Ok())
                .Bind(() => MarkForDeletion(handle))
                .ToResult(size));
    }

    private static Result RequireInside(string finalPath, CleanupRoot root) =>
        Result.OkIf(finalPath.StartsWith(root.FinalPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            () => $"'{finalPath}' is outside '{root.FinalPath}'.");

    // Files go by their last write, folders by their creation (a folder's write time changes whenever
    // a file in it is deleted). A folder frees no space of its own.
    private static Result<long> RequireOld(SafeFileHandle handle, DateTime? cutoffUtc, bool directory)
    {
        try
        {
            if (cutoffUtc is { } cutoff)
            {
                var time = directory ? File.GetCreationTimeUtc(handle) : File.GetLastWriteTimeUtc(handle);
                if (time >= cutoff)
                    return Result.Fail<long>("Changed too recently.");
            }
            return directory ? 0 : RandomAccess.GetLength(handle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Fail<long>(new ExceptionalError(ex.Message, ex));
        }
    }

    // FILE_BASIC_INFO: four 8-byte times (0 = leave unchanged), then FileAttributes and padding. A raw
    // 40-byte buffer keeps the layout identical on x64 and arm64; FileAttributes = Normal clears ReadOnly.
    private static Result ClearReadOnly(SafeFileHandle handle)
    {
        var buffer = Marshal.AllocHGlobal(FileBasicInfoSize);
        try
        {
            for (var i = 0; i < FileBasicInfoSize; i++)
                Marshal.WriteByte(buffer, i, 0);
            Marshal.WriteInt32(buffer, FileBasicInfoAttributesOffset, (int)FileAttributes.Normal);
            return SetFileInformationByHandle(handle, FileBasicInfoClass, buffer, FileBasicInfoSize)
                ? Result.Ok()
                : Win32Failure("Could not clear the read-only attribute");
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    // Fails for folders that are not empty, which is what keeps them.
    private static Result MarkForDeletion(SafeFileHandle handle)
    {
        var info = new FileDispositionInfo { DeleteFile = true };
        return SetFileInformationByHandle(handle, FileDispositionInfoClass, ref info, (uint)Marshal.SizeOf<FileDispositionInfo>())
            ? Result.Ok()
            : Win32Failure("Could not delete");
    }

    private static Result<string> FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[512];
        var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        if (length > buffer.Length) // too small: length is the size needed
        {
            buffer = new char[length];
            length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        }
        if (length == 0 || length >= buffer.Length)
            return Win32Failure("Could not resolve the real path");
        var path = new string(buffer, 0, (int)length);
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
            ? path[4..]
            : Result.Fail<string>($"'{path}' is not on a local drive.");
    }

    private static Result Win32Failure(string what)
    {
        var exception = new Win32Exception(Marshal.GetLastPInvokeError());
        return Result.Fail(new ExceptionalError($"{what}: {exception.Message}", exception));
    }

    private readonly record struct CleanupRoot(string Path, string FinalPath);

    private readonly record struct CacheFile(string Path, long Size, DateTime ModifiedUtc);

    private static IEnumerable<CacheFile> EnumerateFiles(IEnumerable<string> roots, string pattern, bool recursive)
    {
        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
                continue;
            var files = new FileSystemEnumerable<CacheFile>(root,
                (ref FileSystemEntry entry) => new CacheFile(entry.ToFullPath(), entry.Length, entry.LastWriteTimeUtc.UtcDateTime),
                CreateOptions(recursive))
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                    !entry.IsDirectory && FileSystemName.MatchesSimpleExpression(pattern, entry.FileName),
            };

            IEnumerator<CacheFile> enumerator;
            try
            {
                enumerator = files.GetEnumerator();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            using (enumerator)
            {
                while (true)
                {
                    try
                    {
                        if (!enumerator.MoveNext())
                            break;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        break; // root vanished or became unreadable mid-scan
                    }
                    yield return enumerator.Current;
                }
            }
        }
    }

    // Deepest first, so a parent emptied by removing its children goes too. The root itself stays.
    // Folders created recently are kept for the same reason recent files are; folders that are not
    // empty fail to be marked for deletion and stay as well.
    private static void RemoveEmptyFolders(CleanupRoot root, DateTime? cutoffUtc, bool clearReadOnly, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(root.Path))
            return;
        var folders = new List<string>();
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(root.Path, "*", CreateOptions(recursive: true)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                folders.Add(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        folders.Sort((a, b) => b.Length.CompareTo(a.Length));
        foreach (var folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = DeleteIfEligible(folder, root, cutoffUtc, directory: true, clearReadOnly); // in use, not empty or recent: kept
        }
    }

    internal static EnumerationOptions CreateOptions(bool recursive) => new()
    {
        RecurseSubdirectories = recursive,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint,
    };

    // Guards against a misconfigured location (e.g. TEMP=C:\ or an empty environment override) turning
    // a cleanup location into a drive root, the Windows folder or the user profile. The root must exist
    // on a local drive, and neither it nor any folder above it may be a junction or symlink: enumeration
    // skips reparse points below the root, but a link above it would point the whole root elsewhere.
    internal static bool IsSafeRoot(string root)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
                return false;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (full.Length <= 3 || full[1] != ':' || full[2] != '\\')
                return false; // not a drive path, or the drive root itself

            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var userData = new[]
            {
                profile.Length > 0 ? Path.Combine(profile, "Downloads") : "",
                profile.Length > 0 ? Path.Combine(profile, "OneDrive") : "",
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                Environment.GetFolderPath(Environment.SpecialFolder.Favorites),
            }
                .Where(path => path.Length > 0)
                .Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
                .ToList();
            var protectedFolders = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                profile,
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            }
                .Where(path => path.Length > 0)
                .Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
                .ToList();

            static bool SameOrInside(string path, string folder) =>
                path.Equals(folder, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

            // A protected folder itself, or a folder above one (C:\Users sits above every profile, AppData
            // above Local and Roaming), is never a cleanup root. Nor is anything inside user data folders
            // (Documents\some-cache): caches belong in their own folders or below the profile's dot/AppData folders.
            if (protectedFolders.Concat(userData).Any(folder => SameOrInside(folder, full)))
                return false;
            if (userData.Any(folder => SameOrInside(full, folder)))
                return false;

            var info = new DirectoryInfo(full);
            if (!info.Exists)
                return false;
            for (var folder = info; folder.Parent is not null; folder = folder.Parent)
            {
                if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return false;
            }
            return new DriveInfo(full[..3]).DriveType is DriveType.Fixed or DriveType.Removable;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ---- Win32: open without following a final link, read the real path, delete by handle ----

    private const uint Delete = 0x00010000;
    private const uint FileReadAttributes = 0x0080;
    private const uint FileWriteAttributes = 0x0100;
    private const uint FileShareRead = 0x1;
    private const uint FileShareWrite = 0x2;
    private const uint FileShareDelete = 0x4;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const int FileBasicInfoClass = 0;
    private const int FileBasicInfoSize = 40;
    private const int FileBasicInfoAttributesOffset = 32;
    private const int FileDispositionInfoClass = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfo
    {
        [MarshalAs(UnmanagedType.U1)]
        public bool DeleteFile;
    }

    // Folders may be open elsewhere (Explorer), so they share everything; files share Delete only.
    private static SafeFileHandle Open(string path, uint access, uint flags, bool directory) =>
        CreateFile(path, access,
            directory ? FileShareRead | FileShareWrite | FileShareDelete : FileShareDelete,
            IntPtr.Zero, OpenExisting, flags, IntPtr.Zero);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] filePath, uint filePathLength, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int fileInformationClass,
        ref FileDispositionInfo fileInformation, uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int fileInformationClass,
        IntPtr fileInformation, uint bufferSize);
}
