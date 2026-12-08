using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// Three ways a run of this tool can lose text without any error, all of which look like
/// "some rows are empty" or "the text is wrong" long after the run that caused them:
///
/// 1. an aliased event, recognised once for two identical bitmaps, keeps whatever text it was
///    given when the copy happened to run before its source was read;
/// 2. an event with neither a page slot nor an alias is never read at all, yet the export
///    still writes its row;
/// 3. a page number is only meaningful relative to the page set it came from, and two runs
///    over one film replace that page set under the same task id.
/// </summary>
public class RegionCoverageTests
{
    private static (TaskService Service, string TaskId, string Dir) Build(
        Dictionary<string, string>? aliases = null,
        Dictionary<string, OcrRecord>? ocr = null,
        string compositionToken = "token-a")
    {
        var taskId = "rc1";
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-rc-" + Guid.NewGuid().ToString("N")[..8]));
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
            CompositionToken = compositionToken,
            Events = new List<EventRecord>
            {
                new() { EventId = "src", StartPts = 0, EndPts = 90_000, SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080 },
                new() { EventId = "dup", StartPts = 90_000, EndPts = 180_000, SourceOrder = 1, VideoWidth = 1920, VideoHeight = 1080 },
                new() { EventId = "lonely", StartPts = 180_000, EndPts = 270_000, SourceOrder = 2, VideoWidth = 1920, VideoHeight = 1080 },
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
                        new() { Label = "#001", EventId = "src", RegionIndex = 0, ImageHash = "a", TopPx = 10, BottomPx = 90 },
                    },
                },
            },
            Ocr = ocr ?? new Dictionary<string, OcrRecord>(),
            Aliases = aliases ?? new Dictionary<string, string> { ["dup|0"] = "#001|1|src|0" },
        });

        return (new TaskService(store), taskId, dir);
    }

    [Fact]
    public void AnAliasIsCorrectedOnceItsSourceHasBeenRead()
    {
        // The copy used to run only when the alias row was still empty. Two identical bitmaps
        // are recognised once, and if the duplicate was submitted first the source's real text
        // never reached it: the row kept the first thing written there for the rest of the run.
        var ocr = new Dictionary<string, OcrRecord>
        {
            ["dup"] = new OcrRecord
            {
                EventId = "dup", Text = "抄来的旧文本", PageNumber = 1, Label = "#001", EngineName = "test",
            },
        };

        var (service, taskId, _) = Build(ocr: ocr);

        service.SubmitPageOcr(taskId, 1, new[] { ("#001", "真正的台词", (string?)null) }, "test", null);

        var doc = service.GetTask(taskId);
        Assert.Equal("真正的台词", doc.Ocr["src"].Text);
        Assert.Equal("真正的台词", doc.Ocr["dup"].Text);
    }

    [Fact]
    public void AnAliasNeverOverwritesAHumanDecision()
    {
        var (service, taskId, _) = Build();

        service.SubmitPageOcr(taskId, 1, new[] { ("#001", "识别文本", (string?)null) }, "test", null);
        service.ApplyReviewDecision(taskId, "dup", 0, new ReviewDecision(ReviewDecisionKind.Edit, "人工定稿"));
        service.SubmitPageOcr(taskId, 1, new[] { ("#001", "重读后的文本", (string?)null) }, "test", null);

        var items = service.BuildReviewItems(service.GetTask(taskId));
        Assert.Equal("人工定稿", items.Single(i => i.EventId == "dup").EffectiveText);
    }

    [Fact]
    public void AnAliasedEventIsNotReportedAsUnreadable()
    {
        // An alias has no page slot by design: its picture belongs to another event. Counting
        // it as an orphan made a healthy task look like it had 43 unreachable rows.
        var (service, taskId, _) = Build();

        // "lonely" is in the fixture precisely because it IS an orphan; the alias must not be.
        Assert.DoesNotContain("dup", service.FindEventsWithoutRegions(taskId));
        Assert.Equal(new[] { "lonely" }, service.FindEventsWithoutRegions(taskId));
    }

    [Fact]
    public void AnEventWithNeitherSlotNorAliasIsReported()
    {
        // Nothing can read this event: there is no picture to send. The export still writes its
        // row, so silence about it is the difference between a complete run and a missing line.
        var (service, taskId, _) = Build(aliases: new Dictionary<string, string>());

        // Without the alias, "dup" has no picture either: it was only ever reachable through
        // its twin's bitmap.
        Assert.Equal(new[] { "dup", "lonely" }, service.FindEventsWithoutRegions(taskId));
    }

    [Fact]
    public void AnAliasedEventGetsAReviewRowEvenWithoutAPageSlot()
    {
        var (service, taskId, _) = Build();

        var rows = service.BuildReviewItems(service.GetTask(taskId));

        Assert.Contains(rows, r => r.EventId == "dup");
        Assert.Equal("src", rows.Single(r => r.EventId == "dup").AliasSourceEventId);
    }

    [Fact]
    public void EachRegionGetsItsOwnCropFile()
    {
        // One crop per event meant the second block of a two-block subtitle had no picture to
        // proofread against, so the block carrying the dialogue could only be accepted on faith.
        Assert.NotEqual(
            TaskDocument.RegionCropRelativePath("e1", 0),
            TaskDocument.RegionCropRelativePath("e1", 1));

        Assert.Equal("regions/e1.png", TaskDocument.RegionCropRelativePath("e1", 0).Replace('\\', '/'));
        Assert.Equal("regions/e1^1.png", TaskDocument.RegionCropRelativePath("e1", 1).Replace('\\', '/'));
    }

    [Fact]
    public void ASubmissionFromAReplacedCompositionIsRefused()
    {
        // Two runs over one film share a task id, so the second replaces every page and label
        // while the first still holds leases from the old ones. Page 1 of run A and page 1 of
        // run B are different pictures; storing A's reading under B's label is a wrong
        // subtitle that looks exactly like finished work.
        var (service, taskId, _) = Build(compositionToken: "token-b");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            service.SubmitPageOcr(taskId, 1, new[] { ("#001", "旧图上的文字", (string?)null) },
                "test", null, compositionToken: "token-a"));

        Assert.Contains("composed by a different run", ex.Message);
        Assert.Empty(service.GetTask(taskId).Ocr);
    }

    [Fact]
    public void ASubmissionWithoutATokenStillWorks()
    {
        // Tasks written before the token existed have none, and a caller that omits it is
        // doing what every earlier version did. Refusing those would break every old task.
        var (service, taskId, _) = Build(compositionToken: "");

        var outcome = service.SubmitPageOcr(taskId, 1, new[] { ("#001", "文本", (string?)null) }, "test", null);

        Assert.Equal(1, outcome.Accepted);
    }

    [Fact]
    public void TheLeaseCarriesTheCompositionItCameFrom()
    {
        var (service, taskId, _) = Build(compositionToken: "token-a");

        var handout = service.LeaseNextPage(taskId, "agent", TimeSpan.FromMinutes(5));

        Assert.NotNull(handout);
        Assert.Equal("token-a", handout!.CompositionToken);
    }
[Fact]
    public void AReadingWithMoreLinesThanItsPictureIsFlagged()
    {
        // A crop holding one band of text cannot have produced a two-line reading. That is the
        // signature of text arriving from a different picture, and it is invisible in an export
        // that only reports "rows with text".
        var taskId = "band1";
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-band-" + Guid.NewGuid().ToString("N")[..8]));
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
                new() { EventId = "e1", StartPts = 0, EndPts = 90_000, SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080 },
                new() { EventId = "e2", StartPts = 90_000, EndPts = 180_000, SourceOrder = 1, VideoWidth = 1920, VideoHeight = 1080 },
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
                        new() { Label = "#001", EventId = "e1", RegionIndex = 0, ImageHash = "a", TopPx = 10, BottomPx = 70, InkBands = 1 },
                        new() { Label = "#002", EventId = "e2", RegionIndex = 0, ImageHash = "b", TopPx = 80, BottomPx = 200, InkBands = 2 },
                    },
                },
            },
        });

        var service = new TaskService(store);
        var outcome = service.SubmitPageOcr(taskId, 1, new[]
        {
            ("#001", "一行\n两行", (string?)null),
            ("#002", "顶部\n底部", (string?)null),
        }, "test", null);

        // Both rows are stored: the count is evidence, not a veto.
        Assert.Equal(2, outcome.Accepted);
        var suspect = Assert.Single(outcome.SuspectRows);
        Assert.Contains("#001", suspect);
    }

    [Fact]
    public void ASlotWithoutRecordedBandsIsNotJudged()
    {
        // Tasks written before the band count existed carry zero. Treating that as "no text
        // fits here" would flag every row of every old task.
        var (service, taskId, _) = Build();
        var outcome = service.SubmitPageOcr(taskId, 1, new[] { ("#001", "一行\n两行\n三行", (string?)null) }, "test", null);

        Assert.Empty(outcome.SuspectRows);
    }
}
