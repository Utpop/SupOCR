using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class TaskServiceTests
{
    private static TaskStore TempStore()
    {
        var root = Path.Combine(TestPaths.Root, "supocr-test-" + Guid.NewGuid().ToString("N")[..8]);
        return new TaskStore(root);
    }

    private static TaskDocument Doc(string taskId, params (string EventId, string Text)[] ocr)
    {
        return new TaskDocument
        {
            TaskId = taskId,
            SourcePath = "C:/demo/sample.sup",
            WorkDirectory = "C:/demo",
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = "test",
            Events = ocr.Select((o, i) => new EventRecord
            {
                EventId = o.EventId,
                StartPts = i * 90_000,
                EndPts = (i + 1) * 90_000,
                SourceOrder = i,
                VideoWidth = 1920,
                VideoHeight = 1080,
            }).ToList(),
            Pages = new List<PageRecord>
            {
                new()
                {
                    PageNumber = 1,
                    ImagePath = "pages/page_1.png",
                    ImageHash = "h",
                    Width = 1920,
                    Height = 1280,
                    Slots = ocr.Select((o, i) => new PageSlot
                    {
                        Label = "#" + (i + 1).ToString("000"),
                        EventId = o.EventId,
                        RegionIndex = 0,
                        ImageHash = "s" + i,
                    }).ToList(),
                },
            },
            Ocr = ocr.ToDictionary(
                o => o.EventId,
                o => new OcrRecord
                {
                    EventId = o.EventId,
                    Text = o.Text,
                    PageNumber = 1,
                    Label = "#001",
                    EngineName = "test",
                }),
        };
    }

    [Fact]
    public void UnknownLabelIsRejectedNotGuessed()
    {
        var store = TempStore();
        var doc = Doc("t1", ("e1", "a"), ("e2", "b"));
        store.Save(doc);

        var service = new TaskService(store);
        var outcome = service.SubmitPageOcr("t1", 1,
            new[] { ("#001", "ok", (string?)null), ("#999", "nope", (string?)null) },
            "test", null);

        Assert.Equal(1, outcome.Accepted);
        Assert.Contains("#999", outcome.Rejected);
        Assert.Equal("ok", store.Load("t1")!.Ocr["e1"].Text);
        Assert.False(store.Load("t1")!.Ocr.ContainsKey("e999"));
    }

    [Fact]
    public void LabelWithoutHashPrefixIsNormalised()
    {
        var store = TempStore();
        store.Save(Doc("t2", ("e1", "a")));

        var service = new TaskService(store);
        var outcome = service.SubmitPageOcr("t2", 1, new[] { ("001", "text", (string?)null) }, "test", null);

        Assert.Equal(1, outcome.Accepted);
    }

    [Fact]
    public void RepeatedSubmitOverwritesSameEvent()
    {
        var store = TempStore();
        store.Save(Doc("t3", ("e1", "first")));

        var service = new TaskService(store);
        service.SubmitPageOcr("t3", 1, new[] { ("#001", "second", (string?)null) }, "test", null);

        Assert.Equal("second", store.Load("t3")!.Ocr["e1"].Text);
    }

    [Fact]
    public void ManualDecisionIsTheOnlyPathToFinalText()
    {
        var store = TempStore();
        store.Save(Doc("t4", ("e1", "ocr")));

        var service = new TaskService(store);
        var item = service.BuildReviewItems(service.GetTask("t4"))[0];
        Assert.Equal("ocr", item.EffectiveText);
        Assert.False(item.IsConfirmed);

        service.ApplyReviewDecision("t4", "e1", new ReviewDecision(ReviewDecisionKind.Edit, "manual"));
        item = service.BuildReviewItems(service.GetTask("t4"))[0];

        Assert.Equal("manual", item.EffectiveText);
        Assert.True(item.IsConfirmed);
    }

    [Fact]
    public void SuggestionAloneDoesNotOverwriteOcr()
    {
        var store = TempStore();
        store.Save(Doc("t5", ("e1", "ocr")));

        var service = new TaskService(store);
        service.StoreSuggestion("t5", new SuggestionRecord
        {
            EventId = "e1",
            ProposedText = "proposed",
            EvidenceType = "VisualReview",
            EngineName = "test",
        });

        var doc = service.GetTask("t5");
        Assert.Equal("ocr", doc.Ocr["e1"].Text);

        var item = service.BuildReviewItems(doc)[0];
        Assert.Equal("proposed", item.ProposedText);
        Assert.Equal("ocr", item.EffectiveText);
        Assert.Equal(ReviewState.SuggestionProposed, item.State);
    }

    [Fact]
    public void AcceptSuggestionsSkipsRowsWithoutProposal()
    {
        var store = TempStore();
        store.Save(Doc("t6", ("e1", "a"), ("e2", "b")));

        var service = new TaskService(store);
        service.StoreSuggestion("t6", new SuggestionRecord
        {
            EventId = "e1", ProposedText = "a2", EvidenceType = "VisualReview", EngineName = "test",
        });

        int applied = service.AcceptSuggestions("t6", new[] { "e1", "e2" });

        Assert.Equal(1, applied);
        var doc = service.GetTask("t6");
        Assert.Single(doc.Manual);
        Assert.True(doc.Manual.ContainsKey("e1"));
    }

    [Fact]
    public void ExportUsesConfirmedTextAndOriginalTimestamps()
    {
        var store = TempStore();
        store.Save(Doc("t7", ("e1", "ocr-a"), ("e2", "ocr-b")));

        var service = new TaskService(store);
        service.ApplyReviewDecision("t7", "e1", new ReviewDecision(ReviewDecisionKind.Edit, "final-a"));

        var path = Path.Combine(TestPaths.Root, "supocr-" + Guid.NewGuid().ToString("N")[..8] + ".srt");
        var outcome = service.ExportSrt("t7", path);

        Assert.Equal(2, outcome.Cues);
        Assert.Equal(1, outcome.Unconfirmed);

        var text = File.ReadAllText(path);
        Assert.Contains("final-a", text);
        Assert.Contains("ocr-b", text);
        Assert.Contains("00:00:00,000 --> 00:00:01,000", text);
        File.Delete(path);
    }

    [Fact]
    public void LeasedPageCannotBeLeasedTwice()
    {
        var store = TempStore();
        store.Save(Doc("t8", ("e1", "a")));

        var service = new TaskService(store);
        var first = service.LeaseNextPage("t8", "agent-a", TimeSpan.FromMinutes(5));
        var second = service.LeaseNextPage("t8", "agent-b", TimeSpan.FromMinutes(5));

        Assert.NotNull(first);
        Assert.Null(second);
    }

    [Fact]
    public void ExpiredLeaseIsReclaimable()
    {
        var store = TempStore();
        store.Save(Doc("t9", ("e1", "a")));

        var service = new TaskService(store);
        Assert.NotNull(service.LeaseNextPage("t9", "dead-agent", TimeSpan.FromSeconds(-1)));
        Assert.NotNull(service.LeaseNextPage("t9", "live-agent", TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void SubmittedPageIsNotHandedOutAgain()
    {
        var store = TempStore();
        store.Save(Doc("t10", ("e1", "a")));

        var service = new TaskService(store);
        var lease = service.LeaseNextPage("t10", "agent", TimeSpan.FromMinutes(5))!;
        service.SubmitPageOcr("t10", lease.Page.PageNumber, new[] { ("#001", "x", (string?)null) }, "test", null);

        Assert.Null(service.LeaseNextPage("t10", "agent", TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void PartialSubmissionLeavesOtherEventsUnfilled()
    {
        var store = TempStore();
        store.Save(Doc("t12", ("e1", "a"), ("e2", "b"), ("e3", "c")));

        var service = new TaskService(store);

        // Only one of the three labels came back: a reader that skipped a row.
        var outcome = service.SubmitPageOcr("t12", 1,
            new[] { ("#002", "only this one", (string?)null) }, "test", null);

        Assert.Equal(1, outcome.Accepted);
        Assert.Empty(outcome.Rejected);

        var doc = service.GetTask("t12");
        var items = service.BuildReviewItems(doc);

        // The skipped rows must surface as missing text, not as shifted or invented text.
        var e1 = items.Single(i => i.EventId == "e1");
        var e3 = items.Single(i => i.EventId == "e3");
        Assert.Equal("a", e1.OcrText);
        Assert.Equal("c", e3.OcrText);
        Assert.Equal("only this one", items.Single(i => i.EventId == "e2").OcrText);

        var summary = ReviewSummariser.Summarise(items);
        Assert.Equal(0, summary.MissingText);
    }

    [Fact]
    public void AliasCopiesTextToEventsSharingABitmap()
    {
        var store = TempStore();
        var doc = Doc("t11", ("e1", "a"));
        doc.Events.Add(new EventRecord
        {
            EventId = "e2",
            StartPts = 90_000,
            EndPts = 180_000,
            SourceOrder = 1,
            VideoWidth = 1920,
            VideoHeight = 1080,
        });
        doc.Aliases["e2|0"] = "#001|1|e1";
        store.Save(doc);

        var service = new TaskService(store);
        service.SubmitPageOcr("t11", 1, new[] { ("#001", "shared text", (string?)null) }, "test", null);

        var reloaded = store.Load("t11")!;
        Assert.True(reloaded.Ocr.ContainsKey("e2"));
        Assert.Equal("shared text", reloaded.Ocr["e2"].Text);
        Assert.Contains("+alias", reloaded.Ocr["e2"].EngineName);
    }
}
