using SupOCR.Application;
using SupOCR.Domain;
using SupOCR.Ocr;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class OcrRunnerTests
{
    private sealed class ProbeEngine : IOcrEngine
    {
        public OcrPageRequest? Seen { get; private set; }
        public string Name => "probe";
        public int PreferredSlotsPerPage => 12;

        public Task<OcrPageResult> ReadPageAsync(OcrPageRequest page, CancellationToken cancellationToken)
        {
            Seen = page;
            var lines = page.Labels.Select(l => new OcrLine(l, "text-" + l)).ToList();
            return Task.FromResult(new OcrPageResult
            {
                PageNumber = page.PageNumber,
                Lines = lines,
                EngineName = Name,
            });
        }
    }

    private static TaskService Service(out string taskId, int topPx, int bottomPx)
    {
        var root = Path.Combine(TestPaths.Root, "supocr-run-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new TaskStore(root);
        taskId = "r1";

        var workDir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(Path.Combine(workDir, "pages"));
        File.WriteAllBytes(Path.Combine(workDir, "pages", "page_1.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47 });

        store.Save(new TaskDocument
        {
            TaskId = taskId,
            SourcePath = Path.Combine(workDir, "sample.sup"),
            WorkDirectory = workDir,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = "test",
            Events = new List<EventRecord>
            {
                new()
                {
                    EventId = "e1", StartPts = 0, EndPts = 90_000, SourceOrder = 0,
                    VideoWidth = 1920, VideoHeight = 1080,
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
                    Height = 1600,
                    Slots = new List<PageSlot>
                    {
                        new()
                        {
                            Label = "#001", EventId = "e1", RegionIndex = 0, ImageHash = "s0",
                            TopPx = topPx, BottomPx = bottomPx,
                        },
                    },
                },
            },
        });

        return new TaskService(store);
    }

    [Fact]
    public async Task EngineReceivesSlotGeometry()
    {
        var service = Service(out var taskId, 110, 170);
        var engine = new ProbeEngine();

        var result = await new OcrRunner(service, engine)
            .RunAsync(taskId, new OcrRunOptions(), null, CancellationToken.None);

        Assert.Equal(1, result.PagesProcessed);
        Assert.Equal(1, result.EventsFilled);

        var page = Assert.IsType<OcrPageRequest>(engine.Seen);
        var slot = Assert.Single(page.Slots);
        Assert.Equal("#001", slot.Label);
        Assert.Equal(110, slot.TopPx);
        Assert.Equal(170, slot.BottomPx);
    }

    [Fact]
    public async Task PageWithoutGeometrySendsNoSlots()
    {
        // A task written before geometry was recorded. Sending zeros would put every box
        // on the first slot, so the engine must see none and fall back to its order check.
        var service = Service(out var taskId, 0, 0);
        var engine = new ProbeEngine();

        await new OcrRunner(service, engine)
            .RunAsync(taskId, new OcrRunOptions(), null, CancellationToken.None);

        Assert.Empty(engine.Seen!.Slots);
        Assert.Single(engine.Seen!.Labels);
    }
}
