using SupOCR.Application;
using SupOCR.Domain;
using SupOCR.Ocr;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class OcrRunnerConcurrencyTests
{
    /// <summary>Records how many page reads are in flight at once.</summary>
    private sealed class ConcurrencyProbe : IOcrEngine
    {
        private int _inFlight;
        private readonly int _delayMs;

        public ConcurrencyProbe(int delayMs = 40) => _delayMs = delayMs;

        public int Peak { get; private set; }
        public int Calls { get; private set; }
        public string Name => "probe";
        public int PreferredSlotsPerPage => 40;

        public async Task<OcrPageResult> ReadPageAsync(OcrPageRequest page, CancellationToken cancellationToken)
        {
            int now = Interlocked.Increment(ref _inFlight);
            lock (this) { if (now > Peak) Peak = now; }

            try
            {
                await Task.Delay(_delayMs, cancellationToken);
                Calls++;

                return new OcrPageResult
                {
                    PageNumber = page.PageNumber,
                    Lines = page.Labels.Select(l => new OcrLine(l, "文本")).ToList(),
                    EngineName = Name,
                };
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }

    private static TaskService Service(out string taskId, int pages)
    {
        var root = Path.Combine(TestPaths.Root, "supocr-conc-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new TaskStore(root);
        taskId = "k1";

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
            SourcePath = Path.Combine(dir, "sample.sup"),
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
    public async Task ConcurrencyOptionActuallyOverlapsRequests()
    {
        // The option existed and was never read, so every run was serial. A setting that
        // claims to control parallelism and does not is worse than no setting.
        var service = Service(out var taskId, pages: 6);
        var engine = new ConcurrencyProbe();

        var result = await new OcrRunner(service, engine).RunAsync(
            taskId, new OcrRunOptions { Concurrency = 3 }, null, CancellationToken.None);

        Assert.Equal(6, result.PagesProcessed);
        Assert.Equal(6, result.EventsFilled);
        Assert.True(engine.Peak >= 2, "requests did not overlap; peak was " + engine.Peak);
        Assert.True(engine.Peak <= 3, "window exceeded its bound; peak was " + engine.Peak);
    }

    [Fact]
    public async Task ConcurrencyOneStaysSerial()
    {
        var service = Service(out var taskId, pages: 4);
        var engine = new ConcurrencyProbe(delayMs: 5);

        await new OcrRunner(service, engine).RunAsync(
            taskId, new OcrRunOptions { Concurrency = 1 }, null, CancellationToken.None);

        Assert.Equal(1, engine.Peak);
    }

    [Fact]
    public async Task EveryPageIsSubmittedExactlyOnceUnderConcurrency()
    {
        var service = Service(out var taskId, pages: 10);
        var engine = new ConcurrencyProbe(delayMs: 5);

        await new OcrRunner(service, engine).RunAsync(
            taskId, new OcrRunOptions { Concurrency = 4 }, null, CancellationToken.None);

        var doc = service.GetTask(taskId);
        Assert.Equal(10, doc.Ocr.Count);
        Assert.All(doc.Pages, p => Assert.Equal(PageState.Submitted, p.State));
        Assert.Equal(10, engine.Calls);
    }
}
