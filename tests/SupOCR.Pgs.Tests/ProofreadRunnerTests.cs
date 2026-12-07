using SupOCR.Application;
using SupOCR.Domain;
using SupOCR.Ocr;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class ProofreadRunnerTests
{
    /// <summary>Proposes a correction for every line it is given, and can fail a chosen batch.</summary>
    private sealed class StubProofreader : IProofreadingEngine
    {
        private readonly int _failBatchIndex;

        public StubProofreader(int batchSize = 2, int failBatchIndex = -1)
        {
            PreferredBatchSize = batchSize;
            _failBatchIndex = failBatchIndex;
        }

        public int Calls { get; private set; }
        public string Name => "stub-proofreader";
        public int PreferredBatchSize { get; }

        public Task<IReadOnlyList<ProofreadSuggestion>> ProofreadAsync(
            IReadOnlyList<ProofreadItem> items, CancellationToken cancellationToken)
        {
            Calls++;

            if (Calls - 1 == _failBatchIndex)
                throw new InvalidOperationException("endpoint refused the request (400)");

            return Task.FromResult<IReadOnlyList<ProofreadSuggestion>>(
                items.Select(i => new ProofreadSuggestion(i.EventId, i.RegionIndex, i.Text + "（校）", "stub")).ToList());
        }
    }

    private static TaskService Service(out string taskId, int events)
    {
        var root = Path.Combine(TestPaths.Root, "supocr-pr-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new TaskStore(root);
        taskId = "p1";

        var dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(dir);

        var records = new List<EventRecord>();
        var ocr = new Dictionary<string, OcrRecord>();

        for (int i = 1; i <= events; i++)
        {
            string id = "e" + i;
            records.Add(new EventRecord
            {
                EventId = id, StartPts = i * 90_000, EndPts = (i + 1) * 90_000,
                SourceOrder = i, VideoWidth = 1920, VideoHeight = 1080,
            });
            ocr[id] = new OcrRecord
            {
                EventId = id, Text = "第" + i + "条", PageNumber = 1, Label = "#" + i.ToString("000"), EngineName = "test",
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
            Ocr = ocr,
        });

        return new TaskService(store);
    }

    [Fact]
    public async Task ProposalsAreStoredButNeverBecomeFinalText()
    {
        var service = Service(out var taskId, events: 5);

        var result = await new ProofreadRunner(service, new StubProofreader())
            .RunAsync(taskId, null, CancellationToken.None);

        Assert.Equal(5, result.EventsConsidered);
        Assert.Equal(5, result.ProposalsStored);
        Assert.Equal(0, result.Failures);

        var doc = service.GetTask(taskId);
        Assert.Equal(5, doc.Suggestions.Count);
        Assert.Empty(doc.Manual);
        Assert.All(doc.Ocr.Values, o => Assert.DoesNotContain("（校）", o.Text));

        var item = service.BuildReviewItems(doc).First();
        Assert.Equal(ReviewState.SuggestionProposed, item.State);
        Assert.Equal(item.OcrText, item.EffectiveText);
    }

    [Fact]
    public async Task RowsAlreadyDecidedAreNotSentAgain()
    {
        var service = Service(out var taskId, events: 4);
        service.ApplyReviewDecision(taskId, "e2", new ReviewDecision(ReviewDecisionKind.Accept));

        var engine = new StubProofreader(batchSize: 10);
        var result = await new ProofreadRunner(service, engine)
            .RunAsync(taskId, null, CancellationToken.None);

        Assert.Equal(3, result.EventsConsidered);
        Assert.Equal(3, result.ProposalsStored);
        Assert.False(service.GetTask(taskId).Suggestions.ContainsKey("e2"));
    }

    [Fact]
    public async Task AFailedBatchKeepsWhatAlreadyLanded()
    {
        var service = Service(out var taskId, events: 6);

        // Three batches of two; the middle one fails. The other two must land, because
        // storing per batch rather than at the end is the whole reason a partially failed
        // run is still worth the money it spent.
        var engine = new StubProofreader(batchSize: 2, failBatchIndex: 1);
        var result = await new ProofreadRunner(service, engine)
            .RunAsync(taskId, null, CancellationToken.None);

        Assert.Equal(3, result.RequestsSent);
        Assert.Equal(1, result.Failures);
        Assert.Equal(4, result.ProposalsStored);
        Assert.Equal(4, service.GetTask(taskId).Suggestions.Count);
        Assert.Contains(result.Messages, m => m.Contains("refused"));
    }

    [Fact]
    public async Task ATaskWithoutOcrSendsNothing()
    {
        var service = Service(out var taskId, events: 0);
        var engine = new StubProofreader();

        var result = await new ProofreadRunner(service, engine)
            .RunAsync(taskId, null, CancellationToken.None);

        Assert.Equal(0, result.RequestsSent);
        Assert.Equal(0, engine.Calls);
    }

    [Fact]
    public async Task MaxEventsCapsTheSpend()
    {
        var service = Service(out var taskId, events: 10);
        var engine = new StubProofreader(batchSize: 100);

        var result = await new ProofreadRunner(service, engine)
            .RunAsync(taskId, new ProofreadRunOptions { MaxEvents = 3 }, CancellationToken.None);

        Assert.Equal(3, result.EventsConsidered);
        Assert.Equal(1, engine.Calls);
    }
}
