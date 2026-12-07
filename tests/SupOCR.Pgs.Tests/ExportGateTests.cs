using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class ExportGateTests
{
    private static TaskStore TempStore()
    {
        var root = Path.Combine(TestPaths.Root, "supocr-gate-" + Guid.NewGuid().ToString("N")[..8]);
        return new TaskStore(root);
    }

    private static TaskService ServiceWithTwoRows(out string taskId, out string dir)
    {
        taskId = "g1";
        var store = TempStore();
        dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(dir);

        store.Save(new TaskDocument
        {
            TaskId = taskId,
            SourcePath = Path.Combine(dir, "sample.sup"),
            WorkDirectory = dir,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = "test",
            Events = new List<EventRecord>
            {
                new() { EventId = "e1", StartPts = 0, EndPts = 90_000, SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080 },
                new() { EventId = "e2", StartPts = 90_000, EndPts = 180_000, SourceOrder = 1, VideoWidth = 1920, VideoHeight = 1080 },
            },
            Ocr = new Dictionary<string, OcrRecord>
            {
                ["e1"] = new() { EventId = "e1", Text = "第一条", PageNumber = 1, Label = "#001", EngineName = "test" },
                ["e2"] = new() { EventId = "e2", Text = "第二条", PageNumber = 1, Label = "#002", EngineName = "test" },
            },
        });

        return new TaskService(store);
    }

    [Fact]
    public void StrictExportRefusesRowsWithoutAHumanDecision()
    {
        var service = ServiceWithTwoRows(out var taskId, out var dir);
        var path = Path.Combine(dir, "strict.srt");

        var ex = Assert.Throws<InvalidOperationException>(
            () => service.ExportSrt(taskId, path, allowUnconfirmed: false));

        Assert.Contains("no human decision", ex.Message);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void StrictExportSucceedsAfterConfirmingEveryRow()
    {
        var service = ServiceWithTwoRows(out var taskId, out var dir);
        service.ApplyReviewDecision(taskId, "e1", new ReviewDecision(ReviewDecisionKind.Accept));
        service.ApplyReviewDecision(taskId, "e2", new ReviewDecision(ReviewDecisionKind.Accept));

        var path = Path.Combine(dir, "strict.srt");
        var outcome = service.ExportSrt(taskId, path, allowUnconfirmed: false);

        Assert.Equal(2, outcome.Cues);
        Assert.Equal(0, outcome.Unconfirmed);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void PermissiveExportStillWritesUnreviewedText()
    {
        var service = ServiceWithTwoRows(out var taskId, out var dir);
        var path = Path.Combine(dir, "loose.srt");

        var outcome = service.ExportSrt(taskId, path, allowUnconfirmed: true);

        Assert.Equal(2, outcome.Cues);
        Assert.Equal(2, outcome.Unconfirmed);
        Assert.Contains("第一条", File.ReadAllText(path));
    }

    [Fact]
    public void DeleteRemovesTheTaskTree()
    {
        var service = ServiceWithTwoRows(out var taskId, out var dir);
        Directory.CreateDirectory(Path.Combine(dir, "pages"));
        File.WriteAllText(Path.Combine(dir, "pages", "page_00001.png"), "x");

        service.DeleteTask(taskId);

        Assert.False(Directory.Exists(dir));
        Assert.Throws<InvalidOperationException>(() => service.DeleteTask(taskId));
    }
}
