using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// Two <see cref="TaskStore"/> instances stand in for two processes: each has its own object
/// graph and its own per-task monitor, so only the file lock can serialise them.
/// </summary>
public class ConcurrentWriteTests
{
    private static TaskStore Build(out string taskId)
    {
        taskId = "cw1";
        var root = Path.Combine(TestPaths.Root, "supocr-cw-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new TaskStore(root);
        var dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(dir);

        store.Save(new TaskDocument
        {
            TaskId = taskId,
            SourcePath = Path.Combine(dir, "s.sup"),
            WorkDirectory = dir,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = "test",
            Events = Enumerable.Range(1, 20).Select(i => new EventRecord
            {
                EventId = "e" + i, StartPts = i * 90_000, EndPts = (i + 1) * 90_000,
                SourceOrder = i, VideoWidth = 1920, VideoHeight = 1080,
            }).ToList(),
        });

        return store;
    }

    [Fact]
    public void TwoStoresUpdatingAtOnceKeepEveryWrite()
    {
        // Before the cross-process lock, the two writers loaded the same snapshot and the
        // second publish erased the first: half the rows disappeared with no error.
        var shared = Build(out var taskId);
        var root = shared.Root;

        var errors = new List<Exception>();
        var gate = new Barrier(2);

        void Writer(int parity)
        {
            try
            {
                var store = new TaskStore(root);
                gate.SignalAndWait();

                for (int i = 1 + parity; i <= 20; i += 2)
                {
                    string id = "e" + i;
                    store.Update(taskId, doc =>
                    {
                        doc.Ocr[id] = new OcrRecord
                        {
                            EventId = id,
                            Text = "text" + i,
                            PageNumber = 1,
                            Label = "#001",
                            EngineName = "racer",
                        };
                        return true;
                    });
                }
            }
            catch (Exception ex)
            {
                lock (errors) errors.Add(ex);
            }
        }

        var a = new Thread(() => Writer(0));
        var b = new Thread(() => Writer(1));
        a.Start();
        b.Start();
        a.Join();
        b.Join();

        Assert.Empty(errors);

        var doc = shared.Load(taskId)!;
        Assert.Equal(20, doc.Ocr.Count);
    }

    /// <summary>A page with a unique number, so an update has something to add.</summary>
    private static PageRecord LockProbePage(int number) => new()
    {
        PageNumber = number,
        ImagePath = $"pages/page_{number}.png",
        ImageHash = "h" + number,
        Width = 1920,
        Height = 1280,
        Slots = new List<PageSlot>(),
    };

    [Fact]
    public void AnUpdateDoesNotLeaveTempFilesBehind()
    {
        var store = Build(out var taskId);
        store.Update(taskId, doc => { doc.Pages.Add(LockProbePage(1)); return true; });

        var leftovers = Directory.GetFiles(store.TaskDirectory(taskId), "*.tmp");
        Assert.Empty(leftovers);
    }

    [Fact]
    public void AnUpdateThatThrowsStillReleasesTheLock()
    {
        // A stuck lock file would make the task permanently unwritable.
        var store = Build(out var taskId);

        Assert.Throws<InvalidOperationException>(() =>
            store.Update<bool>(taskId, _ => throw new InvalidOperationException("boom")));

        // The same store must still be able to write, and so must a second one.
        store.Update(taskId, doc => { doc.Pages.Add(LockProbePage(2)); return true; });
        new TaskStore(store.Root).Update(taskId, doc => { doc.Pages.Add(LockProbePage(3)); return true; });

        Assert.Equal(2, store.Load(taskId)!.Pages.Count);
    }
}
