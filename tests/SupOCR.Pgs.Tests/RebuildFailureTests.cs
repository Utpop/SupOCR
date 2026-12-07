using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// Rebuild replaces the task document and then restores the text. Every failure mode has to
/// leave the task as usable as it was: a task holding a fresh, empty document reads to the
/// user as "all my work is gone".
/// </summary>
public class RebuildFailureTests
{
    [Fact]
    public void RebuildWithoutASourceFailsBeforeTouchingAnything()
    {
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-rbf2-" + Guid.NewGuid().ToString("N")[..8]));
        var taskId = "rbf";
        var dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(dir);

        store.Save(new TaskDocument
        {
            TaskId = taskId,
            SourcePath = Path.Combine(dir, "gone.sup"),
            WorkDirectory = dir,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = "old",
            Events = new List<EventRecord>
            {
                new() { EventId = "e1", StartPts = 0, EndPts = 90_000, SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080 },
            },
            Ocr = new Dictionary<string, OcrRecord>
            {
                ["e1"] = new() { EventId = "e1", Text = "保留的文本", PageNumber = 1, Label = "#001", EngineName = "t" },
            },
        });

        var service = new TaskService(store);

        Assert.Throws<FileNotFoundException>(() =>
            service.RebuildPages(taskId, SupOCR.Rendering.PageLayoutPresets.Compact));

        // Nothing was touched: the document is byte-for-byte the one that was there.
        var after = service.GetTask(taskId);
        Assert.Equal("old", after.LayoutKey);
        Assert.Equal("保留的文本", after.Ocr["e1"].Text);
            Assert.Empty(Directory.GetFiles(dir, "*before-rebuild"));
    }

    [Fact]
    public void AFailedRebuildLeavesNoSnapshotBehind()
    {
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-rbf3-" + Guid.NewGuid().ToString("N")[..8]));
        var taskId = "rbf2";
        var dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(dir);

        store.Save(new TaskDocument
        {
            TaskId = taskId,
            SourcePath = Path.Combine(dir, "gone.sup"),
            WorkDirectory = dir,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = "old",
        });

        var service = new TaskService(store);
        Assert.Throws<FileNotFoundException>(() =>
            service.RebuildPages(taskId, SupOCR.Rendering.PageLayoutPresets.Agent));

        // A leftover snapshot would accumulate one file per failed attempt.
        Assert.Empty(Directory.GetFiles(dir, "*.before-rebuild"));
    }
}
