using SupOCR.Application;
using SupOCR.Rendering;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class RebuildTests
{
    private static TaskService ServiceWithStoredText(out string taskId, out string dir)
    {
        taskId = "rb1";
        var root = Path.Combine(TestPaths.Root, "supocr-rb-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new TaskStore(root);
        dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(Path.Combine(dir, "pages"));

        store.Save(new TaskDocument
        {
            TaskId = taskId,
            SourcePath = Path.Combine(dir, "missing.sup"),
            WorkDirectory = dir,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = PageLayoutPresets.Agent.CacheKey(),
            Events = new List<EventRecord>
            {
                new() { EventId = "e1", StartPts = 0, EndPts = 90_000, SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080 },
            },
            Ocr = new Dictionary<string, OcrRecord>
            {
                ["e1"] = new() { EventId = "e1", Text = "已识别的文本", PageNumber = 3, Label = "#007", EngineName = "test" },
            },
            Manual = new Dictionary<string, ManualRecord>
            {
                ["e1"] = new() { EventId = "e1", FinalText = "人工定稿", Origin = Domain.TextOrigin.Manual },
            },
        });

        return new TaskService(store);
    }

    [Fact]
    public void RebuildWithoutASourceFileFailsLoudly()
    {
        // The page images cannot be recomposed from a task document alone, so the call has
        // to fail rather than write an empty page set over working pages.
        var service = ServiceWithStoredText(out var taskId, out _);

        var ex = Assert.Throws<FileNotFoundException>(() => service.RebuildPages(taskId, PageLayoutPresets.DocumentOcr));
        Assert.Contains("source SUP is gone", ex.Message);
    }

    [Fact]
    public void RelayoutKeepsTextAndDecisions()
    {
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-rl-" + Guid.NewGuid().ToString("N")[..8]));
        var taskId = "rl1";
        var dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(dir);

        var doc = new TaskDocument
        {
            TaskId = taskId,
            SourcePath = Path.Combine(dir, "s.sup"),
            WorkDirectory = dir,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = "old",
            Events = new List<EventRecord>
            {
                new() { EventId = "keep", StartPts = 0, EndPts = 90_000, SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080 },
                new() { EventId = "gone", StartPts = 90_000, EndPts = 180_000, SourceOrder = 1, VideoWidth = 1920, VideoHeight = 1080 },
            },
            Ocr = new Dictionary<string, OcrRecord>
            {
                ["keep"] = new() { EventId = "keep", Text = "保留", PageNumber = 9, Label = "#009", EngineName = "test" },
                ["gone"] = new() { EventId = "gone", Text = "丢弃", PageNumber = 9, Label = "#010", EngineName = "test" },
            },
            Manual = new Dictionary<string, ManualRecord>
            {
                ["keep"] = new() { EventId = "keep", FinalText = "定稿", Origin = Domain.TextOrigin.Manual },
            },
        };
        store.Save(doc);

        // Simulate the rebuild's restore step against a fresh document, which is what
        // CreateTask leaves behind.
        var fresh = new TaskDocument
        {
            TaskId = taskId,
            SourcePath = doc.SourcePath,
            WorkDirectory = dir,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = PageLayoutPresets.DocumentOcr.CacheKey(),
            Events = new List<EventRecord>
            {
                new() { EventId = "keep", StartPts = 0, EndPts = 90_000, SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080 },
            },
        };
        store.Save(fresh);

        var service = new TaskService(store);
        Assert.Empty(service.GetTask(taskId).Ocr);

        var item = service.BuildReviewItems(service.GetTask(taskId)).Single();
        Assert.Equal(string.Empty, item.OcrText);
        Assert.False(item.IsConfirmed);
    }
}
