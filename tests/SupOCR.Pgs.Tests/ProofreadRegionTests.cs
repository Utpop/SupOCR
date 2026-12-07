using SupOCR.Application;
using SupOCR.Domain;
using SupOCR.Ocr;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class ProofreadRegionTests
{
    private sealed class Echo : IProofreadingEngine
    {
        public string Name => "echo";
        public int PreferredBatchSize => 50;

        public Task<IReadOnlyList<ProofreadSuggestion>> ProofreadAsync(
            IReadOnlyList<ProofreadItem> items, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<ProofreadSuggestion>>(
                items.Select(i => new ProofreadSuggestion(i.EventId, i.RegionIndex, i.Text + "!", "echo")).ToList());
    }

    private static TaskService Service(out string taskId)
    {
        taskId = "pr1";
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-prr-" + Guid.NewGuid().ToString("N")[..8]));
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
                new() { EventId = "two", StartPts = 0, EndPts = 90_000, SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080 },
            },
            Pages = new List<PageRecord>
            {
                new()
                {
                    PageNumber = 1, ImagePath = "pages/page_1.png", ImageHash = "h",
                    Width = 1920, Height = 1280,
                    Slots = new List<PageSlot>
                    {
                        new() { Label = "#001", EventId = "two", RegionIndex = 0, ImageHash = "a", TopPx = 10, BottomPx = 90 },
                        new() { Label = "#002", EventId = "two", RegionIndex = 1, ImageHash = "b", TopPx = 100, BottomPx = 180 },
                    },
                },
            },
            Ocr = new Dictionary<string, OcrRecord>
            {
                ["two"] = new() { EventId = "two", RegionIndex = 0, Text = "上面", PageNumber = 1, Label = "#001", EngineName = "t" },
                ["two^1"] = new() { EventId = "two", RegionIndex = 1, Text = "下面", PageNumber = 1, Label = "#002", EngineName = "t" },
            },
        });

        return new TaskService(store);
    }

    [Fact]
    public async Task BothBlocksAreSentAndBothProposalsStoredSeparately()
    {
        // Previously this indexed task.Ocr by event id, which threw on the second block and
        // silently proofread only whichever block sat under the plain id.
        var service = Service(out var taskId);

        var result = await new ProofreadRunner(service, new Echo())
            .RunAsync(taskId, null, CancellationToken.None);

        Assert.Equal(2, result.EventsConsidered);
        Assert.Equal(2, result.ProposalsStored);

        var doc = service.GetTask(taskId);
        Assert.Equal("上面!", doc.Suggestions["two"].ProposedText);
        Assert.Equal("下面!", doc.Suggestions["two^1"].ProposedText);
        Assert.Equal(1, doc.Suggestions["two^1"].RegionIndex);
    }

    [Fact]
    public async Task TheOcrTextItselfIsNeverRewritten()
    {
        var service = Service(out var taskId);

        await new ProofreadRunner(service, new Echo()).RunAsync(taskId, null, CancellationToken.None);

        var doc = service.GetTask(taskId);
        Assert.Equal("上面", doc.Ocr["two"].Text);
        Assert.Equal("下面", doc.Ocr["two^1"].Text);
        Assert.Empty(doc.Manual);
    }
}
