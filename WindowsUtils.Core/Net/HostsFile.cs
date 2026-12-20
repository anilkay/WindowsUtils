using System.Runtime.Versioning;
using System.Text;
using FluentResults;

namespace WindowsUtils.Core.Net;

/// <summary>An active mapping in the hosts file: one address and its host names, with the 1-based line number.</summary>
public sealed record HostsEntry(int LineNumber, string Address, IReadOnlyList<string> HostNames);

/// <summary>Outcome of <see cref="HostsFile.Save"/>: where the previous file was backed up.</summary>
public sealed record HostsSaveResult(string BackupPath);

/// <summary>
/// The Windows hosts file (<c>%SystemRoot%\System32\drivers\etc\hosts</c>). <see cref="Read"/> and
/// <see cref="Parse"/> are read-only; <see cref="Save"/> writes the new content after copying the
/// current file to a timestamped backup next to it, and needs Administrator privileges (the file sits
/// in the system folder). The DNS cache is not flushed automatically.
/// </summary>
[SupportedOSPlatform("windows")]
public static class HostsFile
{
    /// <summary>Full path of this PC's hosts file.</summary>
    public static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");

    /// <summary>Reads the hosts file as text. Fails when the file cannot be read.</summary>
    public static Result<string> Read()
    {
        try
        {
            return File.ReadAllText(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Fail(new ExceptionalError($"Could not read the hosts file: {ex.Message}", ex));
        }
    }

    /// <summary>Reads the hosts file and returns its active (non-comment) mappings.</summary>
    public static Result<IReadOnlyList<HostsEntry>> GetEntries() => Read().Map(Parse);

    /// <summary>Active mappings in <paramref name="content"/>: an IP address, one or more host names,
    /// and an optional trailing <c>#</c> comment. Blank, comment and malformed lines are skipped.</summary>
    public static IReadOnlyList<HostsEntry> Parse(string content)
    {
        var entries = new List<HostsEntry>();
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var comment = line.IndexOf('#');
            if (comment >= 0)
                line = line[..comment].Trim();
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !System.Net.IPAddress.TryParse(parts[0], out _))
                continue;
            entries.Add(new HostsEntry(i + 1, parts[0], parts.Skip(1).ToList()));
        }
        return entries;
    }

    /// <summary>
    /// Replaces the hosts file with <paramref name="content"/> after copying the current file to a
    /// timestamped <c>hosts-backup-*.bak</c> next to it. Needs Administrator privileges.
    /// </summary>
    public static Result<HostsSaveResult> Save(string content)
    {
        if (!Environment.IsPrivilegedProcess)
            return Result.Fail("Saving the hosts file needs Administrator privileges. Run WindowsUtils as Administrator and try again.");
        return SaveTo(FilePath, content);
    }

    // Backup, write to a temporary file, then replace in one move; a failed write leaves the current
    // file alone and the temporary file is removed. Internal so the backup/move path can be tested
    // on a temporary file without touching the real hosts file.
    internal static Result<HostsSaveResult> SaveTo(string path, string content)
    {
        string? temp = null;
        try
        {
            var directory = Path.GetDirectoryName(path)
                ?? throw new IOException("The hosts file folder could not be resolved.");
            var backup = Path.Combine(directory, $"hosts-backup-{DateTime.Now:yyyyMMdd-HHmmss-fff}.bak");
            File.Copy(path, backup, overwrite: false);
            temp = Path.Combine(directory, $"hosts.tmp-{Guid.NewGuid():N}");
            File.WriteAllText(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, path, overwrite: true);
            return Result.Ok(new HostsSaveResult(backup));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Fail(new ExceptionalError($"Could not save the hosts file: {ex.Message}", ex));
        }
        finally
        {
            if (temp is not null && File.Exists(temp))
            {
                try
                {
                    File.Delete(temp);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best effort: the original file was not touched.
                }
            }
        }
    }
}
