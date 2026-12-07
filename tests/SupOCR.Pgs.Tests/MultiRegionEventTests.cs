using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// One subtitle event can hold two visual blocks: a top note and a dialogue line. They are
/// separate PGS objects, so they are split into separate regions and read separately. Every
/// layer between the page and the SRT therefore has to carry a region index, and every layer
/// that forgot turned the subtitle into one line instead of two.
/// </summary>
public class MultiRegionEventTests
{
    private const string EventId = "e1";

    private static TaskService Service(out string taskId, out string dir)
    {
        taskId = "mr1";
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-mr-" + Guid.NewGuid().ToString("N")[..8]));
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
                new()
                {
                    EventId = EventId, StartPts = 0, EndPts = 90_000,
                    SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080,
                },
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
                        new() { Label = "#001", EventId = EventId, RegionIndex = 0, ImageHash = "a", TopPx = 10, BottomPx = 90 },
                        new() { Label = "#002", EventId = EventId, RegionIndex = 1, ImageHash = "b", TopPx = 100, BottomPx = 180 },
                    },
                },
            },
        });

        return new TaskService(store);
    }

    [Fact]
    public void BothRegionsSurviveSubmission()
    {
        // Keying by event id alone made the second block overwrite the first, which deleted
        // a line of the subtitle without any error anywhere.
        var service = Service(out var taskId, out _);

        var outcome = service.SubmitPageOcr(taskId, 1, new[]
        {
            ("#001", "顶部注释", (string?)null),
            ("#002", "底部台词", (string?)null),
        }, "test", null);

        Assert.Equal(2, outcome.Accepted);

        var doc = service.GetTask(taskId);
        Assert.Equal(2, doc.Ocr.Count);
        Assert.Contains(doc.Ocr.Values, o => o.Text == "顶部注释" && o.RegionIndex == 0);
        Assert.Contains(doc.Ocr.Values, o => o.Text == "底部台词" && o.RegionIndex == 1);
    }

    [Fact]
    public void ReviewShowsOneRowPerRegion()
    {
        var service = Service(out var taskId, out _);
        service.SubmitPageOcr(taskId, 1, new[]
        {
            ("#001", "顶部", (string?)null),
            ("#002", "底部", (string?)null),
        }, "test", null);

        var items = service.BuildReviewItems(service.GetTask(taskId));

        Assert.Equal(2, items.Count);
        Assert.Equal(new[] { 0, 1 }, items.Select(i => i.RegionIndex).ToArray());
        Assert.Equal("顶部", items[0].OcrText);
        Assert.Equal("底部", items[1].OcrText);
        Assert.NotEqual(items[0].Key, items[1].Key);
    }

    [Fact]
    public void ExportJoinsTheRegionsIntoOneCue()
    {
        // An event is one subtitle on screen; that OCR had to see it in two pieces is not
        // something the viewer should see as two cues at the same timestamp.
        var service = Service(out var taskId, out var dir);
        service.SubmitPageOcr(taskId, 1, new[]
        {
            ("#001", "顶部注释", (string?)null),
            ("#002", "底部台词", (string?)null),
        }, "test", null);

        var path = Path.Combine(dir, "out.srt");
        var outcome = service.ExportSrt(taskId, path, allowUnconfirmed: true);

        Assert.Equal(1, outcome.Cues);

        var text = File.ReadAllText(path);
        Assert.Contains("顶部注释", text);
        Assert.Contains("底部台词", text);
    }

    [Fact]
    public void PreviewUsesTheSameGroupingAsExport()
    {
        // The preview is what a reviewer checks before writing the file. It grouped rows per
        // region and the export grouped them per event, so the preview showed a cue twice.
        var service = Service(out var taskId, out _);
        service.SubmitPageOcr(taskId, 1, new[]
        {
            ("#001", "顶部", (string?)null),
            ("#002", "底部", (string?)null),
        }, "test", null);

        var preview = service.PreviewSrt(taskId);
        int cues = preview.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Length;

        Assert.Equal(1, cues);
        Assert.Contains("顶部", preview);
        Assert.Contains("底部", preview);
    }

    [Fact]
    public void ConfirmingOneRegionDoesNotConfirmTheOther()
    {
        var service = Service(out var taskId, out _);
        service.SubmitPageOcr(taskId, 1, new[]
        {
            ("#001", "顶部", (string?)null),
            ("#002", "底部", (string?)null),
        }, "test", null);

        service.ApplyReviewDecision(taskId, EventId, 0, new ReviewDecision(ReviewDecisionKind.Edit, "顶部改"));

        var items = service.BuildReviewItems(service.GetTask(taskId));
        Assert.True(items.Single(i => i.RegionIndex == 0).IsConfirmed);
        Assert.False(items.Single(i => i.RegionIndex == 1).IsConfirmed);
    }

    [Fact]
    public void CoverageCountsSlotsNotEvents()
    {
        // One two-region event occupies two slots; counting it once made a half-read page
        // look complete.
        var service = Service(out var taskId, out _);
        service.SubmitPageOcr(taskId, 1, new[] { ("#001", "只有顶部", (string?)null) }, "test", null);

        var low = service.FindLowCoveragePages(taskId, threshold: 0.9);
        var page = Assert.Single(low);

        Assert.Equal(2, page.Slots);
        Assert.Equal(1, page.Filled);
        Assert.Equal(0.5, page.Coverage);
    }
}
