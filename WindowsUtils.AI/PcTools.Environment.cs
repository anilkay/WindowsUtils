using System.ComponentModel;

namespace WindowsUtils.AI;

public static partial class PcTools
{
    [Description("Gets the value of an environment variable. The user is asked to allow each call.")]
    public static string GetEnvironmentVariable(
        [Description("Variable name, e.g. PATH.")] string name) => Run(() =>
        Environment.GetEnvironmentVariable(name) switch
        {
            null => "(not set)",
            var value => value.Length <= 2000 ? value : value[..2000] + "\n...(truncated)",
        });

    [Description("Lists environment variables (NAME=value) for a target: User, Machine or Process. Read-only. "
        + "The user is asked to allow this call because the values can contain secrets.")]
    public static string ListEnvironmentVariables(
        [Description("Target: User, Machine or Process (default Process).")] string target = "Process",
        [Description("Maximum variables to return (1-500).")] int maxResults = 200) => Run(() =>
    {
        var parsed = target.Trim().ToLowerInvariant() switch
        {
            "user" => EnvironmentVariableTarget.User,
            "machine" or "system" => EnvironmentVariableTarget.Machine,
            _ => EnvironmentVariableTarget.Process,
        };
        maxResults = Math.Clamp(maxResults, 1, 500);

        var entries = Environment.GetEnvironmentVariables(parsed)
            .Cast<System.Collections.DictionaryEntry>()
            .Select(e => $"{e.Key}={e.Value}")
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (entries.Count == 0)
            return $"(no {parsed} environment variables)";

        var lines = entries.Take(maxResults)
            .Select(s => s.Length <= 2000 ? s : s[..2000] + "...(truncated)");
        var more = entries.Count > maxResults ? $"{Environment.NewLine}... {entries.Count - maxResults} more" : "";
        return Lines(lines) + more;
    });

}
