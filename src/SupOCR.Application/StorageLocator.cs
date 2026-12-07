namespace SupOCR.Application;

/// <summary>
/// Decides where task data lives.
///
/// The default is a `data` folder beside the executable, which keeps the tool portable
/// and avoids depending on a machine-specific profile path. `SUPOCR_DATA` overrides it
/// and `--storage` overrides that. Each candidate is probed by actually writing a file,
/// because a directory can exist and still be denied by policy.
/// </summary>
public static class StorageLocator
{
    public const string EnvironmentVariable = "SUPOCR_DATA";

    public static string Resolve(string? explicitRoot = null)
    {
        foreach (var candidate in Candidates(explicitRoot))
        {
            if (TryPrepare(candidate, out var path)) return path;
        }

        // Nothing writable: fail loudly rather than silently dropping results somewhere
        // the user will never look.
        throw new InvalidOperationException(
            "no writable data directory; set " + EnvironmentVariable + " to a writable path");
    }

    private static IEnumerable<string> Candidates(string? explicitRoot)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot)) yield return explicitRoot;

        var fromEnv = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv)) yield return fromEnv;

        // Working directory first: under `dotnet run` BaseDirectory points into bin, which
        // makes the data land somewhere the user never looks.
        yield return Path.Combine(Directory.GetCurrentDirectory(), "data");
        yield return Path.Combine(AppContext.BaseDirectory, "data");
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SupOCR", "data");
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "SupOCR", "data");
        yield return Path.Combine(Path.GetTempPath(), "SupOCR-data");
    }

    private static bool TryPrepare(string root, out string resolved)
    {
        resolved = string.Empty;
        try
        {
            var full = Path.GetFullPath(root);
            Directory.CreateDirectory(full);

            var probe = Path.Combine(full, ".write-probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);

            resolved = full;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Resolves the tasks folder under a data root, creating it.</summary>
    public static string ResolveTasks(string? explicitRoot = null)
    {
        var root = Resolve(explicitRoot);
        var tasks = Path.Combine(root, "tasks");
        Directory.CreateDirectory(tasks);
        return tasks;
    }
}
