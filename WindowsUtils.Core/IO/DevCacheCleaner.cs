using FluentResults;

namespace WindowsUtils.Core.IO;

/// <summary>
/// Developer package manager caches (NuGet, npm, pnpm, Yarn, pip, uv, Poetry, Cargo, Go, Maven, Gradle,
/// Composer, Pub) in their default folders, or the folder their documented environment variable names.
/// An environment override is only used when its folder name looks like that cache (like
/// <see cref="TempCleaner"/> does for %TEMP%), so NUGET_PACKAGES=C:\Users or COMPOSER_CACHE_DIR=%APPDATA%
/// falls back to the default folder instead of exposing that folder. Read-only until <see cref="Clean"/>:
/// only known cache folders that exist right now are accepted, and deletion goes through
/// <see cref="SafeCleanup"/> (checked inside the root, by handle, reparse points never followed). Every
/// file in a cache folder is disposable, so there is no age cutoff; files in use are skipped, and
/// read-only cache files (Go's module cache) have the attribute cleared through the handle first.
/// Subfolders that hold installed tools or environments (Poetry virtualenvs, Pub's global_packages and
/// bin) are never part of a location.
/// </summary>
public static class DevCacheCleaner
{
    /// <summary>The package cache folders that exist on this PC, each with what it holds.</summary>
    public static IReadOnlyList<CleanupLocation> GetLocations()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var cargoHome = EnvCache("CARGO_HOME", "cargo") ?? Path.Combine(profile, ".cargo");
        var gradleHome = EnvCache("GRADLE_USER_HOME", "gradle") ?? Path.Combine(profile, ".gradle");
        var goPath = EnvCache("GOPATH", "go", "gopath", "golang") ?? Path.Combine(profile, "go");
        var pnpmStore = EnvCache("npm_config_store_dir", "pnpm", "store", "cache")
            ?? (EnvCache("PNPM_HOME", "pnpm") is { } pnpmHome ? Path.Combine(pnpmHome, "store") : Path.Combine(local, "pnpm", "store"));
        var poetryCache = EnvCache("POETRY_CACHE_DIR", "poetry", "cache") ?? Path.Combine(local, "pypoetry", "Cache");
        var pubCache = EnvCache("PUB_CACHE", "pub", "cache") ?? Path.Combine(local, "Pub", "Cache");

        var candidates = new List<CleanupLocation>
        {
            new("NuGet", "Global packages and HTTP cache (dotnet restore downloads them again).",
                Roots(EnvCache("NUGET_PACKAGES", "nuget", "packages", "cache") ?? Path.Combine(profile, ".nuget", "packages"),
                      EnvCache("NUGET_HTTP_CACHE_PATH", "nuget", "cache") ?? Path.Combine(local, "NuGet", "v3-cache"),
                      EnvCache("NUGET_PLUGINS_CACHE_PATH", "nuget", "cache") ?? Path.Combine(local, "NuGet", "plugins-cache"))),
            new("npm", "npm package cache (installed again on the next npm install).",
                Roots(EnvCache("npm_config_cache", "npm", "cache"), Path.Combine(local, "npm-cache"), Path.Combine(roaming, "npm-cache"))),
            new("pnpm", "pnpm content-addressable store (packages are downloaded again when needed).",
                Roots(pnpmStore, Path.Combine(local, "pnpm-store"), Path.Combine(profile, ".pnpm-store"))),
            new("Yarn", "Yarn package cache (installed again on the next yarn install).",
                Roots(Path.Combine(local, "Yarn", "Cache"), Path.Combine(local, "Yarn", "Berry", "cache"))),
            new("pip", "pip wheel and HTTP cache (downloaded again when needed).",
                Roots(EnvCache("PIP_CACHE_DIR", "pip", "cache") ?? Path.Combine(local, "pip", "Cache"))),
            new("uv", "uv package cache (downloaded again when needed).",
                Roots(EnvCache("UV_CACHE_DIR", "uv", "cache") ?? Path.Combine(local, "uv", "cache"))),
            new("Poetry", "Poetry artifact cache (virtualenvs are left alone).",
                Roots(Path.Combine(poetryCache, "artifacts"), Path.Combine(poetryCache, "cache"))),
            new("Cargo", "Cargo registry and git caches (fetched again on the next build).",
                Roots(Path.Combine(cargoHome, "registry"), Path.Combine(cargoHome, "git"))),
            new("Go", "Go module download cache and build cache (downloaded and rebuilt again).",
                Roots(EnvCache("GOMODCACHE", "mod", "gomodcache", "go", "cache") ?? Path.Combine(goPath, "pkg", "mod"),
                      EnvCache("GOCACHE", "go-build", "build", "gocache", "go", "cache") ?? Path.Combine(local, "go-build"))),
            new("Maven", "Local Maven repository (~/.m2/repository); artifacts are downloaded again.",
                Roots(Path.Combine(profile, ".m2", "repository"))),
            new("Gradle", "Gradle caches and wrapper distributions (downloaded again when needed).",
                Roots(Path.Combine(gradleHome, "caches"), Path.Combine(gradleHome, "wrapper", "dists"))),
            new("Composer", "Composer package cache (downloaded again when needed).",
                Roots(EnvCache("COMPOSER_CACHE_DIR", "composer", "cache") ?? Path.Combine(local, "Composer"))),
            new("Pub", "Hosted and git packages (pub get downloads them again; activated tools are kept).",
                Roots(Path.Combine(pubCache, "hosted"), Path.Combine(pubCache, "git"),
                      Path.Combine(roaming, "Pub", "Cache", "hosted"), Path.Combine(roaming, "Pub", "Cache", "git"))),
        };

        return candidates
            .Select(c => c with { Roots = c.Roots.Where(SafeCleanup.IsSafeRoot).Distinct(StringComparer.OrdinalIgnoreCase).ToList() })
            .Where(c => c.Roots.Count > 0)
            .ToList();
    }

    /// <summary>Measures a cache location without changing anything.</summary>
    public static CleanupSize Measure(CleanupLocation location, CancellationToken cancellationToken = default) =>
        SafeCleanup.Measure(location, cutoffUtc: null, cancellationToken);

    /// <summary>
    /// Permanently deletes the files in a current cache location, then removes subfolders left empty.
    /// Files that cannot be deleted (in use, access denied) are counted as skipped. Fails when none of
    /// the location's folders is a current developer cache folder (then nothing is touched).
    /// </summary>
    public static Result<CleanupResult> Clean(CleanupLocation location, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            return Result.Fail("Dev cache cleaning is only available on Windows.");
        return SafeCleanup.Clean(location, GetLocations, cutoffUtc: null, clearReadOnly: true, cancellationToken);
    }

    // An environment override is used only when its own folder name looks like that cache, like
    // TempCleaner.IsTempFolder does for %TEMP%. NUGET_PACKAGES=C:\Users, COMPOSER_CACHE_DIR=%APPDATA% or
    // UV_CACHE_DIR=D:\Photos are ignored (the default folder is used instead of exposing them).
    private static string? EnvCache(string name, params string[] cacheWords)
    {
        if (Environment.GetEnvironmentVariable(name) is not { Length: > 0 } value)
            return null;
        var path = value.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path))
            return null;
        try
        {
            var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
            var words = leaf.Split(['-', '_', '.', ' '], StringSplitOptions.RemoveEmptyEntries);
            return words.Any(word => cacheWords.Contains(word, StringComparer.OrdinalIgnoreCase)) ? path : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static IReadOnlyList<string> Roots(params string?[] roots) =>
        roots.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!).ToList();
}
