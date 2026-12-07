using SupOCR.Application;
using SupOCR.Domain;
using SupOCR.Ocr;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class OcrRunnerFailureTests
{
    /// <summary>Fails every call, the way a misconfigured endpoint does.</summary>
    private sealed class AlwaysFails : IOcrEngine
    {
        public int Calls { get; private set; }
        public string Name => "failing";
        public int PreferredSlotsPerPage => 40;

        public Task<OcrPageResult> ReadPageAsync(OcrPageRequest page, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("endpoint refused the request (400)");
        }
    }

    private static TaskService Service(out string taskId, int pages)
    {
        var root = Path.Combine(TestPaths.Root, "supocr-fail-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new TaskStore(root);
        taskId = "f1";

        var dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(Path.Combine(dir, "pages"));

        var pageRecords = new List<PageRecord>();
        var events = new List<EventRecord>();

        for (int i = 1; i <= pages; i++)
        {
            File.WriteAllBytes(Path.Combine(dir, "pages", $"page_{i:00000}.png"), new byte[] { 0x89, 0x50 });

            string eventId = "e" + i;
            events.Add(new EventRecord
            {
                EventId = eventId, StartPts = i * 90_000, EndPts = (i + 1) * 90_000,
                SourceOrder = i, VideoWidth = 1920, VideoHeight = 1080,
            });

            pageRecords.Add(new PageRecord
            {
                PageNumber = i,
                ImagePath = $"pages/page_{i:00000}.png",
                ImageHash = "h" + i,
                Width = 1920,
                Height = 3280,
                Slots = new List<PageSlot>
                {
                    new() { Label = "#001", EventId = eventId, RegionIndex = 0, ImageHash = "s" + i, TopPx = 10, BottomPx = 90 },
                },
            });
        }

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
            Events = events,
            Pages = pageRecords,
        });

        return new TaskService(store);
    }

    [Fact]
    public async Task FailingPageIsTriedOncePerRun()
    {
        // The page is released back to pending so a later run can retry it, but releasing it
        // inside the same run made the lease hand it out again, and a systematically broken
        // page consumed the whole budget while every other page waited.
        var service = Service(out var taskId, pages: 4);
        var engine = new AlwaysFails();

        var result = await new OcrRunner(service, engine)
            .RunAsync(taskId, new OcrRunOptions(), null, CancellationToken.None);

        Assert.Equal(4, result.PagesProcessed);
        Assert.Equal(4, result.PagesFailed);
        Assert.Equal(4, engine.Calls);
        Assert.Contains(result.Failures, f => f.Contains("page 4"));
    }

    [Fact]
    public async Task FailuresDoNotTripTheCoverageFloor()
    {
        var service = Service(out var taskId, pages: 3);
        var engine = new AlwaysFails();

        var result = await new OcrRunner(service, engine)
            .RunAsync(taskId, new OcrRunOptions { MaxPages = 3 }, null, CancellationToken.None);

        // Failures do not count as low coverage: the loop records them as failures and keeps
        // going, because one broken page says nothing about the rest of the film.
        Assert.Equal(3, result.PagesFailed);
        Assert.DoesNotContain(result.Failures, f => f.Contains("lines came back"));
    }
}
