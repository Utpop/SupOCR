using SupOCR.Application;
using SupOCR.Domain;
using SupOCR.Ocr;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// The page budget is a hard cap, and a concurrent window has to respect it without
/// stranding a page that was leased but never handled.
/// </summary>
public class OcrRunnerBudgetTests
{
    private sealed class Counting : IOcrEngine
    {
        private int _calls;

        public int Calls => _calls;
        public string Name => "counting";
        public int PreferredSlotsPerPage => 40;

        public async Task<OcrPageResult> ReadPageAsync(OcrPageRequest page, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            await Task.Delay(5, cancellationToken);
            return new OcrPageResult
            {
                PageNumber = page.PageNumber,
                Lines = page.Labels.Select(l => new OcrLine(l, "文本")).ToList(),
                EngineName = Name,
            };
        }
    }

    private static TaskService Service(out string taskId, int pages)
    {
        var root = Path.Combine(TestPaths.Root, "supocr-budget-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new TaskStore(root);
        taskId = "b1";

        var dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(Path.Combine(dir, "pages"));

        var records = new List<EventRecord>();
        var pageRecords = new List<PageRecord>();

        for (int i = 1; i <= pages; i++)
        {
            File.WriteAllBytes(Path.Combine(dir, "pages", $"page_{i:00000}.png"), new byte[] { 0x89 });

            records.Add(new EventRecord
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
            SourcePath = Path.Combine(dir, "s.sup"),
            WorkDirectory = dir,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = "test",
            Events = records,
            Pages = pageRecords,
        });

        return new TaskService(store);
    }

    [Fact]
    public async Task TheBudgetIsNeverExceededAndNeverWastesAPage()
    {
        // A window larger than the remaining budget must lease only what it will process. A
        // page leased past the boundary used to be released and then permanently excluded,
        // so the run came up one page short only sometimes.
        var service = Service(out var taskId, pages: 16);
        var engine = new Counting();

        var result = await new OcrRunner(service, engine).RunAsync(
            taskId, new OcrRunOptions { Concurrency = 5, LimitPages = 7 }, null, CancellationToken.None);

        Assert.Equal(7, result.PagesProcessed);
        Assert.Equal(7, engine.Calls);

        // Exactly seven pages are done; the rest are untouched and still available.
        var doc = service.GetTask(taskId);
        Assert.Equal(7, doc.Pages.Count(p => p.State == PageState.Submitted));
        Assert.Equal(9, doc.Pages.Count(p => p.State == PageState.Pending));
    }

    [Fact]
    public async Task RepeatedRunsDrainEveryPageExactlyOnce()
    {
        var service = Service(out var taskId, pages: 12);
        var engine = new Counting();

        int total = 0;
        for (int run = 0; run < 6; run++)
        {
            var result = await new OcrRunner(service, engine).RunAsync(
                taskId, new OcrRunOptions { Concurrency = 3, LimitPages = 4 }, null, CancellationToken.None);
            total += result.PagesProcessed;
        }

        Assert.Equal(12, total);

        // A second pass has nothing left, which is what proves nothing was stranded.
        var last = await new OcrRunner(service, engine).RunAsync(
            taskId, new OcrRunOptions { Concurrency = 3 }, null, CancellationToken.None);

        Assert.Equal(0, last.PagesProcessed);
        Assert.All(service.GetTask(taskId).Pages, p => Assert.Equal(PageState.Submitted, p.State));
    }
}
