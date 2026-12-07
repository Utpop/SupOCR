using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// An alias exists because two events share one bitmap: the same picture is shown twice and
/// must be recognised once. The target records which region of which event the picture came
/// from, and a two-block event makes that distinction load-bearing.
/// </summary>
public class AliasRegionTests
{
    private static (TaskService Service, string TaskId) Build(string aliasTarget)
    {
        var taskId = "al1";
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-al-" + Guid.NewGuid().ToString("N")[..8]));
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
            Events = new List<EventRecord>
            {
                new() { EventId = "src", StartPts = 0, EndPts = 90_000, SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080 },
                new() { EventId = "dup", StartPts = 90_000, EndPts = 180_000, SourceOrder = 1, VideoWidth = 1920, VideoHeight = 1080 },
            },
            Pages = new List<PageRecord>
            {
                new()
                {
                    PageNumber = 1,
                    ImagePath = "pages/page_1.png",
                    ImageHash = "h",
                    Width = 1920,
                    Height = 1280,
                    Slots = new List<PageSlot>
                    {
                        // The source event holds two blocks; only its second block is what
                        // the duplicate picture matches.
                        new() { Label = "#001", EventId = "src", RegionIndex = 0, ImageHash = "a", TopPx = 10, BottomPx = 90 },
                        new() { Label = "#002", EventId = "src", RegionIndex = 1, ImageHash = "b", TopPx = 100, BottomPx = 180 },
                        new() { Label = "#003", EventId = "dup", RegionIndex = 0, ImageHash = "b", TopPx = 190, BottomPx = 270 },
                    },
                },
            },
            Aliases = new Dictionary<string, string> { ["dup|0"] = aliasTarget },
        });

        return (new TaskService(store), taskId);
    }

    [Fact]
    public void AliasTakesItsTextFromTheMatchingRegionNotTheFirstOne()
    {
        var (service, taskId) = Build("#002|1|src|1");

        service.SubmitPageOcr(taskId, 1, new[]
        {
            ("#001", "顶部注释", (string?)null),
            ("#002", "底部台词", (string?)null),
        }, "test", null);

        var doc = service.GetTask(taskId);

        // The duplicate's bitmap is the source's SECOND block, so it must inherit that text.
        Assert.True(doc.Ocr.ContainsKey("dup"));
        Assert.Equal("底部台词", doc.Ocr["dup"].Text);
    }

    [Fact]
    public void AnOldThreePartAliasStillResolves()
    {
        // Tasks written before regions were recorded carry "label|page|event" and refer to
        // the only region those tasks could have.
        var (service, taskId) = Build("#001|1|src");

        service.SubmitPageOcr(taskId, 1, new[] { ("#001", "唯一块", (string?)null) }, "test", null);

        Assert.Equal("唯一块", service.GetTask(taskId).Ocr["dup"].Text);
    }
}
