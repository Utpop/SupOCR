namespace SupOCR.Pgs.Tests;

/// <summary>
/// Scratch directory for tests that touch disk.
///
/// The system temp folder is denied to this process on the current host, so tests keep
/// their working files under the repository instead. It is created once per run.
/// </summary>
public static class TestPaths
{
    public static string Root { get; } = Create();

    private static string Create()
    {
        var dir = Path.Combine(Directory.GetCurrentDirectory(), ".test-tmp");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
