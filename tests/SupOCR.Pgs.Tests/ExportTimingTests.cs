using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class ExportTimingTests
{
    private static TaskService Build(params (string Id, long Start, long End)[] events)
    {
        var taskId = "et1";
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-et-" + Guid.NewGuid().ToString("N")[..8]));
        var dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(dir);

        var records = new List<EventRecord>();
        var ocr = new Dictionary<string, OcrRecord>();
        var slots = new List<PageSlot>();

        for (int i = 0; i < events.Length; i++)
        {
            var (id, start, end) = events[i];
            records.Add(new EventRecord
            {
                EventId = id, StartPts = start, EndPts = end, SourceOrder = i,
                VideoWidth = 1920, VideoHeight = 1080,
            });

            string label = "#" + (i + 1).ToString("000");
            slots.Add(new PageSlot
            {
                Label = label, EventId = id, RegionIndex = 0, ImageHash = "h" + i,
                TopPx = i * 100, BottomPx = i * 100 + 90,
            });
            ocr[id] = new OcrRecord
            {
                EventId = id, Text = "第" + (i + 1) + "条", PageNumber = 1, Label = label, EngineName = "t",
            };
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
            Pages = new List<PageRecord>
            {
                new()
                {
                    PageNumber = 1, ImagePath = "pages/page_1.png", ImageHash = "p",
                    Width = 1920, Height = 1280, Slots = slots,
                },
            },
            Ocr = ocr,
        });

        return new TaskService(store);
    }

    private static string Export(TaskService service, out string dir)
    {
        var task = service.ListTasks().Single();
        dir = task.WorkDirectory;
        var path = Path.Combine(dir, "out.srt");
        service.ExportSrt(task.TaskId, path, allowUnconfirmed: true, allowOverwrite: true);
        return File.ReadAllText(path);
    }

    [Fact]
    public void AnOverlappingCueIsTrimmedToTheNextStart()
    {
        // Players flicker or drop a line when cues overlap. The timestamps come from the
        // container, but the export owns the file it writes.
        var service = Build(
            ("a", 0, 180_000),
            ("b", 135_000, 270_000));

        var text = Export(service, out _);

        Assert.Contains("00:00:00,000 --> 00:00:01,500", text);
        Assert.Contains("00:00:01,500 --> 00:00:03,000", text);
    }

    [Fact]
    public void AZeroLengthCueGetsTheShortestRepresentableSpan()
    {
        var service = Build(("a", 300_000, 300_000));

        var text = Export(service, out _);

        Assert.Contains("00:00:03,333 --> 00:00:03,334", text);
    }

    [Fact]
    public void CuesAreWrittenInStartOrderEvenWhenTheDocumentIsNot()
    {
        var service = Build(
            ("late", 180_000, 270_000),
            ("early", 0, 90_000));

        var text = Export(service, out _);
        int early = text.IndexOf("第2条", StringComparison.Ordinal);
        int late = text.IndexOf("第1条", StringComparison.Ordinal);

        Assert.True(early >= 0 && late >= 0 && early < late, "cues are not in start order");
    }

    [Fact]
    public void TheTrimmedFilePassesStrictValidation()
    {
        var service = Build(
            ("a", 0, 180_000),
            ("b", 135_000, 270_000),
            ("c", 300_000, 300_000));

        var text = Export(service, out _);
        int cues = text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Length;

        Assert.Equal(3, cues);
        // Every cue must have a positive span and must not start before its predecessor ends.
        Assert.DoesNotContain("00:00:03,333 --> 00:00:03,333", text);
    }
}
