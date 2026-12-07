using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class ExportOverwriteTests
{
    private static TaskService Service(out string taskId, out string dir)
    {
        taskId = "ow1";
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-ow-" + Guid.NewGuid().ToString("N")[..8]));
        dir = store.TaskDirectory(taskId);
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
            Events = new List<EventRecord>
            {
                new() { EventId = "e1", StartPts = 0, EndPts = 90_000, SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080 },
            },
            Ocr = new Dictionary<string, OcrRecord>
            {
                ["e1"] = new() { EventId = "e1", Text = "文本", PageNumber = 1, Label = "#001", EngineName = "t" },
            },
        });

        return new TaskService(store);
    }

    [Fact]
    public void AnExistingFileIsNotReplacedByDefault()
    {
        // A save picker chooses where a file goes; it is not permission to destroy one.
        var service = Service(out var taskId, out var dir);
        var path = Path.Combine(dir, "out.srt");
        File.WriteAllText(path, "已有的字幕");

        var ex = Assert.Throws<InvalidOperationException>(
            () => service.ExportSrt(taskId, path, allowUnconfirmed: true));

        Assert.Contains("already exists", ex.Message);
        Assert.Equal("已有的字幕", File.ReadAllText(path));
    }

    [Fact]
    public void OverwriteIsHonouredWhenAsked()
    {
        var service = Service(out var taskId, out var dir);
        var path = Path.Combine(dir, "out.srt");
        File.WriteAllText(path, "旧内容");

        var outcome = service.ExportSrt(taskId, path, allowUnconfirmed: true, allowOverwrite: true);

        Assert.Equal(1, outcome.Cues);
        Assert.Contains("文本", File.ReadAllText(path));
    }

    [Fact]
    public void AnEmptyFileMayBeWrittenWithoutAsking()
    {
        // A zero-byte file holds nothing to lose, and refusing it would make the common case
        // of "the picker pre-created the file" fail for no reason.
        var service = Service(out var taskId, out var dir);
        var path = Path.Combine(dir, "fresh.srt");
        File.WriteAllText(path, string.Empty);

        var outcome = service.ExportSrt(taskId, path, allowUnconfirmed: true);

        Assert.Equal(1, outcome.Cues);
    }
}
