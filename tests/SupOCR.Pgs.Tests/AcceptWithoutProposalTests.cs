using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class AcceptWithoutProposalTests
{
    private static TaskService Service(out string taskId, out string dir)
    {
        taskId = "acc1";
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-acc-" + Guid.NewGuid().ToString("N")[..8]));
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
                new() { EventId = "e1", StartPts = 0, EndPts = 90_000, SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080 },
            },
            // SubmitPageOcr needs the page the label belongs to, even though this test is
            // about decisions rather than page geometry.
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
                        new() { Label = "#001", EventId = "e1", RegionIndex = 0, ImageHash = "s0", TopPx = 0, BottomPx = 100 },
                    },
                },
            },
            Ocr = new Dictionary<string, OcrRecord>
            {
                ["e1"] = new() { EventId = "e1", Text = "原来的识别文本", PageNumber = 1, Label = "#001", EngineName = "test" },
            },
        });

        return new TaskService(store);
    }

    [Fact]
    public void AcceptingARowWithoutAProposalSnapshotsTheOcrText()
    {
        var service = Service(out var taskId, out _);

        service.ApplyReviewDecision(taskId, "e1", new ReviewDecision(ReviewDecisionKind.Accept));

        var doc = service.GetTask(taskId);
        Assert.Equal("原来的识别文本", doc.Manual["e1"].FinalText);

        var item = service.BuildReviewItems(doc).Single();
        Assert.True(item.IsConfirmed);
        Assert.Equal("原来的识别文本", item.FinalText);
    }

    [Fact]
    public void SnapshotSurvivesAFreshOcrPass()
    {
        // The point of a snapshot: a later pass that rewrites the OCR row must not silently
        // change what the human already approved.
        var service = Service(out var taskId, out _);
        service.ApplyReviewDecision(taskId, "e1", new ReviewDecision(ReviewDecisionKind.Accept));

        service.SubmitPageOcr(taskId, 1, new[] { ("#001", "第二次识别", (string?)null) }, "test", null);

        var item = service.BuildReviewItems(service.GetTask(taskId)).Single();
        Assert.Equal("第二次识别", item.OcrText);
        Assert.Equal("原来的识别文本", item.EffectiveText);
    }

    [Fact]
    public void AcceptingARowWithAProposalStillUsesTheProposal()
    {
        var service = Service(out var taskId, out _);
        service.StoreSuggestion(taskId, new SuggestionRecord
        {
            EventId = "e1", ProposedText = "校对后的文本", EvidenceType = "TextOnlyReview", EngineName = "test",
        });

        service.ApplyReviewDecision(taskId, "e1", new ReviewDecision(ReviewDecisionKind.Accept));

        Assert.Equal("校对后的文本", service.GetTask(taskId).Manual["e1"].FinalText);
    }
}
