using SupOCR.Application;
using SupOCR.Domain;
using SupOCR.Ocr;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class OcrRunnerCancellationTests
{
    /// <summary>Cancels the token on the second page, the way a user pressing 停止 does.</summary>
    private sealed class CancelsOnSecondPage : IOcrEngine
    {
        private readonly CancellationTokenSource _cts;

        public CancelsOnSecondPage(CancellationTokenSource cts) => _cts = cts;

        public int Calls { get; private set; }
        public string Name => "cancelling";
        public int PreferredSlotsPerPage => 40;

        public Task<OcrPageResult> ReadPageAsync(OcrPageRequest page, CancellationToken cancellationToken)
        {
            Calls++;
            if (Calls == 2) _cts.Cancel();

            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(new OcrPageResult
            {
                PageNumber = page.PageNumber,
                Lines = page.Labels.Select(l => new OcrLine(l, "文本")).ToList(),
                EngineName = Name,
            });
        }
    }

    private static TaskService Service(out string taskId, int pages)
    {
        var root = Path.Combine(TestPaths.Root, "supocr-cancel-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new TaskStore(root);
        taskId = "c1";

        var dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(Path.Combine(dir, "pages"));

        var pageRecords = new List<PageRecord>();
        var events = new List<EventRecord>();

        for (int i = 1; i <= pages; i++)
        {
            File.WriteAllBytes(Path.Combine(dir, "pages", $"page_{i:00000}.png"), new byte[] { 0x89 });

            events.Add(new EventRecord
            {
                EventId = "e" + i, StartPts = i * 90_000, EndPts = (i + 1) * 90_000,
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
                    new() { Label = "#001", EventId = "e" + i, RegionIndex = 0, ImageHash = "s" + i, TopPx = 10, BottomPx = 90 },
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
    public async Task CancellingStopsTheRunAndLeavesThePageRetryable()
    {
        // A cancelled page must go back to pending, not stay leased until the lease expires:
        // otherwise pressing 停止 costs the user that page for ten minutes.
        var service = Service(out var taskId, pages: 5);
        var cts = new CancellationTokenSource();
        var engine = new CancelsOnSecondPage(cts);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new OcrRunner(service, engine).RunAsync(taskId, new OcrRunOptions(), null, cts.Token));

        // The lease window can be mid-flight when the token trips, so the exact number of
        // calls is timing-dependent; what matters is that the run stopped early rather than
        // walking all five pages.
        Assert.InRange(engine.Calls, 2, 4);

        // The page that was in flight when the token tripped goes back to pending so a later
        // run reads it again; everything the window already returned keeps its text. Which
        // page that is depends on timing, so the assertion is about the invariant: no page
        // may be left leased, and every stored page must carry text.
        var doc = service.GetTask(taskId);

        Assert.All(doc.Pages, p =>
        {
            Assert.NotEqual(PageState.Leased, p.State);
            Assert.Null(p.LeaseOwner);
        });

        Assert.All(doc.Pages.Where(p => p.State == PageState.Submitted), p =>
            Assert.All(p.Slots, s => Assert.Contains(doc.Ocr.Values, o => o.EventId == s.EventId)));

        // With the default window of two, the page that tripped the token is released and
        // the one beside it may already have been stored; the count is therefore not fixed.
        Assert.True(doc.Pages.Count(p => p.State == PageState.Pending) >= 1);
    }

    [Fact]
    public async Task CancellingBeforeStartingLeasesNothing()
    {
        var service = Service(out var taskId, pages: 2);
        var cts = new CancellationTokenSource();
        cts.Cancel();

        var engine = new CancelsOnSecondPage(cts);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new OcrRunner(service, engine).RunAsync(taskId, new OcrRunOptions(), null, cts.Token));

        Assert.Equal(0, engine.Calls);
        Assert.All(service.GetTask(taskId).Pages, p => Assert.Equal(PageState.Pending, p.State));
    }
}
