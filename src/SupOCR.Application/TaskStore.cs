using System.Text.Json;
using System.Text.Json.Serialization;

namespace SupOCR.Application;

/// <summary>
/// File-backed storage for task documents.
///
/// Writes go through a temp file and a replace, so a crash mid-write cannot leave a
/// half-written task behind. Access is serialised per task inside the process; the MCP
/// server and the GUI each own their store, and the atomic replace keeps them consistent
/// when they interleave.
/// </summary>
public sealed class TaskStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _root;
    private readonly Dictionary<string, object> _locks = new(StringComparer.OrdinalIgnoreCase);

    public TaskStore(string root)
    {
        _root = root;
        Directory.CreateDirectory(root);
    }

    public string Root => _root;

    public string TaskDirectory(string taskId) => Path.Combine(_root, taskId);

    private object LockFor(string taskId)
    {
        lock (_locks)
        {
            if (!_locks.TryGetValue(taskId, out var gate))
            {
                gate = new object();
                _locks[taskId] = gate;
            }
            return gate;
        }
    }

    public TaskDocument? Load(string taskId)
    {
        var file = Path.Combine(TaskDirectory(taskId), "task.json");
        if (!File.Exists(file)) return null;

        // FileShare.Delete matters: without it a reader blocks the atomic replace below,
        // and the writer fails with a sharing violation while nothing is actually wrong.
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var json = reader.ReadToEnd();
        return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<TaskDocument>(json, Options);
    }

    public bool Exists(string taskId) => File.Exists(Path.Combine(TaskDirectory(taskId), "task.json"));

    public void Save(TaskDocument document)
    {
        lock (LockFor(document.TaskId))
        {
            var dir = TaskDirectory(document.TaskId);
            Directory.CreateDirectory(dir);

            var file = Path.Combine(dir, "task.json");
            var tmp = file + ".tmp";

            File.WriteAllText(tmp, JsonSerializer.Serialize(document, Options));
            ReplaceWithRetry(tmp, file);
        }
    }

    /// <summary>
    /// Replaces a file, retrying a transient sharing or IO failure.
    ///
    /// A replace can fail for reasons that have nothing to do with the data: a virus scanner
    /// reading the new file, the search indexer touching the old one, or a reader that opened
    /// without delete sharing. Failing an OCR run over any of those would be a false alarm,
    /// so the retry is bounded and the last exception is what surfaces.
    /// </summary>
    private static void ReplaceWithRetry(string source, string destination)
    {
        const int attempts = 6;

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < attempts)
            {
                Thread.Sleep(20 * attempt);
            }
            catch (UnauthorizedAccessException) when (attempt < attempts)
            {
                Thread.Sleep(20 * attempt);
            }
        }
    }

    /// <summary>
    /// Read-modify-write under a per-task lock. Every mutation goes through this so two
    /// writers cannot both read the same snapshot and overwrite each other.
    /// </summary>
    public T Update<T>(string taskId, Func<TaskDocument, T> mutate)
    {
        lock (LockFor(taskId))
        {
            var doc = Load(taskId) ?? throw new InvalidOperationException($"task not found: {taskId}");
            var result = mutate(doc);
            Save(doc);
            return result;
        }
    }

    public IReadOnlyList<string> ListTaskIds()
    {
        if (!Directory.Exists(_root)) return Array.Empty<string>();
        return Directory.GetDirectories(_root)
            .Where(d => File.Exists(Path.Combine(d, "task.json")))
            .Select(d => Path.GetFileName(d)!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
    }

    public void Delete(string taskId)
    {
        var dir = TaskDirectory(taskId);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }
}
