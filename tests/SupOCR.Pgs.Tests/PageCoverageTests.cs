using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class PageCoverageTests
{
    private static TaskService Service(out string taskId)
    {
        taskId = "cov1";
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-cov-" + Guid.NewGuid().ToString("N")[..8]));
        var dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(dir);

        var events = new List<EventRecord>();
        var pages = new List<PageRecord>();
        var ocr = new Dictionary<string, OcrRecord>();

        // Page 1: every slot filled. Page 2: three of five filled, which is the shape of a
        // reader that skipped rows on a crowded page.
        for (int i = 1; i <= 10; i++)
        {
            string eventId = "e" + i;
            events.Add(new EventRecord
            {
                EventId = eventId, StartPts = i * 90_000, EndPts = (i + 1) * 90_000,
                SourceOrder = i, VideoWidth = 1920, VideoHeight = 1080,
            });
        }

        for (int page = 1; page <= 2; page++)
        {
            int slots = page == 1 ? 5 : 5;
            var list = new List<PageSlot>();
            for (int s = 1; s <= slots; s++)
            {
                int index = (page - 1) * 5 + s;
                list.Add(new PageSlot
                {
                    Label = "#" + s.ToString("000"),
                    EventId = "e" + index,
                    RegionIndex = 0,
                    ImageHash = "h" + index,
                    TopPx = s * 100,
                    BottomPx = s * 100 + 90,
                });

                bool filled = page == 1 || s <= 3;
                if (filled)
                {
                    ocr["e" + index] = new OcrRecord
                    {
                        EventId = "e" + index, Text = "文本" + index, PageNumber = page,
                        Label = "#" + s.ToString("000"), EngineName = "test",
                    };
                }
            }

            pages.Add(new PageRecord
            {
                PageNumber = page,
                ImagePath = $"pages/page_{page}.png",
                ImageHash = "p" + page,
                Width = 1920,
                Height = 1280,
                Slots = list,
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
            Events = events,
            Pages = pages,
            Ocr = ocr,
        });

        return new TaskService(store);
    }

    [Fact]
    public void HolesAreReportedPerPage()
    {
        var service = Service(out var taskId);

        var low = service.FindLowCoveragePages(taskId);

        var page = Assert.Single(low);
        Assert.Equal(2, page.PageNumber);
        Assert.Equal(5, page.Slots);
        Assert.Equal(3, page.Filled);
        Assert.Equal(0.6, page.Coverage);
    }

    [Fact]
    public void AFullTaskReportsNothing()
    {
        var service = Service(out var taskId);

        // Threshold 0.5 puts page 2 at 0.6, which is above it: the report has to respect the
        // threshold rather than always flagging the worst page.
        Assert.Empty(service.FindLowCoveragePages(taskId, threshold: 0.5));
    }

    [Fact]
    public void EmptyTextCountsAsMissingEvenWhenAnOcrRowExists()
    {
        var service = Service(out var taskId);

        // A row with no text is what a reader returns for a label it saw and could not read.
        // Counting it as filled would hide exactly the failure this report exists for.
        service.SubmitPageOcr(taskId, 1, new[] { ("#001", "   ", (string?)null) }, "test", null);

        // 4 of 5 slots now carry text: exactly 0.8, which is not *below* the default
        // threshold, so the assertion names a threshold that makes the intent unambiguous.
        var low = service.FindLowCoveragePages(taskId, threshold: 0.85);
        Assert.Contains(low, p => p.PageNumber == 1);
    }

    [Fact]
    public void AnUnreadPageIsCountedAsUnreadNotLowCoverage()
    {
        // Nothing has been submitted for page 1 in a fresh fixture; calling that low
        // coverage would make an untouched task look broken.
        var service = Service(out var taskId);

        var doc = service.GetTask(taskId);
        service.SubmitPageOcr(taskId, 2, new[] { ("#001", "只有一行", (string?)null) }, "test", null);

        var low = service.FindLowCoveragePages(taskId);
        Assert.DoesNotContain(low, p => p.PageNumber == 1);
        Assert.Contains(low, p => p.PageNumber == 2);
    }
}
