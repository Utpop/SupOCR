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
        => TryLoad(taskId, out _);

    /// <summary>
    /// Loads a task, reporting why it failed instead of throwing.
    ///
    /// A single unreadable document used to abort the whole task list, so one damaged file
    /// hid every healthy task and the tool looked broken. Corruption is a property of one
    /// directory, and it is reported as such.
    /// </summary>
    public TaskDocument? TryLoad(string taskId, out string? error)
    {
        error = null;
        var file = Path.Combine(TaskDirectory(taskId), "task.json");
        if (!File.Exists(file))
        {
            error = "document missing";
            return null;
        }

        try
        {
            // FileShare.Delete matters: without it a reader blocks the atomic replace below,
            // and the writer fails with a sharing violation while nothing is actually wrong.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var json = reader.ReadToEnd();

            if (string.IsNullOrWhiteSpace(json))
            {
                error = "document is empty";
                return null;
            }

            var document = JsonSerializer.Deserialize<TaskDocument>(json, Options);
            if (document is null)
            {
                error = "document parsed to nothing";
                return null;
            }

            return document;
        }
        catch (JsonException ex)
        {
            error = "document is not valid JSON: " + ex.Message;
            return null;
        }
        catch (IOException ex)
        {
            error = "document could not be read: " + ex.Message;
            return null;
        }
    }

    public bool Exists(string taskId) => File.Exists(Path.Combine(TaskDirectory(taskId), "task.json"));

    public void Save(TaskDocument document)
    {
        lock (LockFor(document.TaskId))
        {
            var dir = TaskDirectory(document.TaskId);
            Directory.CreateDirectory(dir);

            var file = Path.Combine(dir, "task.json");

            // Unique per write. A fixed "task.json.tmp" made two processes collide: the
            // second overwrote the first's temp file, and the first's replace then either
            // failed or published the other process's document, silently dropping an update.
            var tmp = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";

            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(document, Options));
                ReplaceWithRetry(tmp, file);
            }
            finally
            {
                // A failed replace leaves the temp file behind; nothing reads it, but an
                // accumulating pile in the task directory is a bad look and confuses greps.
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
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
    /// Read-modify-write under a lock that spans processes.
    ///
    /// The in-process monitor alone is not enough: the MCP server and the desktop app both
    /// open this store, and each holds its own object graph. Two processes then load the same
    /// snapshot, each applies its own change, and the second write wins — losing the first
    /// outright. Measured before the file lock: half of the rows submitted by two processes
    /// at once disappeared with no error on either side.
    ///
    /// A lock file beside the task document is used because it needs no extra dependency and
    /// its lifetime is obvious: it is held only for the duration of one update.
    /// </summary>
    public T Update<T>(string taskId, Func<TaskDocument, T> mutate)
    {
        lock (LockFor(taskId))
        {
            using var fileLock = AcquireProcessLock(taskId);

            var doc = Load(taskId) ?? throw new InvalidOperationException($"task not found: {taskId}");
            var result = mutate(doc);
            Save(doc);
            return result;
        }
    }

    /// <summary>
    /// Takes an exclusive handle on the task's lock file, waiting for a competing process.
    ///
    /// Retries rather than blocking forever: a crashed writer whose handle the OS has already
    /// released is the normal case, and a stale lock must not wedge the tool.
    /// </summary>
    private IDisposable AcquireProcessLock(string taskId)
    {
        var dir = TaskDirectory(taskId);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, ".update.lock");

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.None);
            }
            catch (IOException) when (attempt < 600)
            {
                // Another process is mid-update. 600 attempts of 10 ms bounds the wait at
                // roughly six seconds, far more than one update needs.
                Thread.Sleep(10);
            }
            catch (UnauthorizedAccessException) when (attempt < 600)
            {
                Thread.Sleep(10);
            }
        }
    }

    /// <summary>
    /// Task ids that can be opened: directories holding a document.
    /// </summary>
    public IReadOnlyList<string> ListTaskIds()
    {
        if (!Directory.Exists(_root)) return Array.Empty<string>();
        return Directory.GetDirectories(_root)
            .Where(d => File.Exists(Path.Combine(d, "task.json")))
            .Select(d => Path.GetFileName(d)!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Every directory under the root, whether or not it holds a document.
    ///
    /// A directory left behind by a crash has no document, so <see cref="ListTaskIds"/> does
    /// not mention it and nothing would ever offer to clean it up.
    /// </summary>
    public IReadOnlyList<string> ListAllTaskDirectories()
    {
        if (!Directory.Exists(_root)) return Array.Empty<string>();
        return Directory.GetDirectories(_root)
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
