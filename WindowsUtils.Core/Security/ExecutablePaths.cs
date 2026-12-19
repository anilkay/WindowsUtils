namespace WindowsUtils.Core.Security;

/// <summary>
/// Turns the command lines Windows stores for services and scheduled tasks into the file that actually
/// runs, the way CreateProcess and the Service Control Manager read them, and flags risky locations.
/// Pure string and file-existence logic; nothing is started or changed.
/// </summary>
public static class ExecutablePaths
{
    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string System32 = Environment.SystemDirectory;

    /// <summary>Executable of a full command line (service ImagePath): quoted path, or the shortest
    /// space-separated prefix that names an existing file. <paramref name="unquotedWithSpaces"/> is true for the
    /// classic "unquoted service path" weakness: an unquoted path whose folders contain spaces.</summary>
    public static string? FromCommandLine(string? commandLine, out bool unquotedWithSpaces)
    {
        unquotedWithSpaces = false;
        var text = Normalize(commandLine);
        if (text.Length == 0)
            return null;

        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            return Resolve(end > 1 ? text[1..end] : text.Trim('"'));
        }

        var tokens = text.Split(' ');
        for (var i = 1; i <= tokens.Length; i++)
        {
            var candidate = string.Join(' ', tokens, 0, i);
            if (Resolve(candidate) is { } found && File.Exists(found))
            {
                unquotedWithSpaces = candidate.Contains(' ') && Path.IsPathRooted(candidate);
                return found;
            }
        }
        // Not found on disk: report the first token so the user sees which file is missing.
        return Resolve(tokens[0]);
    }

    /// <summary>Executable of a path that is known to be the whole file name (task action Path, ServiceDll).</summary>
    public static string? FromPath(string? path)
    {
        var text = Normalize(path).Trim('"');
        return text.Length == 0 ? null : Resolve(text);
    }

    /// <summary>True for folders a standard user can write to: user profiles (incl. AppData), Temp and Public.</summary>
    public static bool IsInUserWritableFolder(string path)
    {
        var full = SafeFullPath(path);
        if (full is null)
            return false;
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var usersRoot = Path.GetDirectoryName(userProfile);
        string?[] roots =
        [
            usersRoot,
            Path.GetTempPath(),
            Path.Combine(WindowsDir, "Temp"),
        ];
        return roots.Any(root => !string.IsNullOrEmpty(root)
            && full.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string? value)
    {
        var text = Environment.ExpandEnvironmentVariables((value ?? "").Trim());
        if (text.StartsWith(@"\??\", StringComparison.Ordinal))
            text = text[4..];
        if (text.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            text = WindowsDir + text[11..];
        else if (text.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase) || text.StartsWith(@"SysWOW64\", StringComparison.OrdinalIgnoreCase))
            text = Path.Combine(WindowsDir, text);
        return text;
    }

    // A rooted path as is (plus ".exe" if that exists); a bare name from System32, Windows or PATH.
    private static string? Resolve(string path)
    {
        if (path.Length == 0 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return null;
        return Path.IsPathRooted(path) ? ResolveRooted(path) : ResolveOnPath(path);
    }

    private static string ResolveRooted(string path) =>
        !File.Exists(path) && !Path.HasExtension(path) && File.Exists(path + ".exe") ? path + ".exe" : path;

    private static string ResolveOnPath(string path)
    {
        var names = Path.HasExtension(path) ? [path] : new[] { path + ".exe", path };
        var folders = new[] { System32, WindowsDir }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        foreach (var folder in folders)
        {
            foreach (var name in names)
            {
                if (TryCombine(folder, name) is { } candidate && File.Exists(candidate))
                    return candidate;
            }
        }
        return path;
    }

    private static string? TryCombine(string folder, string name)
    {
        try
        {
            return Path.Combine(folder, name);
        }
        catch (ArgumentException)
        {
            // Malformed PATH entry: skip it.
            return null;
        }
    }

    private static string? SafeFullPath(string path)
    {
        try
        {
            return Path.IsPathRooted(path) ? Path.GetFullPath(path) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
